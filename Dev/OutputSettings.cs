namespace FramePerfect;

internal enum OutputMode { Native, Flip, Fsr, FsrFlip, IntelFlip, DlssFlip, CudaFlip }

// Keep the saved startup choice separate from the live session and UI draft.
internal record struct OutputSettings
{
    internal bool Streamline,Cuda;
    internal int Multiplier,XeMultiplier,Flow;
    internal bool Flip,Generation,Intel,Adaptive,FollowRefresh,Protect,Limit,StopSlow,BalanceQueue;
    internal bool AllowNrRelief,AllowDynamicRelief;
    internal int Target,Original,UiDetect,FsrUi;
    internal FrameCadence Cadence;
    internal readonly OutputMode Mode=>Flip
        ? Generation ? Streamline ? (Cuda?OutputMode.CudaFlip:OutputMode.DlssFlip) : Intel ? OutputMode.IntelFlip : OutputMode.FsrFlip : OutputMode.Flip
        : Generation ? OutputMode.Fsr : OutputMode.Native;

    internal void SelectEngine(int index,bool rtx){
        Streamline=rtx&&index is 1 or 2;
        Intel=!rtx&&index==1;
        Cuda=rtx&&index==1;
    }
    internal readonly int EngineIndex=>Streamline&&!Cuda?2:Intel||Streamline?1:0;

    internal static bool IsStreamline(OutputMode mode)=>mode is OutputMode.DlssFlip or OutputMode.CudaFlip;
    // 2-4 select a fixed multiplier; 0 selects the adaptive multiplier.
    internal static int ClampMultiplier(int value)=>value==0?0:Math.Clamp(value,2,4);
    private static int cachedHz;
    private static long hzSampledAt;
    // Sample on the main thread only: EnumDisplaySettingsW is too slow for the
    // render-side limiter, and the game swap chain belongs to the main thread.
    internal static void SampleRefresh(){
        long now=Environment.TickCount64;
        if(now-hzSampledAt<=2000)return;
        hzSampledAt=now;
        int hz=SwapChainStatus.Hz();
        if(hz>0)Volatile.Write(ref cachedHz,hz);
    }
    internal static int CachedRefreshTarget(){
        int hz=Volatile.Read(ref cachedHz);
        return Math.Clamp(hz>0?hz:60,24,480);
    }
    internal static int RefreshTarget(){
        SampleRefresh();
        return CachedRefreshTarget();
    }
    internal static int ResolveTarget(Configuration c,int refreshHz)=>
        c.AdaptiveOutput?Math.Clamp(c.OutputTarget,24,480):Math.Clamp(refreshHz>0?refreshHz:60,24,480);
    internal static int SavedFsrUi(Configuration c)=>c.FsrUi is >=0 and <=3?c.FsrUi:c.ProtectHud?0:3;
    internal static OutputMode SavedMode(Configuration c)=>new OutputSettings{
        Flip=c.PreferFlip,Generation=c.PreferGeneration,Intel=c.PreferIntel,Streamline=c.PreferStreamline,Cuda=c.DlssEngine==DlssFgEngine.XeSS
    }.Mode;
    // A transient Native mode (startup, resize or recovery) must not
    // silently change the user's output preference when applying a limit.
    internal static void RestoreFlipPreference(Configuration c){
        c.PreferFlip=!c.DisableFlipForDiagnostics;
        if(!c.PreferFlip)c.UseAutomaticOutput=false;
    }
    internal static OutputSettings Panel(Configuration c,OutputMode mode)=>
        Read(c,mode) with {Flip=c.PreferFlip};

