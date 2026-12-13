namespace FramePerfect;

internal enum OutputMode { Native, Flip, Fsr, FsrFlip, IntelFlip }

// Keep the saved startup choice separate from the live session and UI draft.
internal record struct OutputSettings
{
    internal bool Flip,Generation,Intel,Adaptive,Protect,Limit,StopSlow;
    internal int Target,Original;
    internal FrameCadence Cadence;
    internal readonly OutputMode Mode=>Flip
        ? Generation ? Intel ? OutputMode.IntelFlip : OutputMode.FsrFlip : OutputMode.Flip
        : Generation ? OutputMode.Fsr : OutputMode.Native;

    internal static OutputMode SavedMode(Configuration c)=>new OutputSettings{
        Flip=c.PreferFlip,Generation=c.PreferGeneration,Intel=c.PreferIntel
    }.Mode;
    internal static OutputSettings Read(Configuration c,OutputMode mode)=>new(){
        Flip=mode is OutputMode.Flip or OutputMode.FsrFlip or OutputMode.IntelFlip,
        Generation=mode is OutputMode.Fsr or OutputMode.FsrFlip or OutputMode.IntelFlip,
        Intel=mode is OutputMode.IntelFlip || (mode!=OutputMode.FsrFlip && c.PreferIntel),
        StopSlow=c.StopSlowGeneration,Cadence=c.Cadence,Adaptive=c.AdaptiveOutput,Protect=c.ProtectHud,Limit=c.LimitOriginal,
        Target=c.OutputTarget,Original=c.OriginalLimit
    };
    internal readonly void Write(Configuration c){
        c.UseAutomaticOutput=false;
        c.PreferFlip=Flip;c.PreferGeneration=Generation;c.PreferIntel=Intel;
        c.StopSlowGeneration=StopSlow;
        c.Cadence=Cadence;c.AdaptiveOutput=Adaptive;c.ProtectHud=Protect;c.LimitOriginal=Limit;
        c.OutputTarget=Target;c.OriginalLimit=Original;
    }
}

internal sealed unsafe partial class FrameGeneration
{
    internal volatile bool InWorld;
    internal bool WaitingForWorld=>!InWorld&&(Enabled||Combined);
    internal bool PlainFrames=>Flip||!InWorld;
    private bool stopSlow,resetInput=true;
    internal void UpdateGameplay(bool loggedIn,bool playerLoaded,bool stopIfSlow){
        bool active=loggedIn&&playerLoaded;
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
    private OutputMode ActiveMode=>Combined ? IntelActive ? OutputMode.IntelFlip : OutputMode.FsrFlip
        : Flip ? OutputMode.Flip : Enabled ? OutputMode.Fsr : OutputMode.Native;
    internal OutputMode SelectedMode=>pendingMode??ActiveMode;
    internal OutputMode SettingsMode(Configuration c)=>!autoFlipDone&&!c.UseAutomaticOutput&&!Changing
        ?OutputSettings.SavedMode(c):SelectedMode;
    internal bool Changing=>pendingMode.HasValue;
    internal OutputMode LastRequest {get;private set;}
    internal volatile bool Paused;
    internal bool CaptureConflict { get; private set; }
    internal const string CaptureWarning="CleanWindow 兼容检查失败，为避免崩溃已暂停补帧。请先停用 CleanWindow 再试。";
    private static bool Generates(OutputMode mode)=>mode is OutputMode.Fsr or OutputMode.FsrFlip or OutputMode.IntelFlip;

    internal void SetCaptureConflict(bool loaded){
        if(CaptureConflict==loaded)return;
        CaptureConflict=loaded;
        if(!loaded)return;
        CancelAutomaticFg();
        if(Generates(SelectedMode))RequestMode(OutputMode.Native);
        log(CaptureWarning);
    }

    internal void RequestMode(OutputMode mode,bool test=false){
        CancelAutomaticFg();
        if(CaptureConflict&&Generates(mode)){
            log(CaptureWarning);
            return;
        }
        autoFlipDone=true;
        if(flipCheck!=null)FinishFlipCheck(true);
        verifyManualFlip=WantsFlip(mode);
        LastRequest=mode;
        pendingMode=mode;
        pendingTrial=test;
    }

    // Run at the framework boundary. The standalone renderer owns its worker
    // until Present releases it. Never join it or wait for a render callback here.
    private void ApplyPending(){
        if((pendingMode==null&&retiringWorker==null)||!Monitor.TryEnter(gate))return;
        try{
            if(disposed||inside||Retiring()||pendingMode is not { } mode)return;
            if(Runtimes.Missing(mode)!=null)return;
            if(engine!=0&&appliedCadence!=Cadence)ApplyCadence();
            if(mode==ActiveMode){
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
                case OutputMode.FsrFlip:SetCombined(true,pendingTrial);break;
                case OutputMode.IntelFlip:StartIntel(pendingTrial);break;
            }
        }finally{Monitor.Exit(gate);}
    }
}
