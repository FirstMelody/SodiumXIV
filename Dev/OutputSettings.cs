using System.Text.Json.Serialization;

namespace FramePerfect;

internal enum OutputMode { Native, Flip, Fsr, FsrFlip, IntelFlip, DlssFlip, CudaFlip }

// Keep the saved startup choice separate from the live session and UI draft.
public record struct OutputSettings
{
    [JsonInclude] public bool Streamline,Cuda;
    [JsonInclude] public int Multiplier,XeMultiplier,Flow;
    [JsonInclude] public bool Flip,Generation,Intel,Adaptive,FollowRefresh,Protect,Limit,StopSlow,BalanceQueue;
    [JsonInclude] public bool AllowNrRelief,AllowDynamicRelief,LimitBackground;
    [JsonInclude] public bool? SmoothNameplates;
    [JsonInclude] public int Target,Original,BackgroundLimit,UiDetect,FsrUi,Rgb10;
    [JsonInclude] public FrameCadence Cadence;
    internal readonly OutputMode Mode=>Flip
        ? Generation ? Streamline ? (Cuda?OutputMode.CudaFlip:OutputMode.DlssFlip) : Intel ? OutputMode.IntelFlip : OutputMode.FsrFlip : OutputMode.Flip
        : Generation ? OutputMode.Fsr : OutputMode.Native;

    // Standalone FSR ignores the Flip engine and multiplier. Keep both for the return trip.
    internal readonly OutputSettings WithFsrCompatibility(bool enabled)=>
        this with {Flip=!enabled,Generation=enabled||Generation};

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
            "compat" or "compat on"=>OutputMode.Fsr,
            "compat off"=>Read(c,current).WithFsrCompatibility(false).Mode,
            // Preserve existing macros that switch windows without enabling generation.
            "filters" or "filters on"=>OutputMode.Native,
            "filters off"=>OutputMode.Flip,
            "off"=>off,
            "fg"=>current is OutputMode.Fsr or OutputMode.FsrFlip?off:fsr,
            "flip"=>OutputMode.Flip,
            "dlssg"=>OutputMode.DlssFlip,
            "dlssgxefg"=>OutputMode.CudaFlip,
            "xefg" when current is OutputMode.IntelFlip or OutputMode.CudaFlip=>off,
            "xefg" or "xefg on"=>OutputMode.IntelFlip,
            "combo" when current is OutputMode.Fsr or OutputMode.FsrFlip or OutputMode.IntelFlip or OutputMode.DlssFlip or OutputMode.CudaFlip=>off,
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
        SmoothNameplates=c.SmoothNameplates??true,
        Rgb10=Math.Clamp(c.Rgb10,0,2),
        XeMultiplier=ClampMultiplier(c.XeFgMultiplier),
        Multiplier=ClampMultiplier(c.FgMultiplier),
        Intel=mode is OutputMode.IntelFlip || (mode!=OutputMode.FsrFlip && c.PreferIntel),
        BalanceQueue=c.BalanceFsrQueue,AllowNrRelief=c.AllowNrRelief,AllowDynamicRelief=c.AllowDynamicRelief,
        StopSlow=c.StopSlowGeneration,Cadence=c.Cadence,Adaptive=c.AdaptiveOutput,FollowRefresh=c.FollowRefresh,Protect=c.ProtectHud,Limit=c.LimitOriginal,
        LimitBackground=c.LimitBackground,BackgroundLimit=OriginalFrameLimiter.ClampBackground(c.BackgroundLimit),
        Target=ResolveTarget(c,CachedRefreshTarget()),Original=c.OriginalLimit,UiDetect=Math.Clamp(c.UiDetection,0,2),FsrUi=SavedFsrUi(c)
    };
    internal readonly bool OnlyBackgroundChanged(OutputSettings current)=>
        this!=current&&(this with {LimitBackground=current.LimitBackground,BackgroundLimit=current.BackgroundLimit})==current;
    internal readonly void WriteBackground(Configuration c){
        c.LimitBackground=LimitBackground;c.BackgroundLimit=OriginalFrameLimiter.ClampBackground(BackgroundLimit);
    }
    internal readonly void WriteMode(Configuration c){
        c.UseAutomaticOutput=false;
        c.DisableFlipForDiagnostics=!Flip;
        c.PreferFlip=Flip;c.PreferGeneration=Generation;c.PreferIntel=Intel;
        c.PreferStreamline=Streamline;
        c.DlssEngine=Cuda?DlssFgEngine.XeSS:DlssFgEngine.Dlss;
    }
    internal readonly void Write(Configuration c){
        WriteMode(c);
        c.CudaFlow=Math.Clamp(Flow,0,3);
        c.SmoothNameplates=SmoothNameplates;
        c.Rgb10=Math.Clamp(Rgb10,0,2);
        c.XeFgMultiplier=ClampMultiplier(XeMultiplier);
        c.FgMultiplier=ClampMultiplier(Multiplier);
        c.StopSlowGeneration=StopSlow;
        c.BalanceFsrQueue=BalanceQueue;
        c.AllowNrRelief=AllowNrRelief;
        c.AllowDynamicRelief=AllowDynamicRelief;
        c.Cadence=Cadence;c.AdaptiveOutput=Adaptive;c.FollowRefresh=FollowRefresh&&!Adaptive;c.ProtectHud=Protect;c.LimitOriginal=Limit;
        if(Adaptive)c.OutputTarget=Math.Clamp(Target,60,480);
        WriteBackground(c);
        c.OriginalLimit=Original;c.UiDetection=UiDetect;c.FsrUi=FsrUi;
    }
}

