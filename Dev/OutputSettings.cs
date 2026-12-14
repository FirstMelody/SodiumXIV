namespace FramePerfect;

internal enum OutputMode { Native, Flip, Fsr, FsrFlip, IntelFlip, DlssFlip, CudaFlip }

// Keep the saved startup choice separate from the live session and UI draft.
internal record struct OutputSettings
{
    internal bool Streamline,Cuda;
    internal int Multiplier,Flow;
    internal bool Flip,Generation,Intel,Adaptive,Protect,Limit,StopSlow;
    internal int Target,Original,UiDetect,FsrUi;
    internal FrameCadence Cadence;
    internal readonly OutputMode Mode=>Flip
        ? Generation ? Streamline ? (Cuda?OutputMode.CudaFlip:OutputMode.DlssFlip) : Intel ? OutputMode.IntelFlip : OutputMode.FsrFlip : OutputMode.Flip
        : Generation ? OutputMode.Fsr : OutputMode.Native;

    internal static bool IsStreamline(OutputMode mode)=>mode is OutputMode.DlssFlip or OutputMode.CudaFlip;
    internal static int SavedFsrUi(Configuration c)=>c.FsrUi is >=0 and <=3?c.FsrUi:c.ProtectHud?0:3;
    internal static OutputMode SavedMode(Configuration c)=>new OutputSettings{
        Flip=c.PreferFlip,Generation=c.PreferGeneration,Intel=c.PreferIntel,Streamline=c.PreferStreamline,Cuda=c.DlssEngine==DlssFgEngine.XeSS
    }.Mode;
    internal static OutputSettings Read(Configuration c,OutputMode mode)=>new(){
        Flip=mode is OutputMode.Flip or OutputMode.FsrFlip or OutputMode.IntelFlip or OutputMode.DlssFlip or OutputMode.CudaFlip,
        Generation=mode is OutputMode.Fsr or OutputMode.FsrFlip or OutputMode.IntelFlip or OutputMode.DlssFlip or OutputMode.CudaFlip,
        Streamline=IsStreamline(mode)||((mode is OutputMode.Native or OutputMode.Flip or OutputMode.Fsr)&&c.PreferStreamline),
        Cuda=mode==OutputMode.CudaFlip||(!IsStreamline(mode)&&c.DlssEngine==DlssFgEngine.XeSS),
        Flow=Math.Clamp(c.CudaFlow,0,3),
        Multiplier=Math.Clamp(c.FgMultiplier,2,4),
        Intel=mode is OutputMode.IntelFlip || (mode!=OutputMode.FsrFlip && c.PreferIntel),
        StopSlow=c.StopSlowGeneration,Cadence=c.Cadence,Adaptive=c.AdaptiveOutput,Protect=c.ProtectHud,Limit=c.LimitOriginal,
        Target=c.OutputTarget,Original=c.OriginalLimit,UiDetect=Math.Clamp(c.UiDetection,0,2),FsrUi=SavedFsrUi(c)
    };
    internal readonly void Write(Configuration c){
        c.UseAutomaticOutput=false;
        c.PreferFlip=Flip;c.PreferGeneration=Generation;c.PreferIntel=Intel;
        c.PreferStreamline=Streamline;
        c.DlssEngine=Cuda?DlssFgEngine.XeSS:DlssFgEngine.Dlss;
        c.CudaFlow=Math.Clamp(Flow,0,3);
        c.FgMultiplier=Math.Clamp(Multiplier,2,4);
        c.StopSlowGeneration=StopSlow;
        c.Cadence=Cadence;c.AdaptiveOutput=Adaptive;c.ProtectHud=Protect;c.LimitOriginal=Limit;
        c.OutputTarget=Target;c.OriginalLimit=Original;c.UiDetection=UiDetect;c.FsrUi=FsrUi;
    }
}

internal sealed unsafe partial class FrameGeneration
{
    internal volatile bool InWorld;
    internal bool WaitingForWorld=>!InWorld&&(Enabled||Combined);
    internal bool PlainFrames=>Flip||!InWorld;
    private bool stopSlow,resetInput=true;
    internal void UpdateGameplay(bool loggedIn,bool playerLoaded,bool stopIfSlow,bool gpose){
        // GPose may temporarily replace the local actor. Never open the
        // generation gate from a menu, or retain it after logout.
        bool active=loggedIn&&(playerLoaded||(gpose&&InWorld));
        if(stopSlow!=stopIfSlow){stopSlow=stopIfSlow;slowSamples=0;}
        if(InWorld==active)return;
        lock(gate){
            InWorld=active;
            slowSamples=0;
            if(!Enabled&&!Combined)return;
            resetInput=true;
            afterEval=gotHud=sceneBound=showing=false;
            sample=0;misses=0;reportPlain=!active;
            requestedAt=Environment.TickCount64;
            Rate=ComboHud=ScheduleStats="";
            Limiter.ResetSample();
            log(active?"角色已进入游戏，恢复补帧":"角色未进入游戏，仅输出原始帧");
        }
    }
    private bool SlowGeneration(bool belowInput){
        slowSamples=stopSlow&&InWorld&&belowInput?slowSamples+1:0;
        return slowSamples>=2;
    }
    private OutputMode? pendingMode;
    private bool pendingTrial;
    private OutputMode ActiveMode=>Combined ? DlssActive ? NvMode : IntelActive ? OutputMode.IntelFlip : OutputMode.FsrFlip
        : Flip ? OutputMode.Flip : Enabled ? OutputMode.Fsr : OutputMode.Native;
    internal OutputMode SelectedMode=>pendingMode??ActiveMode;
    internal OutputMode SettingsMode(Configuration c)=>deferredOutput??(!autoFlipDone&&!c.UseAutomaticOutput&&!Changing
        ?OutputSettings.SavedMode(c):SelectedMode);
    internal bool Changing=>pendingMode.HasValue;
    internal OutputMode LastRequest {get;private set;}
    internal volatile bool Paused;
    internal bool CaptureConflict { get; private set; }
    internal const string CaptureWarning="CleanWindow 兼容检查失败，为避免崩溃已暂停补帧。请先停用 CleanWindow 再试。";
    private static bool Generates(OutputMode mode)=>mode is OutputMode.Fsr or OutputMode.FsrFlip or OutputMode.IntelFlip or OutputMode.DlssFlip or OutputMode.CudaFlip;

