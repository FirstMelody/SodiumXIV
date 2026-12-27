using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Dalamud.Hooking;
namespace FramePerfect;

// One source of original-frame timings. Only OriginalFrameLimiter determines the plugin cap.
internal sealed partial class FramePacing : IDisposable
{
    internal FrameGeneration? Generation;
    private long sleepTicks;
    private const string SigPresent = "4C 8B DC 53 57 41 57 48 81 EC 90 00 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 80 00 00 00 " +
                                      "4C 8B 05 ?? ?? ?? ?? 4C 8B F9 49 89 6B 10 49 89 73 18 33 F6 4D 89 73 20 41 8B 90 A4 00 00 00";

    private static readonly Guid IidD3D11Device = new("db6f6ddb-ac77-4e88-8253-819df9bbf140");
    private delegate void PresentDelegate(nint swapChain);

    private readonly Configuration config;
    private readonly FileLog log;
    private readonly Hook<PresentDelegate>? presentHook;

    // Reflex
    private sealed record ReflexConfigResult(ReflexMode Requested, Reflex? Created, int Result, string? InitError);
    private Reflex? reflex;
    private Task<ReflexConfigResult>? configureTask;
    private long backgroundSince;
    private const int BackgroundDowngradeDelayMs = 400;

    private volatile bool reflexLive;
    internal volatile bool ExtraViewports;
    private readonly DriverFrameLimit driverLimit=new();
    private bool CanPaceViewports=>ExtraViewports&&Generation is
        {AdapterReady:true,Nvidia:true,Combined:false,Enabled:false,ReserveLatency:false};
    private ReflexMode? applied, attempted;
    private long nextProbe, nextReport, simFrameId;
    private ulong lastPresentFrameId;
    private int mainThreadId, presentThreadId, sleepErrors;
    private readonly List<Reflex.FrameReport> reports = new(64);
    private readonly CallbackLifetime callbacks = new();
    internal PresentHistory History { get; } = new();
    public bool HookOk {get;private set;}
    public string ReflexState { get; private set; } = "off";
    public string ReflexLatency { get; private set; } = "";
    public Reflex.SleepStatus? LastSleepStatus { get; private set; }

    public FramePacing(Configuration config, FileLog log)
    {
        this.config = config;
        this.log = log;
        try
        {
            if (Plugin.SigScanner.TryScanText(SigPresent, out var address))
            {
                this.presentHook = Plugin.GameInterop.HookFromAddress<PresentDelegate>(address, this.PresentDetour);
                this.presentHook.Enable();
                HookOk=true;
                log.Info("Kernel::SwapChain::Present enabled");
            }
            else
            {
                log.Error("hook Kernel::SwapChain::Present: signature NOT found (present stats and Reflex present markers off)");
            }
        }
        catch (Exception e)
        {
            new Teardown(log.Warn).Release(presentHook);
            presentHook=null;
            HookOk=false;
            log.Error($"hook Kernel::SwapChain::Present failed: {e.Message}");
        }
    }


    // Boost keeps GPU clocks up, which is wasted on a window nobody is looking at.
    internal static ReflexMode EffectiveMode(ReflexMode requested,bool reserved,bool background) =>
        reserved ? ReflexMode.Off : background&&requested==ReflexMode.Boost ? ReflexMode.On : requested;

    internal static bool DebounceBackground(bool background,long now,ref long since){
        if(!background){since=0;return false;}
        if(since==0){since=now;return false;}
        return now-since>=BackgroundDowngradeDelayMs;
    }

    // A pending task may still switch Reflex on, even before the object exists.
    internal static bool ReflexReleased(bool configuring,bool created,ReflexMode? applied)=>
        !configuring&&(!created||applied==ReflexMode.Off);