    internal static OutputMode? Command(string action,Configuration c,OutputMode current){
        var off=c.PreferFlip?OutputMode.Flip:OutputMode.Native;
        var fsr=c.PreferFlip?OutputMode.FsrFlip:OutputMode.Fsr;
        return action switch{
            "off"=>off,
            "fg"=>current is OutputMode.Fsr or OutputMode.FsrFlip?off:fsr,
            "flip"=>OutputMode.Flip,
            "dlssg"=>OutputMode.DlssFlip,
            "dlssgxefg"=>OutputMode.CudaFlip,
            "xefg" when current is OutputMode.IntelFlip or OutputMode.CudaFlip=>off,
            "xefg" or "xefg on"=>OutputMode.IntelFlip,
            "combo" when current is OutputMode.FsrFlip or OutputMode.IntelFlip or OutputMode.DlssFlip or OutputMode.CudaFlip=>off,
            "on" or "combo"=>!c.PreferFlip?fsr:c.PreferStreamline?(c.DlssEngine==DlssFgEngine.XeSS?OutputMode.CudaFlip:OutputMode.DlssFlip):c.PreferIntel?OutputMode.IntelFlip:fsr,
            _=>null
        };
    }
    internal static OutputSettings Read(Configuration c,OutputMode mode)=>new(){
        Flip=mode is OutputMode.Flip or OutputMode.FsrFlip or OutputMode.IntelFlip or OutputMode.DlssFlip or OutputMode.CudaFlip,
        Generation=mode is OutputMode.Fsr or OutputMode.FsrFlip or OutputMode.IntelFlip or OutputMode.DlssFlip or OutputMode.CudaFlip,
        Streamline=IsStreamline(mode)||((mode is OutputMode.Native or OutputMode.Flip or OutputMode.Fsr)&&c.PreferStreamline),
        Cuda=mode==OutputMode.CudaFlip||(!IsStreamline(mode)&&c.DlssEngine==DlssFgEngine.XeSS),
        Flow=Math.Clamp(c.CudaFlow,0,3),
        XeMultiplier=ClampMultiplier(c.XeFgMultiplier),
        Multiplier=ClampMultiplier(c.FgMultiplier),
        Intel=mode is OutputMode.IntelFlip || (mode!=OutputMode.FsrFlip && c.PreferIntel),
        BalanceQueue=c.BalanceFsrQueue,AllowNrRelief=c.AllowNrRelief,AllowDynamicRelief=c.AllowDynamicRelief,
        StopSlow=c.StopSlowGeneration,Cadence=c.Cadence,Adaptive=c.AdaptiveOutput,FollowRefresh=c.FollowRefresh,Protect=c.ProtectHud,Limit=c.LimitOriginal,
        Target=ResolveTarget(c,CachedRefreshTarget()),Original=c.OriginalLimit,UiDetect=Math.Clamp(c.UiDetection,0,2),FsrUi=SavedFsrUi(c)
    };
    internal readonly void Write(Configuration c){
        c.UseAutomaticOutput=false;
        c.PreferFlip=Flip;c.PreferGeneration=Generation;c.PreferIntel=Intel;
        c.PreferStreamline=Streamline;
        c.DlssEngine=Cuda?DlssFgEngine.XeSS:DlssFgEngine.Dlss;
        c.CudaFlow=Math.Clamp(Flow,0,3);
        c.XeFgMultiplier=ClampMultiplier(XeMultiplier);
        c.FgMultiplier=ClampMultiplier(Multiplier);
        c.StopSlowGeneration=StopSlow;
        c.BalanceFsrQueue=BalanceQueue;
        c.AllowNrRelief=AllowNrRelief;
        c.AllowDynamicRelief=AllowDynamicRelief;
        c.Cadence=Cadence;c.AdaptiveOutput=Adaptive;c.FollowRefresh=FollowRefresh&&!Adaptive;c.ProtectHud=Protect;c.LimitOriginal=Limit;
        if(Adaptive)c.OutputTarget=Math.Clamp(Target,60,480);
        c.OriginalLimit=Original;c.UiDetection=UiDetect;c.FsrUi=FsrUi;
    }
}