    internal void SetCaptureConflict(bool loaded){
        if(CaptureConflict==loaded)return;
        CaptureConflict=loaded;
        if(!loaded)return;
        CancelAutomaticFg();
        if(Generates(SelectedMode))RequestMode(OutputMode.Native);
        log(CaptureWarning);
    }

    private OutputMode? deferredOutput;
    private bool resumeStartup;
    internal bool ExclusiveOutput {get;private set;}
    internal void CheckDisplay(Configuration config,bool trial){
        bool exclusive=trial||(SwapChainStatus.Exclusive()??ExclusiveOutput);
        if(exclusive==ExclusiveOutput)return;
        bool startup=resumeStartup||(!autoFlipDone&&!Changing);
        if(startup&&!exclusive){
            ExclusiveOutput=resumeStartup=false;
            deferredOutput=null;
            if(ActiveMode!=OutputMode.Native||Changing)RequestMode(OutputMode.Native);
            autoFlipDone=false;eligibleSource=0;
            return;
        }
        var wanted=startup?(config.UseAutomaticOutput?OutputMode.Flip:OutputSettings.SavedMode(config)):deferredOutput??SelectedMode;
        if(!startup&&(pendingMode.HasValue?pendingTrial:trialRequested&&WantsFlip(ActiveMode)))wanted=OutputMode.Native;
        SetDisplayPolicy(exclusive,wanted);
        resumeStartup=startup;
    }
    private void SetDisplayPolicy(bool exclusive,OutputMode wanted){
        ExclusiveOutput=exclusive;
        if(CaptureConflict&&Generates(wanted))wanted=OutputMode.Native;
        log(exclusive?"独占全屏，暂停 Flip":"窗口模式，恢复输出设置");
        if(!autoFlipDone&&wanted==OutputMode.Flip&&!Changing)return;
        RequestMode(wanted);
    }
    internal void RequestMode(OutputMode mode,bool test=false){
        CancelAutomaticFg();
        if(CaptureConflict&&Generates(mode)){
            log(CaptureWarning);
            return;
        }
        resumeStartup=false;
        autoFlipDone=true;
        if(flipCheck!=null)FinishFlipCheck(true);
        deferredOutput=null;
        if(ExclusiveOutput&&WantsFlip(mode)){
            if(!test&&mode!=OutputMode.Native)deferredOutput=mode;
            mode=!test&&mode==OutputMode.FsrFlip&&Runtimes.Fsr.Installed
                ?OutputMode.Fsr:OutputMode.Native;
        }
        verifyManualFlip=WantsFlip(mode);
        DlssError="";
        LastRequest=mode;
        resizeAfter=0;
        if(OutputSettings.IsStreamline(mode)){
            test=false;
            if(!CanReuseNv(mode))CheckDlss(mode);
        }
        pendingMode=mode;
        pendingTrial=test;
    }
    // Run at the framework boundary. The standalone renderer owns its worker
    // until Present releases it. Never join it or wait for a render callback here.
    private void ApplyPending(){
        if((pendingMode==null&&retiringWorker==null)||!Monitor.TryEnter(gate))return;
        try{
            if(disposed||inside||Retiring()||pendingMode is not { } mode)return;
            if(resizeAfter!=0){
                long now=Environment.TickCount64;
                if(now<resizeAfter||!GameForeground())return;
                var dev=FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Device.Instance();
                var source=dev==null||dev->SwapChain==null?0:(nint)dev->SwapChain->DXGISwapChain;
                if(source==0||flipEligible(source)!=0){
                    if(now-resizeAfter<5000)return;
                    resizeAfter=0;
                    pendingMode=null;
                    ComboNote("窗口与游戏分辨率不匹配，已恢复原生输出");
                    return;
                }
                resizeAfter=0;
            }
            if(OutputSettings.IsStreamline(mode)&&!CanReuseNv(mode)&&!DlssReady(mode))return;
            if(!KeepsFlip(mode)&&Runtimes.Missing(mode)!=null)return;
            if(engine!=0&&appliedCadence!=Cadence)ApplyCadence();
            if(mode==ActiveMode&&(!OutputSettings.IsStreamline(mode)||CanReuseNv(mode))){
                if(!pendingTrial){
                    trialRequested=false;
                    trialEnd=combinedDeadline=0;
                }
                pendingMode=null;
                return;
            }
            if(TryKeepSwapChain(mode)){pendingMode=null;return;}
            if(Combined)SetCombined(false);
            if(Flip)ToggleOutput(false);
            if(Enabled)Set(false);
            if(session!=0||engine!=0)return;
            pendingMode=null;
            Paused=false;
            switch(mode){
                case OutputMode.Flip:ToggleOutput(true,pendingTrial);break;
                case OutputMode.Fsr:Set(true,pendingTrial);break;
                case OutputMode.DlssFlip:case OutputMode.CudaFlip:StartDlss(mode);break;
                case OutputMode.FsrFlip:SetCombined(true,pendingTrial);break;
                case OutputMode.IntelFlip:StartIntel(pendingTrial);break;
            }
        }finally{Monitor.Exit(gate);}
    }
}