internal sealed unsafe partial class FrameGeneration
{
    internal volatile bool InWorld;
    internal bool WaitingForWorld=>!InWorld&&(Enabled||Combined);
    internal bool PlainFrames=>Flip||!InWorld||OriginalOnly||LightFrames;
    internal const string LightFrameMessage="请先关闭 Lightwarden 补帧";
    private volatile bool lightFrames;
    internal bool LightFrames=>lightFrames;

    // The standalone plugin owns its settings. Stop our live session through
    // the normal output queue, without committing a change to the user's preset.
    internal bool SetLightFrames(bool active,Configuration saved){
        if(lightFrames==active)return false;
        lightFrames=active;
        if(!active)return false;
        bool conflict=Generates(ActiveMode)||Generates(SelectedMode)||Generates(SettingsMode(saved))||
            PendingSettings is {Generation:true}||RestartRequest!=null||generationResume!=null||
            (!autoFlipDone&&saved.UseAutomaticOutput&&AllowsAutoFg(saved)&&!Rtx);
        if(!conflict)return false;
        // Preserve an explicit request for non-generating output already in flight.
        if(pendingMode is not (OutputMode.Native or OutputMode.Flip))
            RequestMode(Flip?OutputMode.Flip:OutputMode.Native);
        return true;
    }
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
            pressure.Reset();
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
    // A user request can outlive the settings window. Keep it separate from
    // the saved configuration, including while another tab calls Save().
    internal OutputSettings? PendingSettings {get;private set;}
    private OutputMode beforeSettings;
    private bool confirmedGeneration;
    private void UseSettings(OutputSettings settings,Configuration saved){
        UseSeparateHud();
        SeparateHud=settings.Protect;
        UiDetect=settings.UiDetect;
        FsrUi=settings.FsrUi;
        Cadence=settings.Cadence;
        ConfigureGeneration(saved);
    }
    internal void StageOutput(OutputSettings settings,Configuration saved){
        if(settings.Flip&&settings.Generation&&AdapterReady)
            settings.SelectEngine(!Rtx&&settings.EngineIndex==2?0:settings.EngineIndex,Rtx);
        StageSettings(settings,saved);
        RequestMode(settings.Mode);
    }
    private void StageSettings(OutputSettings settings,Configuration saved){
        if(PendingSettings==null){
            // Native is temporary while a suspended output waits for new frames.
            beforeSettings=Rebuild is { Late:true, Deferred:{} deferred }?deferred:
                !pendingTrial&&(isolatingDlss||resizeAfter!=0)?SelectedMode:ActiveMode;
        }
        PendingSettings=settings;
        confirmedGeneration=false;
        XeFallback="";
        UseSettings(settings,saved);
    }
    internal void CancelSettings(Configuration saved){
        PendingSettings=null;
        UseSettings(OutputSettings.Read(saved,beforeSettings),saved);
        RequestMode(beforeSettings);
    }
    // RequestMode, adapter validation and the first successful presentation
    // occur on different ticks. Never commit a fallback, trial or failed start.
    internal bool? FinishOutput(Configuration saved){
        if(PendingSettings is not {} draft||Changing||deferredOutput!=null)return null;
        bool accepted=ActiveMode==draft.Mode && DlssError.Length==0 &&
            !(draft.Generation&&(budget.Blocked||LightFrames));
        if(accepted&&draft.Mode!=OutputMode.Native){
            if(Paused)return null;
            if(draft.Mode==OutputMode.Fsr ? Volatile.Read(ref total)==0 :
               !showing||draft.Generation&&(!InWorld||!confirmedGeneration))return null;
        }
        PendingSettings=null;
        if(accepted){
            if(tryingOnRestart)draft.WriteMode(saved);
            else draft.Write(saved);
        }
        else{
            // A one-shot startup attempt must not leave a saved FSR or
            // plain Flip configuration off after an unsuccessful bind.
            if(tryingOnRestart&&ActiveMode==OutputMode.Native&&
               (saved.UseAutomaticOutput||!OutputSettings.IsStreamline(OutputSettings.SavedMode(saved))))
                autoFlipDone=false;
            string note=FallbackNote;
            UseSettings(OutputSettings.Read(saved,OutputSettings.SavedMode(saved)),saved);
            if(note.Length!=0&&Combined&&!DlssActive)UseFullFrame(note);
        }
        tryingOnRestart=false;
        return accepted;
    }
    private OutputMode? pendingMode;
    private bool pendingTrial;
    internal OutputMode ActiveMode=>Combined ? DlssActive ? NvMode : IntelActive ? OutputMode.IntelFlip : OutputMode.FsrFlip
        : Flip ? OutputMode.Flip : Enabled ? OutputMode.Fsr : OutputMode.Native;
    internal OutputMode SelectedMode=>pendingMode??Rebuild?.Deferred??ActiveMode;
    // Translate saved engines, commands and reconnects through the same adapter policy.
    internal OutputMode RouteEngine(OutputMode mode)=>!AdapterReady?mode:mode switch{
        OutputMode.IntelFlip when Rtx=>OutputMode.CudaFlip,
        OutputMode.CudaFlip when !Rtx=>OutputMode.IntelFlip,
        OutputMode.DlssFlip when !Rtx=>OutputMode.FsrFlip,
        _=>mode
    };
    internal OutputMode SettingsMode(Configuration c)=>RouteEngine(deferredOutput??memoryResume??(!autoFlipDone&&!c.UseAutomaticOutput&&!Changing
        ?OutputSettings.SavedMode(c):SelectedMode));
    internal bool Changing=>isolatingDlss||pendingMode.HasValue;
    internal OutputMode LastRequest {get;private set;}
    internal volatile bool Paused;
    private static bool Generates(OutputMode mode)=>mode is OutputMode.Fsr or OutputMode.FsrFlip or OutputMode.IntelFlip or OutputMode.DlssFlip or OutputMode.CudaFlip;