internal sealed unsafe partial class FrameGeneration
{
    internal volatile bool InWorld;
    internal bool WaitingForWorld=>!InWorld&&(Enabled||Combined);
    internal bool PlainFrames=>Flip||!InWorld||OriginalOnly;
    private bool stopSlow,resetInput=true;
    internal void UpdateGameplay(bool loggedIn,bool playerLoaded,bool stopIfSlow,bool gpose){
        // GPose may temporarily replace the local actor. Never open the
        // generation gate from a menu, or retain it after logout.
        bool active=loggedIn&&(playerLoaded||(gpose&&InWorld));
        if(stopSlow!=stopIfSlow){stopSlow=stopIfSlow;slowSamples=0;}
        if(InWorld==active)return;
        lock(gate){
            InWorld=active;
            frameBudget.Reset();
            pressure.Reset();latencyPolicy.Reset();
            TrackDeficit(0,0,0);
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
    private long lastDeficit,deficitUntil;
    internal bool GenerationBehind=>Environment.TickCount64<Volatile.Read(ref deficitUntil);
    private void TrackDeficit(long now,long inputs,long outputs){
        bool behind=inputs>0&&outputs*2<=inputs*3;
        bool sustained=behind&&lastDeficit!=0&&now-lastDeficit is >=1000 and <1800;
        lastDeficit=behind?now:0;
        Volatile.Write(ref deficitUntil,sustained?now+1500:0);
    }
    private bool SlowGeneration(bool belowInput){
        slowSamples=stopSlow&&InWorld&&belowInput?slowSamples+1:0;
        return slowSamples>=2;
    }
    private OutputMode? pendingMode;
    private bool pendingTrial;
    internal OutputMode ActiveMode=>Combined ? DlssActive ? NvMode : IntelActive ? OutputMode.IntelFlip : OutputMode.FsrFlip
        : Flip ? OutputMode.Flip : Enabled ? OutputMode.Fsr : OutputMode.Native;
    internal OutputMode SelectedMode=>pendingMode??ActiveMode;
    // Translate saved engines, commands and reconnects through the same adapter policy.
    internal OutputMode RouteEngine(OutputMode mode)=>!AdapterReady?mode:mode switch{
        OutputMode.IntelFlip when Rtx=>OutputMode.CudaFlip,
        OutputMode.CudaFlip when !Rtx=>OutputMode.IntelFlip,
        OutputMode.DlssFlip when !Rtx=>OutputMode.FsrFlip,
        _=>mode
    };
    internal OutputMode SettingsMode(Configuration c)=>RouteEngine(deferredOutput??(!autoFlipDone&&!c.UseAutomaticOutput&&!Changing
        ?OutputSettings.SavedMode(c):SelectedMode));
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
        if(Generates(SelectedMode))RequestMode(WithoutGeneration(SelectedMode));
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
        wanted=RouteEngine(wanted);
        if(!startup&&(pendingMode.HasValue?pendingTrial:trialRequested&&WantsFlip(ActiveMode)))wanted=OutputMode.Native;
        SetDisplayPolicy(exclusive,wanted);
        resumeStartup=startup;
    }
    private OutputMode WithoutGeneration(OutputMode wanted)=>
        WantsFlip(wanted)&&(KeepsFlip(OutputMode.Flip)||Runtimes.Fsr.Installed)?OutputMode.Flip:OutputMode.Native;
    private void SetDisplayPolicy(bool exclusive,OutputMode wanted){
        ExclusiveOutput=exclusive;
        if(CaptureConflict&&Generates(wanted))wanted=WithoutGeneration(wanted);
        log(exclusive?"独占全屏，暂停 Flip":"窗口模式，恢复输出设置");
        if(!autoFlipDone&&wanted==OutputMode.Flip&&!Changing)return;
        RequestMode(wanted);
    }
    internal void RequestMode(OutputMode mode,bool test=false){
        mode=RouteEngine(mode);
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
        if(verifyManualFlip)flipBlocked=false;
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
            if(Generates(mode)&&budget.Blocked){
                pendingMode=null;
                pendingTrial=false;
                resizeAfter=0;
                LastRequest=ActiveMode;
                ComboNote("显存保护中，暂不能开启补帧");
                return;
            }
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
            if(!KeepsFlip(mode)&&Runtimes.Missing(mode) is {} missing){
                pendingMode=null;
                ComboNote("缺少 "+missing.Description+"，请在运行库页安装");
                return;
            }
            if(engine!=0&&appliedCadence!=Cadence)ApplyCadence();
            if(mode==ActiveMode&&(mode!=OutputMode.IntelFlip||CanReuseXe)&&(!OutputSettings.IsStreamline(mode)||CanReuseNv(mode))){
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
