using System.Runtime.InteropServices;
using Dalamud.Hooking;

namespace FramePerfect;

// Bind only the already loaded SR implementation. The driver and the SR DLL
// can export the same operation on the same stack with different handles.
internal sealed unsafe class StandaloneBridge : IDisposable
{
    private delegate uint Create(nint context,uint feature,nint parameters,nint* output);
    private delegate uint Evaluate(nint context,nint handle,nint parameters,nint progress);
    private delegate uint Release(nint handle);
    private Hook<Create>? create;
    private Hook<Evaluate>? evaluate;
    private Hook<Release>? release;
    private readonly CallbackLifetime callbacks=new();
    private readonly Action<string> log;
    private readonly string root;
    private SodiumNRHost? host;
    private readonly DlssSrModule library;
    internal string SrLabel=>library.Label;
    private bool seenInput;
    internal readonly NrCreateRecovery Recovery=new();
    private volatile bool closing,started;
    private readonly NrIdleRelease idle=new();
    internal string ResourceState{
        get{
            using var lease=callbacks.Enter();
            return !lease.Entered||closing||!started?"未运行":idle.Status+" · "+host!.MemoryReport();
        }
    }
    internal bool NeedsPresent(SodiumNR.Config desired,bool pressure)=>
        idle.Update(desired.Enabled!=0,pressure,Environment.TickCount64) ||
        desired is {Enabled:1,Before:2};
    internal volatile string Failure="";
    [ThreadStatic] private static Evaluate? forwarding;

    // Takes ownership even when hook installation fails.
    internal StandaloneBridge(string directory,Action<string> write,DlssSrModule sr,string? devHost=null)
    {
        log=write;
        root=directory;
        library=sr;
        try
        {
            host=new SodiumNRHost(devHost??Path.Combine(directory,"SodiumNR.dll"));
            create=Plugin.GameInterop.HookFromAddress<Create>(library.Create,OnCreate);
            release=Plugin.GameInterop.HookFromAddress<Release>(library.Release,OnRelease);
            evaluate=Plugin.GameInterop.HookFromAddress<Evaluate>(library.Evaluate,OnEvaluate);
            release.Enable();
            create.Enable();
            evaluate.Enable();
        }
        catch { Dispose(); throw; }
    }

    private void Fail(string message)
    {
        if(Failure.Length!=0)return;
        Failure=message;
        log("SodiumNR · "+message);
    }

    private bool Ready(nint context)
    {
        if(closing || Failure.Length!=0)return false;
        if(started)return true;
        if(context==0 || !host!.Start(context,root)){Fail("无法启动独立运行库");return false;}
        started=true;
        log("SodiumNR · DX11 独立运行库已启动");
        return true;
    }

    private uint OnCreate(nint ctx,uint feature,nint parameters,nint* output)
    {
        using var lease=callbacks.Enter();
        if(!lease.Entered)return create!.OriginalDisposeSafe(ctx,feature,parameters,output);
        uint result=create!.Original(ctx,feature,parameters,output);
        if(result==1 && feature==1 && output!=null && *output!=0 && parameters!=0 && forwarding==null)
        {
            try {
                if(Ready(ctx) && host!.Created(*output,feature,parameters)){
                    Recovery.Created(*output);
                    log("SodiumNR · 已接收 DLSS 创建参数");
                }
            }
            catch(Exception e){Fail(e.Message);}
        }
        return result;
    }

    private uint OnRelease(nint handle)
    {
        using var lease=callbacks.Enter();
        if(!lease.Entered)return release!.OriginalDisposeSafe(handle);
        try {
            if(!closing && started && forwarding==null){
                Recovery.Released(handle);
                host!.Releasing(handle);
            }
        }
        catch(Exception e){Fail(e.Message);}
        return release!.Original(handle);
    }

    private struct Call
    {
        internal nint Context,Handle,Parameters,Progress;
        internal uint Result;
        internal bool Called;
    }

    [UnmanagedCallersOnly]
    private static uint Forward(nint data)
    {
        var call=(Call*)data;
        if(!call->Called)
        {
            call->Called=true;
            try {call->Result=forwarding!(call->Context,call->Handle,call->Parameters,call->Progress);}
            catch {call->Result=0xBAD00000;}
        }
        return call->Result;
    }

    private uint OnEvaluate(nint ctx,nint handle,nint parameters,nint progress)
    {
        using var lease=callbacks.Enter();
        if(!lease.Entered)return evaluate!.OriginalDisposeSafe(ctx,handle,parameters,progress);
        var original=evaluate!.Original;
        if(!DlssController.InGameDlss || forwarding!=null || closing || handle==0 || parameters==0)
            return original(ctx,handle,parameters,progress);
        Call call=new(){Context=ctx,Handle=handle,Parameters=parameters,Progress=progress};
        forwarding=original;
        try
        {
            if(Ready(ctx))
            {
                if(!seenInput)
                {
                    seenInput=true;
                    log("SodiumNR · 已收到游戏 DLSS 评估");
                }
                if(host!.BeginEvaluation()){
                    Recovery.Observe(handle);
                    return host.Evaluate(ctx,handle,parameters,&Forward,(nint)(&call));
                }
            }
        }
        catch(Exception e){Fail(e.Message);}
        finally {forwarding=null;}
        return call.Called?call.Result:original(ctx,handle,parameters,progress);
    }

    internal bool Control(SodiumNR.Config? config,out SodiumNR.Status status)
    {
        status=default;
        return !closing && started && Failure.Length==0 && host!.Control(config,out status);
    }

    internal int ModelState()=>closing || !started ? -2 : host!.ModelState();
    internal bool SetBudgetWidth(uint width){
        using var lease=callbacks.Enter();
        return lease.Entered&&!closing&&started&&host!.SetBudgetWidth(width);
    }

    internal bool Settings(List<NrSetting> items,bool write=false)=>
        !closing && started && Failure.Length==0 && host!.Settings(items,write);

    internal void PresentGame(nint swap)
    {
        long now=Environment.TickCount64;
        long due=idle.Due;
        if(due<0||now<due)return;
        using var lease=callbacks.Enter();
        if(!lease.Entered || closing || !started || Failure.Length!=0)return;
        try {
            if(due==0)host!.PresentGame(swap);
            else idle.Complete(due,host!.TrimDisabled(),now);
        }
        catch(Exception e){Fail(e.Message);}
    }

    internal static string StopState=>NrStopRetry.Status;

    private void StopHost()
    {
        bool deferred=false;
        try{
            if(host==null||host.TryStop())return;
            _=NrStopRetry.Run(host.TryStop,library);
            deferred=true;
            log("SodiumNR · GPU 尚未排空，后台重试释放");
        }finally{if(!deferred)library.Dispose();}
    }

    public void Dispose()
    {
        if(closing)return;
        closing=true;
        var cleanup=new Teardown(log);
        if(evaluate!=null)cleanup.Run(evaluate.Disable);
        if(create!=null)cleanup.Run(create.Disable);
        if(release!=null)cleanup.Run(release.Disable);
        callbacks.Close(()=>{
            cleanup.Release(evaluate);
            cleanup.Release(create);
            cleanup.Release(release);
            cleanup.Run(StopHost);
        });
    }
}