    // XeLL must own latency control before this frame's sleep, including the first frame.
    public void FrameStart()
    {
        EnteredFramework();
        mainThreadId=Environment.CurrentManagedThreadId;
        if(!HookOk){Generation?.LimitOriginalFrame(config);return;}
        long now=Environment.TickCount64;
        PollConfigure(now);
        var requested=Generation?.Rtx==true?config.Reflex:ReflexMode.Off;
        bool background=requested==ReflexMode.Boost&&!FrameGeneration.GameForeground();
        bool effectiveBackground=DebounceBackground(background,now,ref backgroundSince);
        var mode=EffectiveMode(requested,Generation?.ReserveLatency==true,effectiveBackground);
        bool probeLimit=mode==ReflexMode.Off&&CanPaceViewports;
        if(configureTask==null && (mode!=applied || (probeLimit&&reflex==null)) && (mode!=attempted || now>=nextProbe))
            Configure(mode,now,probeLimit);
        if(driverLimit.NeedsStatus(probeLimit&&applied==ReflexMode.Off&&configureTask==null&&reflex!=null,now))
            driverLimit.Observe(reflex!.GetSleepStatus(),now);
        bool early=config.EarlyFrameWait&&(mode!=ReflexMode.Off||driverLimit.Active||Generation?.WantsXeLL==true||Generation?.WantsStreamline==true||
            (config.AntiLag2&&Generation?.Radeon==true&&Generation.Combined)||
            config.LimitOriginal||config.LimitBackground||config.PreferGeneration);
        if(early&&!probed)ProbeLoop();
        if(boundary.Update(mainThreadId,early&&loopLive))
            WaitForFrame();
        else if(!reportedEarly){
            reportedEarly=true;
            log.Info("帧首等待 · 消息分发前，连续 8 帧配对校验通过");
        }
        var r=reflex;
        if(!reflexLive || r==null || mode==ReflexMode.Off)return;
        if(now>=nextReport){
            nextReport=now+3000;
            LastSleepStatus=r.GetSleepStatus();
            double sum=0;
            int count=0;
            if(r.GetLatency(reports)==0)
                foreach(var f in reports)
                    if(f.SimStart!=0&&f.GpuRenderEnd>f.SimStart){
                        sum+=f.GpuRenderEnd-f.SimStart;
                        count++;
                    }
            ReflexLatency=count==0?"":$"模拟至 GPU 完成 {sum/count/1000:F1} ms";
        }
    }

    private void WaitForFrame()
    {
        sleepTicks=0;
        Generation?.BeginLatency(config.AntiLag2,ReflexReleased(configureTask!=null,reflex!=null,applied));
        var r=reflex;
        bool markers=reflexLive;
        // The early loop can run before FrameStart observes an engine change.
        if(r==null||(!markers&&(!driverLimit.Active||!CanPaceViewports))){
            Generation?.LimitOriginalFrame(config);
            return;
        }
        // With a separate render thread the game thread's work for the previous frame ends here.
        // (On a single thread SIMULATION_END is sent at present instead, so the markers stay in order.)
        if (markers && this.SeparateRenderThread){
            var prev = (ulong)Interlocked.Read(ref this.simFrameId);
            if(prev>0)r.Marker(prev, Reflex.SimulationEnd);
        }

        long sleepStart = Stopwatch.GetTimestamp();
        var st = r.Sleep();
        this.sleepTicks = Stopwatch.GetTimestamp()-sleepStart;
        if(st!=0){
            if(!markers)driverLimit.Failed(Environment.TickCount64);
            if(this.sleepErrors++<3)this.log.Warn($"Reflex: NvAPI_D3D_Sleep returned {st}");
        }
        Generation?.LimitOriginalFrame(config);
        if(!markers)return;
        var id = (ulong)Interlocked.Increment(ref this.simFrameId);
        r.Marker(id, Reflex.SimulationStart);
    }

    /// <summary>Known once both the framework thread and the present thread have run.</summary>
    private bool SeparateRenderThread => this.presentThreadId != 0 && this.mainThreadId != 0 && this.presentThreadId != this.mainThreadId;


    private void Configure(ReflexMode mode,long now,bool probeLimit)
    {
        attempted=mode;
        var existing=reflex;
        if(existing==null && mode==ReflexMode.Off && !probeLimit){
            reflexLive=false;
            applied=ReflexMode.Off;
            nextProbe=0;
            nextReport=0;
            LastSleepStatus=null;
            ReflexLatency="";
            ReflexState="关闭";
            log.Info("Reflex Off, interval 0, result 0");
            return;
        }
        nint device=0;
        if(existing==null){
            var raw=Plugin.PluginInterface.UiBuilder.DeviceHandle;
            if(raw==0 || Marshal.QueryInterface(raw,in IidD3D11Device,out device)!=0){
                nextProbe=now+1000;
                return;
            }
        }
        reflexLive=false;
        applied=null;
        configureTask=Task.Run(()=>RunConfigure(existing,device,mode));
    }

    private static ReflexConfigResult RunConfigure(Reflex? existing,nint device,ReflexMode mode){
        var target=existing;
        bool ownDevice=existing==null&&device!=0;
        try{
            if(target==null){
                target=Reflex.TryCreate(device,out var error);
                if(target==null)return new(mode,null,0,error);
                ownDevice=false;
                // A cold start with Reflex off only needs GetSleepStatus/Sleep.
                if(mode==ReflexMode.Off)return new(mode,target,0,null);
            }
            int rc=target.SetSleepMode(mode!=ReflexMode.Off,mode==ReflexMode.Boost,0);
            return new(mode,existing==null?target:null,rc,null);
        }catch(Exception ex){
            return new(mode,existing==null?target:null,-1,target==null?ex.Message:null);
        }finally{
            if(ownDevice)Marshal.Release(device);
        }
    }

