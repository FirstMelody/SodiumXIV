using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration(string dir,Action<string> log): IDisposable
{
    internal readonly XeMfgPrograms XeMfg=new(Path.Combine(dir,"XeMfg"));
    internal RuntimeManager Runtimes=new(dir);
    private readonly string xeDir=Path.Combine(dir,"XeSS");
    private readonly string root=Path.Combine(dir,"FSR");
    private readonly object gate=new();
    private nint module,engine,standalone;
    private const string LayerRelayKey="SodiumXIV.ReShade.Relay.v1";
    private delegate* unmanaged<nint*,nint*,void*,char*,int> standaloneOpen;
    private delegate* unmanaged<nint*,char*,void*,void*,uint,uint,float,float,float,float,int,int> capture;
    private delegate* unmanaged<nint,void*,int> present;
    private delegate* unmanaged<nint,uint> detail;
    private delegate* unmanaged<nint,void> release;
    private delegate* unmanaged<nint,uint,void> setCadence;
    private delegate* unmanaged<nint,uint*,ulong> readCadence;
    internal volatile FrameCadence Cadence=FrameCadence.Balanced;
    private FrameCadence appliedCadence=FrameCadence.Balanced;
    internal volatile string ScheduleStats="";
    internal string ScheduleLabel=>Cadence switch{
        FrameCadence.LowLatency=>"低延迟",FrameCadence.Smooth=>"流畅优先",_=>"均衡"
    };
    private void ApplyCadence(){
        appliedCadence=Cadence;
        setCadence(engine,(uint)appliedCadence);
        log($"补帧调度 · {ScheduleLabel}");
        ResetScheduleStats();
    }
    private string runtime="";
    private Task<string>? amdCheck;
    // Called under gate. Both plain Flip and FSR use the DX12 proxy swap chain.
    private bool PrepareAmd()
    {
        if(runtime.Length!=0)return true;
        if(amdCheck==null){
            var bundle=Runtimes.Fsr;
            amdCheck=Task.Run(()=>{
                var file=Path.Combine(bundle.Current,RuntimeManager.Amd);
                var hash=bundle.Expected(file,RuntimeManager.NewHash);
                using var input=File.OpenRead(file);
                if(Convert.ToHexString(SHA256.HashData(input))!=hash)
                    throw new IOException("FSR FG 运行库校验失败");
                return file;
            });
            return false;
        }
        if(!amdCheck.IsCompleted)return false;
        try{runtime=amdCheck.GetAwaiter().GetResult();return true;}
        finally{amdCheck=null;}
    }
    private bool disposed,inside;
    private long sample,trialEnd;
    private int extra,total,inputs,misses,skippedInputs;
    private long captureTicks,presentTicks,sleepTicks,originalTicks;
    private int draws;
    internal void Drawn(){if(inside)draws++;}
    internal void Timings(long sleep,long original){sleepTicks+=sleep;originalTicks+=original;}
    internal volatile bool Enabled;
    internal volatile string Status="关闭";
    internal volatile string Rate="";
    private void Note(string value){Status=value;log("FSR FG · "+value);}
    internal void Set(bool on,bool trial=false)
    {
        if(Combined||session!=0){
            if(!on)SetCombined(false);
            else Note("联合输出正在使用插帧。");
            return;
        }
        if(on && (Flip)){
            Note("请在补帧页应用新的输出设置。");return;
        }
        Limiter.ResetSample();
        Paused=false;
        Enabled=on;
        ScheduleStats="";
        trialEnd=trial?Environment.TickCount64+15000:0;
        TrackDeficit(0,0,0);
        Rate="";sample=0;total=extra=inputs=misses=0;
        Note(on?"等待前台超分输入": "关闭");
    }
    private void Load()
    {
        var bridge=Path.Combine(root,"bridge.sha256");
        if(!File.Exists(bridge))throw new IOException("缺少 FSR 桥接文件 · 请把 FSR 文件夹放到 "+root);
        string hash=File.ReadAllText(bridge).Trim();
        if(hash.Length!=64||!hash.All(Uri.IsHexDigit))throw new IOException("桥接版本无效");
        string library=Path.Combine(root,hash+".dll");
        using var stream=File.OpenRead(library);
        if(Convert.ToHexString(SHA256.HashData(stream))!=hash)throw new IOException("补帧桥校验失败");
        module=NativeLibrary.Load(library);
        try{BindBridge();}
        catch{flipEligible=null;NativeLibrary.Free(module);module=0;throw;}
    }
    private void BindBridge()
    {
        if(AppDomain.CurrentDomain.GetData(LayerRelayKey) is nint relay &&
           NativeLibrary.TryGetExport(module,"layerRelayV1",out var connect))
            ((delegate* unmanaged<nint,nint>)connect)(relay);
        capture=(delegate* unmanaged<nint*,char*,void*,void*,uint,uint,float,float,float,float,int,int>)NativeLibrary.GetExport(module,"capture");
        finishHud=(delegate* unmanaged<nint,void*,int,int>)NativeLibrary.GetExport(module,"finishHud");
        saveOffscreen=(delegate* unmanaged<nint,void*,int>)NativeLibrary.GetExport(module,"saveOffscreen");
        saveScene=(delegate* unmanaged<nint,void*,int>)NativeLibrary.GetExport(module,"saveScene");
        if(NativeLibrary.TryGetExport(module,"saveBound",out var bound))saveBound=(delegate* unmanaged<nint,void*,void*,int>)bound;
        if(NativeLibrary.TryGetExport(module,"protectCapture",out var protection))protectCapture=(delegate* unmanaged<nint,int,void>)protection;
        if(NativeLibrary.TryGetExport(module,"differenceScene",out var candidate))differenceScene=(delegate* unmanaged<nint,void*,int>)candidate;
        if(NativeLibrary.TryGetExport(module,"probeDraw",out var draw))probeDraw=(delegate* unmanaged<nint,void*,void*,int>)draw;
        present=(delegate* unmanaged<nint,void*,int>)NativeLibrary.GetExport(module,"presentPair");
        detail=(delegate* unmanaged<nint,uint>)NativeLibrary.GetExport(module,"detail");
        flipEligible=(delegate* unmanaged<nint,int>)NativeLibrary.GetExport(module,"flipEligible");
        setCadence=(delegate* unmanaged<nint,uint,void>)NativeLibrary.GetExport(module,"setCadence");
        readCadence=(delegate* unmanaged<nint,uint*,ulong>)NativeLibrary.GetExport(module,"readCadence");
        latencyStart=(delegate* unmanaged<nint,int,int,uint*,int>)NativeLibrary.GetExport(module,"latencyStart");
        LoadUnified();
        if(NativeLibrary.TryGetExport(module,"standaloneOpenColor",out var colorOpen))
            standaloneOpenColor=(delegate* unmanaged<nint*,nint*,void*,char*,void*,ColorInfo*,int,int>)colorOpen;
        if(NativeLibrary.TryGetExport(module,"standaloneOpen",out var open))standaloneOpen=(delegate* unmanaged<nint*,nint*,void*,char*,int>)open;
        release=(delegate* unmanaged<nint,void>)NativeLibrary.GetExport(module,"release");
    }
    private uint ErrorDetail=>engine!=0&&detail!=null?detail(engine):0;
    private string FrameError(string stage,int code){
        if(ColorError(code) is {Length:>0} reason){
            LogColorError(code);
            return reason;
        }
        log($"{stage} · {NativeError.Describe(code)} · 0x{ErrorDetail:X8}");
        return stage+"失败，请导出诊断包";
    }
    private void Fail(string text){if(session!=0){ComboFail(text);return;} Enabled=false;Rate="";Note("已停用 · "+text);}
    private void Stop()
    {
        if(engine==0||session!=0)return;
        if(standalone!=0){
            Retire(standalone);
            standalone=0;
        }else release(engine);
        engine=0;
        ColorLabel="";
        ResetUiSession();
    }
    private int inputResets;
    private uint renderW,renderH;
    private float sourceMx,sourceMy,usedMx,usedMy;
    internal void Capture(uint w,uint h,float x,float y,float mx,float my,byte reset,nint output=0)
    {
        if(!InWorld||Paused||(!Enabled&&!Combined))return;
        lock(gate)try{
            if(PlainFrames||disposed||Paused||inside||retiringWorker!=null)return;
            if(Combined ? (session==0||engine==0) : (!Enabled||session!=0))return;
            cameraReady=captureBusy=false;
            var rt=RenderTargetManager.Instance();
            if(rt==null||rt->DepthStencil==null||rt->Velocity==null||w==0||h==0)return;
            void* z=rt->DepthStencil->D3D11Texture2D;
            void* v=rt->Velocity->D3D11Texture2D;
            if(z==null||v==null)return;
            if(!Combined&&!PrepareAmd())return;
            if(module==0)Load();
            int detection=BeginUiDetection();
            bool first=engine==0;
            int rc;
            var start=System.Diagnostics.Stopwatch.GetTimestamp();
            fixed(nint* p=&engine)fixed(char* path=runtime){
                if(first&&standaloneOpenColor!=null){
                    var device=Device.Instance();
                    if(device==null||device->SwapChain==null||device->SwapChain->DXGISwapChain==null)return;
                    ColorInfo color=default;
                    int encoding=rgb10Mode;
                    fixed(nint* handle=&standalone)rc=standaloneOpenColor(handle,p,z,path,device->SwapChain->DXGISwapChain,&color,encoding);
                    RecordColor(color,rc,encoding);
                    if(rc==0)rc=1;
                    else if(rc<0){Fail(FrameError("原窗口初始化",rc));return;}
                }else if(first&&standaloneOpen!=null){
                    fixed(nint* handle=&standalone)rc=standaloneOpen(handle,p,z,path);
                    if(rc==0)rc=1;
                }else{
                    if(!float.IsFinite(mx)||!float.IsFinite(my)||!float.IsFinite(x)||!float.IsFinite(y)){
                        resetInput=true;
                        return;
                    }
                    renderW=w;renderH=h;sourceMx=mx;sourceMy=my;
                    usedMx=MathF.CopySign(w,mx);usedMy=MathF.CopySign(h,my);
                    bool cameraCut=false;
                    if(Combined){
                        bool sampled=SampleCamera(out cameraCut);
                        if(!sampled&&(IntelActive||DlssActive)){resetInput=true;return;}
                    }
                    int cut=resetInput||cameraCut?1:reset;
                    rc=capture(p,path,z,v,w,h,x,y,usedMx,usedMy,cut);
                    cameraReady=rc==0&&(IntelActive||DlssActive);
                    if(rc==0&&cut!=0)inputResets++;
                }
            }
            if(rc==0){
                if(capturingSpatialGame)Interlocked.Exchange(ref lastGameInput,Environment.TickCount64);
                int mode=(FsrUi<<4)|(detection<<2)|(UseXe&&!capturingSpatialGame?2:0)|(SeparateHud?1:0);
                hudRouter.Begin(engine,w,h,currentChannel,mode,resetInput||first);
                if(protectCapture!=null)protectCapture(engine,ProtectInput?1:0);
                resetInput=false;
            }
            if(first&&engine!=0)ApplyCadence();
            captureBusy=Combined&&rc==2;
            afterEval=rc==0 && SeparateHud && targetHook?.IsEnabled==true;
            hudProbe=new HudProbe{Armed=afterEval};
            sceneBound=gotHud=false;
            candidatePending=drawPending=false;
            if(rc==0&&Combined&&ProtectInput&&detection==0&&hudRouter.CheckDraw&&hasReShade&&probeDraw!=null){
                var device=Device.Instance();
                var chain=device==null?null:device->SwapChain;
                if(chain!=null&&chain->BackBuffer!=null&&chain->DepthStencil!=null&&chain->BackBuffer->D3D11Texture2D!=null)
                    drawPending=probeDraw(engine,chain->BackBuffer->D3D11Texture2D,chain->DepthStencil->D3D11Texture2D)==1;
            }
            if(rc==0&&Combined&&ProtectInput&&detection==0&&hudRouter.CheckDifference&&output!=0&&differenceScene!=null){
                var resource=((Texture*)output)->D3D11Texture2D;
                if(resource!=null)candidatePending=differenceScene(engine,resource)==1;
            }
            if(!first&&!Combined)captureTicks+=System.Diagnostics.Stopwatch.GetTimestamp()-start;
            if(rc==-3122)Interlocked.Exchange(ref budgetFault,1);
            else if(DlssActive&&SupportError(rc))Fail(RecordSupportFailure(rc));
            else if(rc<0){
                if(session!=0&&rc!=OutputSizeMismatch&&ColorError(rc).Length!=0)flipBlocked=true;
                Fail(FrameError("接收画面",rc));
            }
            else if(first)Note("后台初始化中");
            else if(!Combined&&rc==0&&total==0&&Status=="后台初始化中")Note($"已取得深度和运动矢量 · {w}×{h}");
        }catch(Exception e){Fail(e.Message);}
    }
    internal volatile StandaloneBridge? NrPresent;
    internal void Present(nint swapChain)
    {
        // Use the existing game Present boundary, before any extra FG presents.
        if(!inside && !disposed && swapChain!=0 && NrPresent is { } nr)
        {
            var swap=(nint)((SwapChain*)swapChain)->DXGISwapChain;
            if(swap!=0)nr.PresentGame(swap);
        }
        // No native state to advance when generation and spatial tracking are idle.
        if(!Enabled&&!Combined&&!UseXe&&!afterEval&&!drawPending&&!candidatePending&&!gotHud &&
           targetCount==0&&!scenePass&&!processed&&!consecutiveSpatial&&(SessionFlip || (engine==0&&session==0)))return;
        lock(gate)try{
            if(drawPending&&!inside&&!disposed&&engine!=0&&Combined&&probeDraw!=null&&probeDraw(engine,null,null)==1&&InWorld){
                hudProbe.DrawCapture=gotHud=true;
                hudProbe.Result=1;
            }
            drawPending=false;
            if(candidatePending&&!inside&&!disposed&&!gotHud&&engine!=0&&Combined&&InWorld&&differenceScene!=null&&differenceScene(engine,null)==1){
                hudProbe.Difference=gotHud=true;
                hudProbe.Result=1;
            }
            candidatePending=false;
            if(!disposed&&!inside&&gotHud&&engine!=0&&finishHud!=null){
                var game=(SwapChain*)swapChain;
                int result=finishHud(engine,game==null?null:game->DXGISwapChain,frameAcrylic?1:0);
                if(result!=1){gotHud=false;hudProbe.Result=result;}
            }
            ResetScene();
            afterEval=false;
            if(disposed||inside||session!=0||Combined)return;
            if(!Enabled){Stop();return;}
            long now=Environment.TickCount64;
            if(trialEnd!=0&&now>=trialEnd){Enabled=false;Rate="";Note($"限时测试结束 · 额外提交 {total} 帧");Stop();return;}
            if(PlainFrames||resetInput||Paused||engine==0)return;
            var sc=(SwapChain*)swapChain;
            if(sc==null||sc->DXGISwapChain==null)return;
            inside=true;
            int rc;
            var start=System.Diagnostics.Stopwatch.GetTimestamp();
            try{rc=present(engine,sc->DXGISwapChain);}finally{inside=false;}
            presentTicks+=System.Diagnostics.Stopwatch.GetTimestamp()-start;
            if(!Enabled)return; // UI can disable FG inside the extra DXGI Present.
            if(rc==-3123){Fail("FSR FG 兼容模式提交超时，已恢复游戏原始帧");return;}
            if(rc<0){Fail(FrameError("画面输出",rc));return;}
            if(rc==0 && ++misses>=5){Limiter.ResetSample();Rate="";Status="暂停 · 等待前台超分输入";sample=0;return;}
            if(rc!=0)misses=0;
            if(rc!=0&&SeparateHud)hudRouter.Complete(hudProbe,gotHud);
            // Count only frames after the sampling boundary. Adjacent windows share
            // a timestamp, never a frame. Avoid the extra +1 FPS at each reset.
            if(sample==0){
                if(readCadence!=null){
                    uint ignored;
                    readCadence(engine,&ignored);
                }
                outputSample=null;
                sample=now;
                inputs=extra=hudFrames=skippedInputs=0;
                hudWindow.Reset();
                captureTicks=presentTicks=sleepTicks=originalTicks=0;
                draws=0;
                if(rc==2&&++total==1)Note(gotHud?"插帧中 · UI 已分离":"插帧中 · UI 未分离");
                gotHud=false;
                return;
            }
            inputs++;
            if(rc==0)skippedInputs++;
            if(SeparateHud&&rc!=0)hudWindow.Add(hudProbe,gotHud);
            if(gotHud&&rc!=0)hudFrames++;
            gotHud=false;
            if(rc==2){extra++;if(++total==1)Note(hudFrames>0?"插帧中 · UI 已分离":"插帧中 · UI 未分离");}
            if(now-sample>=1000){
                ReportHud(false,now);
                bool guarded=SeparateHud&&ReportUiStatus();
                // Standalone FSR always presents each original, including skipped inputs.
                RecordOutput(now,inputs+extra,now-sample);
                TrackDeficit(now,inputs,inputs+extra);
                int accepted=inputs-skippedInputs;
                if(!guarded)Limiter.ObserveWindow(accepted,accepted+extra,skippedInputs);
                else Limiter.ResetSample(keepRatio:true);
                Rate=$"FG +{extra*1000.0/(now-sample):F0}/s";
                ScheduleStats=$"{ScheduleLabel} · 跳过 {skippedInputs}/{inputs}";
                if(readCadence!=null){
                    uint peak;
                    ulong timing=readCadence(engine,&peak),pairs=timing&0xfffff;
                    if(pairs!=0)ScheduleStats+=$" · 原帧提交至补帧放行 {pairs} 对 · 平均 {(timing>>20)/(1000.0*pairs):F2} ms · 峰值 {peak/1000.0:F2} ms";
                }
                Status=$"原生 {inputs} 帧 · 额外提交 {extra} 帧 / {now-sample} ms · 累计 {total}";
                if(skippedInputs!=0)Status+=$" · 跳过 {skippedInputs}";
                if(SeparateHud)Status+=$" · UI 分离 {hudFrames}/{inputs}";
                double scale=1000.0/System.Diagnostics.Stopwatch.Frequency/Math.Max(1,inputs);
                Status+=$" · 取帧 {captureTicks*scale:F2} ms · 提交 {presentTicks*scale:F2} ms";
                if(trialEnd!=0||total==extra)log($"FSR FG · {Status} · 原提交 {originalTicks*scale:F2} · Reflex {sleepTicks*scale:F2} · UI {draws}");
                sample=now;
                inputs=extra=hudFrames=skippedInputs=0;
                hudWindow.Reset();
                captureTicks=presentTicks=sleepTicks=originalTicks=0;
                draws=0;
            }
        }catch(Exception e){Fail(e.Message);}
    }
    public void Dispose(){
        var cleanup=new Teardown(log);
        cleanup.Release(uiTail);
        cleanup.Release(Limiter);
        Volatile.Write(ref easuContext,0);
        foreach(var hook in dispatchHooks.Values)cleanup.Run(hook.Disable);
        if(fsrHook!=null)cleanup.Run(fsrHook.Disable);
        easuCallbacks.Close(()=>{
            cleanup.Release(fsrHook);
            foreach(var hook in dispatchHooks.Values)cleanup.Release(hook);
            dispatchHooks.Clear();
        });
        if(targetHook!=null)cleanup.Run(targetHook.Disable);
        targetCallbacks.Close(()=>cleanup.Release(targetHook));
        lock(gate){
            disposed=true;Enabled=Flip=false;CloseCombined();Stop();
            cleanup.Release(guideMarkers);
            ReleaseBudgetAdapter();
            limitedBridge=null;
            cleanup.Run(()=>FinishFlipCheck(true));
            cleanup.Run(DisposeXe);
            HandOffWorker();
            if(module!=0){
                // Leave ReShade's add-on list first, so a reload does not add another "SodiumXIV #n" entry.
                if(NativeLibrary.TryGetExport(module,"detachLayers",out var detach))((delegate* unmanaged<void>)detach)();
                if(NativeLibrary.TryGetExport(module,"layerRelayV1",out var query)){
                    nint relay=((delegate* unmanaged<nint,nint>)query)(0);
                    if(relay!=0)AppDomain.CurrentDomain.SetData(LayerRelayKey,relay);
                }
                NativeLibrary.Free(module);
                module=0;
            }
        }
    }
}