    private OutputMode? deferredOutput;
    private bool resumeStartup;
    private readonly DisplayProbe displayProbe=new();
    internal bool ExclusiveOutput {get;private set;}
    internal uint DisplayWidth {get;private set;}
    internal uint DisplayHeight {get;private set;}
    internal void CheckDisplay(Configuration config,bool trial){
        bool exclusive=trial;
        if(trial){
            displayProbe.MarkTrial();
        }else{
            var dev=FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Device.Instance();
            var chain=dev==null?null:dev->SwapChain;
            nint source=chain==null?0:(nint)chain->DXGISwapChain;
            uint devW=dev==null?0:dev->Width,devH=dev==null?0:dev->Height;
            bool resizing=dev!=null&&dev->RequestResolutionChange!=0;
            bool foreground=GameForeground();
            bool activeOutput=Combined&&!Paused&&session!=0;
            bool hasSize=DisplayWidth!=0&&DisplayHeight!=0;
            long now=Environment.TickCount64;
            if(Plugin.GameConfig.System.TryGetUInt("ScreenMode",out var screenMode))displayProbe.ObserveMode(now,screenMode);
            if(displayProbe.ShouldProbe(now,source,devW,devH,resizing,foreground,activeOutput,ExclusiveOutput,hasSize)){
                // The output size is known even before the first DLSS/XeSS frame.
                var sampled=SwapChainStatus.Exclusive(out var width,out var height);
                if(width!=0&&height!=0){DisplayWidth=width;DisplayHeight=height;}
                exclusive=sampled??ExclusiveOutput;
                displayProbe.Record(now,source,devW,devH,resizing,foreground,activeOutput,exclusive,
                    sampled.HasValue,DisplayWidth!=0&&DisplayHeight!=0);
            }else{
                exclusive=ExclusiveOutput;
            }
        }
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
    private void SetDisplayPolicy(bool exclusive,OutputMode wanted){
        ExclusiveOutput=exclusive;
        log(exclusive?"独占全屏，暂停 Flip":"窗口模式，恢复输出设置");
        if(!autoFlipDone&&wanted==OutputMode.Flip&&!Changing)return;
        RequestMode(wanted);
    }
    internal void RequestMode(OutputMode mode,bool test=false){
        if(LightFrames&&Generates(mode)){mode=Flip?OutputMode.Flip:OutputMode.Native;test=false;}
        RestartRequest=null;
        tryingOnRestart=false;
        CancelMemoryResume();
        generationResume=null;
        ForgetStalledOutput();
        UseSeparateHud();
        if(Rebuild is { Late:true })Rebuild=null;
        mode=RouteEngine(mode);
        CancelAutomaticFg();
        resumeStartup=false;
        autoFlipDone=true;
        if(flipCheck!=null)FinishFlipCheck(true);
        deferredOutput=null;
        if(ExclusiveOutput&&WantsFlip(mode)){
            // A second window cannot show over exclusive fullscreen. Only FSR FG
            // can generate inside the game's own chain, so it stands in for all.
            if(!test&&mode!=OutputMode.Native)deferredOutput=mode;
            mode=!test&&Generates(mode)&&Runtimes.Fsr.Installed
                ?OutputMode.Fsr:OutputMode.Native;
        }
        verifyManualFlip=WantsFlip(mode);
        if(verifyManualFlip){flipBlocked=false;colorRestarts=resizeRetries=0;}
        DlssError="";
        LastRequest=mode;
        emptyGenerationWindows=0;
        resizeAfter=0;
        if(OutputSettings.IsStreamline(mode)){
            test=false;
            if(!CanReuseNv(mode))CheckDlss(mode);
            else CheckFrameProfile();
        }
        pendingMode=mode;
        pendingTrial=test;
    }
    private void EnsureFlipBridge(){
        if(module==0)Load();
        if(flipEligible==null)throw new IOException("原生桥缺少窗口检查接口");
    }
    private long resizeFirstCheck;
    private bool CanCheckResize(long now,bool foreground){
        if(!foreground){resizeFirstCheck=0;return false;}
        if(resizeFirstCheck<resizeAfter)resizeFirstCheck=now;
        return true;
    }
    // Run at the framework boundary. The standalone renderer owns its worker
    // until Present releases it. Never join it or wait for a render callback here.
    private void ApplyPending(){
        if(isolatingDlss)return;
        if((pendingMode==null&&retiringWorker==null)||!Monitor.TryEnter(gate))return;
        try{
            if(disposed||inside||Retiring()||pendingMode is not { } mode)return;
            // A rebuild or recovery can repopulate the queue without RequestMode.
            if(LightFrames&&Generates(mode)){
                RequestMode(Flip?OutputMode.Flip:OutputMode.Native);
                mode=LastRequest;
            }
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
                if(now<resizeAfter)return;
                // A request made during a rebuild can be the first ever Flip
                // start. AutoFlip and DlssReady have not necessarily run yet.
                try{EnsureFlipBridge();}
                catch(Exception ex){
                    pendingMode=null;
                    pendingTrial=false;
                    resizeAfter=0;
                    flipBlocked=true;
                    FinishFlipCheck(true);
                    OutputFailure("窗口检查失败，保留原生输出 · "+ex.Message);
                    return;
                }
                if(!CanCheckResize(now,GameForeground()))return;
                var dev=FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Device.Instance();
                var source=dev==null||dev->SwapChain==null?0:(nint)dev->SwapChain->DXGISwapChain;
                if(source==0||flipEligible(source)!=0){
                    if(now-resizeFirstCheck<5000)return;
                    resizeAfter=0;
                    pendingMode=null;
                    OutputFailure("窗口与游戏分辨率不匹配，已恢复原生输出");
                    return;
                }
                resizeAfter=0;
            }
            if(OutputSettings.IsStreamline(mode)&&!CanReuseNv(mode)){
                bool ready=StartupWindowReady();
                if(!DlssReady(mode)||!ready)return;
            }
            if(!KeepsFlip(mode)&&Runtimes.Missing(mode) is {} missing){
                pendingMode=null;
                ComboNote("缺少 "+missing.Description+"，请在运行库页安装");
                return;
            }
            if(engine!=0&&appliedCadence!=Cadence)ApplyCadence();
            if(!ColorNeedsRestart&&mode==ActiveMode&&(mode!=OutputMode.IntelFlip||CanReuseXe)&&(!OutputSettings.IsStreamline(mode)||CanReuseNv(mode))){
                if(!pendingTrial){
                    trialRequested=false;
                    trialEnd=combinedDeadline=0;
                }
                pendingMode=null;
                return;
            }
            if(!ColorNeedsRestart&&TryKeepSwapChain(mode)){pendingMode=null;return;}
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