    private void PollConfigure(long now){
        if(configureTask is not {IsCompleted:true} done)return;
        configureTask=null;
        var res=done.GetAwaiter().GetResult();
        if(res.Created!=null)reflex=res.Created;
        if(res.InitError!=null){
            reflexLive=false;
            applied=res.Requested==ReflexMode.Off?ReflexMode.Off:null;
            ReflexState=applied==ReflexMode.Off?"关闭":res.InitError;
            nextProbe=long.MaxValue;
            return;
        }
        int rc=res.Result;
        reflexLive=rc==0 && res.Requested!=ReflexMode.Off;
        applied=rc==0?res.Requested:null;
        nextProbe=rc==0?0:now+3000;
        nextReport=0;
        LastSleepStatus=null;
        ReflexLatency="";
        ReflexState=rc!=0?$"设置失败 {rc}":reflexLive?"开启":"关闭";
        log.Info($"Reflex {res.Requested}, interval 0, result {rc}");
    }

    private void PresentDetour(nint swapChain)
    {
        using var lease=callbacks.Enter();
        if(!lease.Entered){presentHook!.OriginalDisposeSafe(swapChain);return;}
        PresentCore(swapChain);
    }

    private void PresentCore(nint swapChain)
    {
        var t0 = Stopwatch.GetTimestamp();
        var input=Generation;
        var tracing=input is {Combined:true,Paused:false,PlainFrames:false};
        long gc=tracing?GC.GetTotalPauseDuration().Ticks:0;
        long wait=tracing?input!.Limiter.TotalWaited:0;
        int lookups=tracing?ViewportLookup.TotalHits:0;
        var r = this.reflexLive ? this.reflex : null;
        ulong fid = 0;
        if (r != null)
        {
            // frame IDs must match the SIMULATION_START of the same frame; if presenting runs on its own
            // thread it is one frame behind the simulation.
            var sim = (ulong)Interlocked.Read(ref this.simFrameId);
            fid = Environment.CurrentManagedThreadId == this.mainThreadId ? sim : (sim > 0 ? sim - 1 : 0);
            if (fid == 0 || fid <= this.lastPresentFrameId)
            {
                fid = 0; // IDs must strictly increase per marker type
            }
            else
            {
                // GetLatency only returns reports for frames that carry the full marker set
                // (2026-11-04 test: SIMULATION_START + PRESENT_* alone gave 0 reports).
                this.lastPresentFrameId = fid;
                if (!this.SeparateRenderThread)
                    r.Marker(fid, Reflex.SimulationEnd);
                r.Marker(fid, Reflex.RenderSubmitStart);
                r.Marker(fid, Reflex.RenderSubmitEnd);
                r.Marker(fid, Reflex.PresentStart);
            }
        }

        this.Generation?.Present(swapChain);
        long originalStart=Stopwatch.GetTimestamp();
        var output=Generation;
        var rebuilding=output?.Rebuild?.Frames;
        if(output?.BeginOutputLayers()==true){
            try{this.presentHook!.Original(swapChain);}
            finally{output.EndOutputLayers();}
        }else this.presentHook!.Original(swapChain);
        if(rebuilding!=null)output!.PresentAfterRebuild(rebuilding,swapChain);

        var t1 = Stopwatch.GetTimestamp();
        this.Generation?.Timings(this.sleepTicks,t1-originalStart);
        if (r != null && fid != 0)
            r.Marker(fid, Reflex.PresentEnd);


        int thread=Environment.CurrentManagedThreadId;
        presentThreadId=thread;
        if(History.Record(new(t0,originalStart,t1,tracing?thread:0,gc,wait,lookups)) is {} line)
            log.Enqueue(line);
    }

    public void Dispose()
    {
        HookOk=false;
        loopLive=false;
        var cleanup=new Teardown(log.Warn);
        if(loopHook!=null)cleanup.Run(loopHook.Disable);
        if(presentHook!=null)cleanup.Run(presentHook.Disable);
        reflexLive=false;
        // Dalamud can unload us inside the original game loop before our
        // Update runs. Release that thread's loop lease now, otherwise the
        // scoped hook provider checks both hooks before the loop returns.
        EnteredFramework();
        callbacks.Close(()=>{
            cleanup.Release(loopHook);
            cleanup.Release(presentHook);
            if(configureTask is {} pending){
                configureTask=null;
                try{
                    var res=pending.GetAwaiter().GetResult();
                    if(res.Created!=null&&!ReferenceEquals(res.Created,reflex))cleanup.Release(res.Created);
                }catch(Exception ex){log.Warn($"Reflex configure wait: {ex.Message}");}
            }
            cleanup.Release(reflex);
        });
    }
}
