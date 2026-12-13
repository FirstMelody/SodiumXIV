namespace FramePerfect;

internal enum OutputMode { Native, Flip, Fsr, FsrFlip, IntelFlip }

// UI draft. Output switches reflect the current session, never the preselected
// preferences from older versions, which defaulted to both switches on.
internal record struct OutputSettings
{
    internal bool Flip,Generation,Intel,Adaptive,Protect,Limit;
    internal int Target,Original;
    internal readonly OutputMode Mode=>Flip
        ? Generation ? Intel ? OutputMode.IntelFlip : OutputMode.FsrFlip : OutputMode.Flip
        : Generation ? OutputMode.Fsr : OutputMode.Native;

    internal static OutputSettings Read(Configuration c,OutputMode mode)=>new(){
        Flip=mode is OutputMode.Flip or OutputMode.FsrFlip or OutputMode.IntelFlip,
        Generation=mode is OutputMode.Fsr or OutputMode.FsrFlip or OutputMode.IntelFlip,
        Intel=mode is OutputMode.IntelFlip || (mode!=OutputMode.FsrFlip && c.PreferIntel),
        Adaptive=c.AdaptiveOutput,Protect=c.ProtectHud,Limit=c.LimitOriginal,
        Target=c.OutputTarget,Original=c.OriginalLimit
    };
    internal readonly void Write(Configuration c){
        c.PreferFlip=Flip;c.PreferGeneration=Generation;c.PreferIntel=Intel;
        c.AdaptiveOutput=Adaptive;c.ProtectHud=Protect;c.LimitOriginal=Limit;
        c.OutputTarget=Target;c.OriginalLimit=Original;
    }
}

internal sealed unsafe partial class FrameGeneration
{
    private OutputMode? pendingMode;
    private bool pendingTrial;
    private OutputMode ActiveMode=>Combined ? IntelActive ? OutputMode.IntelFlip : OutputMode.FsrFlip
        : Flip ? OutputMode.Flip : Enabled ? OutputMode.Fsr : OutputMode.Native;
    internal OutputMode SelectedMode=>pendingMode??ActiveMode;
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
        LastRequest=mode;
        pendingMode=mode;
        pendingTrial=test;
    }

    // Run at the framework boundary. The standalone renderer owns its worker
    // until Present releases it. Never join it or wait for a render callback here.
    private void ApplyPending(){
        if(pendingMode is not { } mode || !Monitor.TryEnter(gate))return;
        try{
            if(disposed||inside||inOutput)return;
            if(mode==ActiveMode){
                if(!pendingTrial){
                    trialRequested=false;
                    deadline=trialEnd=combinedDeadline=0;
                }
                pendingMode=null;
                return;
            }
            if(Combined)SetCombined(false);
            if(Flip)ToggleOutput(false);
            if(Enabled)Set(false);
            if(session!=0||output!=0||engine!=0)return;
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
