using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using GraphicsConfig = FFXIVClientStructs.FFXIV.Client.Graphics.Render.GraphicsConfig;
using RenderManager = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Manager;
using RenderTargetManager = FFXIVClientStructs.FFXIV.Client.Graphics.Render.RenderTargetManager;

namespace FramePerfect;

/// <summary>
/// How the game drives DLSS (reverse engineered from ffxiv_dx11.exe 2026.10.16):
///
///  * When GraphicsConfig.GraphicsRezoUpscaleType (+0x54) == 2 (DLSS), dynamic resolution is forced on,
///    whatever the "dynamic resolution" option says.
///  * The DLSS quality mode comes from a hidden byte GraphicsConfig+0x55
///    (0 auto, 1 DLAA, 2 UltraQuality, 3 Quality, 4 Balanced, 5 Performance, 6 UltraPerformance).
///    "Auto" picks Performance at 4K, Quality at 1440p, DLAA below 1080p.
///  * DlssManager::SelectMode asks NGX for the optimal / dynamic-min / dynamic-max render size of that mode.
///  * RenderTargetManager calls a callback (RTM+0x730) to get that range: height max = NGX max,
///    height min = NGX min. Its controller (RTM+0x700..0x714) then walks the height between those bounds
///    in 9/18-line steps based on GPU time vs the frame budget, but only while the camera moves.
///    That is why zooming the camera makes the resolution drop.
///  * The DLSS feature is created with InWidth/InHeight = optimal and the preset hint hard-coded to C (3).
///
/// Fix: force the mode byte, then report min = max = optimal to the render target manager so its
/// controller can never leave the chosen size. Optionally override the preset hint at feature creation.
/// </summary>
internal sealed unsafe class DlssController : IDisposable
{
    // RVA 0x374590  bool DlssManager::SelectMode(DlssManager*, uint2* displaySize, bool)
    private const string SigSelectMode = "40 57 41 56 48 83 EC 38 F6 81 81 01 00 00 01 4C 8B F2 48 8B F9 75 1B E8 ?? ?? ?? ??";

    // RVA 0x352350  bool RtmDlssRange(uint2* displaySize, uint2* optimal, uint2* min, uint2* max) (pointer stored at RTM+0x730)
    private const string SigRangeCallback = "48 89 5C 24 08 48 89 74 24 10 48 89 7C 24 18 41 56 48 83 EC 20 48 8B 05 ?? ?? ?? ?? 49 8B F9 49 8B F0";

    // The dynamic-resolution controller dispatches the same RTM notification
    // on a pending dynamic update or when leaving dynamic resolution. Its
    // handler requests a target-only update (+7B), not ResizeBuffers (+7A).
    private const string SigRtmRefresh = "80 7A 45 00 75 09 80 BB 08 07 00 00 00 75 5A 41 80 F8 02 74 06 80 7A 44 00 74 27 80 7A 45 00 74 1B 80 7A 48 00 75 42 0F B7 83 00 07 00 00";
    private const string SigRtmSubmit = "48 89 86 20 07 00 00 48 8B 05 ?? ?? ?? ?? C6 40 7B 01 B0 01";

    // RVA 0x374CB0  bool DlssManager::CreateFeature(DlssManager*)
    private const string SigCreateFeature = "40 56 48 83 EC 20 F6 81 81 01 00 00 01 48 8B F1 75 08 32 C0 48 83 C4 20";

    // RVA 0x375640  bool DlssEvaluate(DlssEvalArgs*) - runs on the render thread every frame DLSS is used
    private const string SigEvaluate = "40 55 53 48 8D AC 24 58 FF FF FF 48 81 EC A8 01 00 00 48 8B 05 ?? ?? ?? ?? 48 8B D9";

    // GraphicsConfig
    private const int CfgDepthOfField = 0x26;
    private const int CfgRadialBlur = 0x28;
    private const int CfgDynEnable = 0x44;
    private const int CfgDynActive = 0x45;
    private const int CfgDynRefresh = 0x48;
    private const int CfgDynThreshold = 0x49;
    private const int CfgRezoScale = 0x4C; // float, 3D resolution scale slider / 100
    private const int CfgUpscaleType = 0x54; // 1 = FSR, 2 = DLSS
    private const int CfgDlssMode = 0x55;

    // DlssManager (0x188 bytes)
    private const int DlssDisplay = 0xA0;
    private const int DlssOptimal = 0xA8;
    private const int DlssMin = 0xB0;
    private const int DlssMax = 0xB8;
    private const int DlssPerfQuality = 0xC0;
    private const int DlssPreset = 0xC4;
    private const int DlssUseRezoScale = 0x180;
    private const int DlssFlags = 0x181;

    // RenderTargetManager
    private const int RtmAppliedH = 0x700;
    private const int RtmTargetH = 0x702;
    private const int RtmMaxH = 0x704;
    private const int RtmMinH = 0x706;
    private const int RtmWasDynamic = 0x708;
    private const int RtmGpuMs = 0x70C;
    private const int RtmFrameAvg = 0x710;
    private const int RtmScale = 0x71C;
    private const int RtmScaleX = 0x720;
    private const int RtmScaleY = 0x724;

    // DlssManager committed copy of the 0xA0 block (compared every SelectMode; a mismatch recreates the feature)
    private const int DlssCommittedDisplay = 0xCC;

    // DlssEvalArgs (built at DlssManager+0xF8 by 0x374050, copied into the render command)
    private const int EvalOutputTexture = 0x08; // Kernel::Texture* of the DLSS output
    private const int EvalJitter = 0x28; // float2, from camera+0x278
    private const int EvalMvScale = 0x30; // float2, the game uses Device width/height (display size)
    private const int EvalDlss = 0x38;
    private const int EvalSubrect = 0x48; // uint2 render size (RTM+0x428)
    private const int EvalReset = 0x50; // byte

    // Kernel::Device
    private const int DevRequestResolutionChange = 0x7A;
    private const int DevWidth = 0x8C;
    private const int DevHeight = 0x90;

    private delegate byte SelectModeDelegate(nint dlss, uint* displaySize, byte flag);
    private delegate byte RangeCallbackDelegate(uint* displaySize, uint* optimal, uint* min, uint* max);
    private delegate byte CreateFeatureDelegate(nint dlss);
    private delegate byte EvaluateDelegate(nint args);

    private readonly Configuration config;
    private readonly FileLog log;

    private readonly Hook<SelectModeDelegate>? selectHook;
    private readonly Hook<RangeCallbackDelegate>? rangeHook;
    private readonly Hook<CreateFeatureDelegate>? createHook;
    private readonly Hook<EvaluateDelegate>? evalHook;

    private nint dlssManager;
    private byte? originalModeByte;
    internal bool KeepOnReload;
    internal int SavedMode => originalModeByte.HasValue ? originalModeByte.Value : -1;
    internal void Resume(int savedMode)
    {
        if(!HooksOk)return;
        originalModeByte=savedMode is >=0 and <=255 ? (byte)savedMode : null;
        pendingApply=forceRecreate=false;
        log.Info("DLSS retained on automatic reload");
    }
    private ((byte,bool,uint,uint,byte,byte,int),(uint,uint,uint,uint,uint,uint),(byte,byte,bool,bool))? lastSelect;
    private (byte,bool,(uint,uint),(uint,uint),(uint,uint,uint,uint),(uint,uint),bool)? lastRange;
    private bool selectFailed;
    private volatile bool pendingApply = true;
    private long nextStats;
    private long lastApplyRequest = -1001;
    private (byte, byte)? lastWatch;
    private readonly PoseDlss poseDlss=new();
    private readonly bool targetRefreshVerified;
    private long? verifyApplyAt;
    private bool forceRecreate = true;
    private bool stalledRecreate,stalledNrCreate;
    private volatile bool recoverNrCreate;

    public void RecoverNrCreate()
    {
        if (!HooksOk) return;
        recoverNrCreate = true;
        RequestHistoryReset("SodiumNR capture create flags");
        ApplyNow("SodiumNR capture create flags");
    }
    private readonly Sharpener sharpener;
    private string pendingApplyReason = "startup";
    private volatile bool historyResetPending;
    private string historyResetReason = string.Empty;


    // Shares the active frame generation backend with Present.
    public FramePacing? Pacing { get; set; }

    public string SharpenState => this.sharpener.State;


    private readonly CallbackLifetime callbacks=new();
    private long frames, sampledFrames;
    internal long SuccessfulFrames=>Interlocked.Read(ref frames);
    private long sampleTime=Stopwatch.GetTimestamp();
    private uint curW,curH,outW,outH;
    private int ngxMode;
    private DlssStatus status=new();

    public bool HooksOk { get; }
    internal ReShadeDepth? Depth { get; private set; }

    public DlssStatus Status => Volatile.Read(ref status);

    public DlssController(Configuration config, FileLog log)
    {
        this.config = config;
        this.log = log;

        using var process=Process.GetCurrentProcess();
        var module = process.MainModule!;
        log.Info($"==== SodiumXIV start | exe={module.FileName} base=0x{module.BaseAddress:X} game={ReadGameVersion(module.FileName)}");
        this.sharpener = new Sharpener(log);
        Depth=ReShadeDepth.Open();

        this.selectHook = this.TryHook<SelectModeDelegate>("DlssManager::SelectMode", SigSelectMode, this.SelectModeDetour, module.BaseAddress);
        this.rangeHook = this.TryHook<RangeCallbackDelegate>("RTM DLSS range callback", SigRangeCallback, this.RangeDetour, module.BaseAddress);
        this.createHook = this.TryHook<CreateFeatureDelegate>("DlssManager::CreateFeature", SigCreateFeature, this.CreateFeatureDetour, module.BaseAddress);
        this.evalHook = this.TryHook<EvaluateDelegate>("DLSS evaluate", SigEvaluate, this.EvaluateDetour, module.BaseAddress);

        HooksOk=selectHook!=null && rangeHook!=null && createHook!=null && evalHook!=null;
        if(!HooksOk){
            pendingApply=false;
            CloseHooks();
            log.Warn("DLSS 兼容性检查失败，未启用任何 DLSS Hook");
            return;
        }
        pendingApply=forceRecreate=config.Enabled;
        try{
            targetRefreshVerified=Plugin.SigScanner.TryScanText(SigRtmRefresh,out _) &&
                Plugin.SigScanner.TryScanText(SigRtmSubmit,out _);
        }catch(Exception e){log.Warn("RTM 入口检查失败 · "+e.Message);}
        if(!targetRefreshVerified)log.Warn("未识别 RTM 局部刷新，DLSS 设置等待游戏重新选档");
        this.LogConfig("startup");

        try{
            selectHook!.Enable();
            rangeHook!.Enable();
            createHook!.Enable();
            evalHook!.Enable();
        }catch(Exception e){
            HooksOk=false;
            pendingApply=false;
            CloseHooks();
            log.Error("DLSS 初始化已回滚 · "+e.Message);
        }
    }

    private void CloseHooks()
    {
        var cleanup=new Teardown(log.Warn);
        if(evalHook!=null)cleanup.Run(evalHook.Disable);
        if(createHook!=null)cleanup.Run(createHook.Disable);
        if(rangeHook!=null)cleanup.Run(rangeHook.Disable);
        if(selectHook!=null)cleanup.Run(selectHook.Disable);
        callbacks.Close(()=>{
            cleanup.Release(evalHook);
            cleanup.Release(createHook);
            cleanup.Release(rangeHook);
            cleanup.Release(selectHook);
            cleanup.Release(sharpener);
            cleanup.Release(Depth);
        });
    }

    private Hook<T>? TryHook<T>(string name, string sig, T detour, nint moduleBase) where T : Delegate
    {
        try
        {
            if (!Plugin.SigScanner.TryScanText(sig, out var address))
            {
                this.log.Error($"hook {name}: signature NOT found");
                return null;
            }

            var hook = Plugin.GameInterop.HookFromAddress(address, detour);
            this.log.Info($"hook {name}: found at ffxiv_dx11.exe+0x{address - moduleBase:X}");
            return hook;
        }
        catch (Exception e)
        {
            this.log.Error($"hook {name}: failed: {e.Message}");
            return null;
        }
    }

    // ------------------------------------------------------------------ hooks

    // Full size alone does not identify a driver override. Game-selected
    // DLAA also renders full size, but reports a different NGX mode.
    private readonly LockedDlssScale lockedScale=new();
    private byte LockedMode{
        get{
            var mode=(byte)config.Mode;
            return config.Enabled&&config.LockResolution&&!config.SkipsDlss&&mode is >=3 and <=6?mode:(byte)0;
        }
    }
    internal volatile bool ScaleForced;
    internal static bool ForcedFullSize(byte mode,int ngx,(uint W,uint H) render,(uint W,uint H) display)=>
        mode is >=3 and <=6&&ngx==PoseDlss.Ngx(mode)&&render.W!=0&&render.H!=0&&render==display;

    private byte SelectModeDetour(nint dlss, uint* displaySize, byte flag)
    {
        using var lease=callbacks.Enter();
        if(!lease.Entered)return selectHook!.OriginalDisposeSafe(dlss,displaySize,flag);
        this.dlssManager = dlss;
        var rebuild=Pacing?.Generation?.Rebuild;
        var cfg = (byte*)GraphicsConfig.Instance();
        var active = this.config.Enabled && this.config.Mode != DlssMode.GameDefault && cfg != null && cfg[CfgUpscaleType] == 2;

        var swappedScale = false;
        var swappedDynamic = false;
        byte dynamicBefore=cfg!=null?cfg[CfgDynActive]:(byte)0;
        byte requestedMode=0;
        var savedScale = 0f;
        byte modeBefore = cfg != null ? cfg[CfgDlssMode] : (byte)0;

        try
        {
            if (cfg != null && this.originalModeByte.HasValue && !active)
            {
                // plugin disabled / game-default mode: hand the game its own value back
                cfg[CfgDlssMode] = this.originalModeByte.Value;
                *(byte*)(dlss + DlssUseRezoScale) = 0;
            }

            if (!pendingApply && (this.recoverNrCreate || (this.forceRecreate && this.config.Enabled)) && cfg != null && cfg[CfgUpscaleType] == 2)
            {
                // Same trick the game uses in its own failure path: invalidate the committed block so
                // SelectMode sees a change, releases the feature and creates it again (with our preset).
                this.forceRecreate = false;
                this.recoverNrCreate = false;
                *(uint*)(dlss + DlssCommittedDisplay) = 0xFFFFFFFF;
                this.log.Enqueue("forcing DLSS feature re-creation (startup / preset / NR)");
            }

            if (active)
            {
                this.originalModeByte ??= cfg[CfgDlssMode];
                requestedMode=this.EffectiveModeCode();
                cfg[CfgDlssMode] = requestedMode;
                // Use an already confirmed ratio in GPose only when the game
                // will query that same mode. Leave the lobby's DLAA alone.
                swappedDynamic=dynamicBefore==0&&PoseDlss.NeedsMode(dynamicBefore,requestedMode,Plugin.ClientState.IsGPosing);
                var custom = this.config.Mode == DlssMode.Custom;
                bool useRatio=!custom&&displaySize!=null&&(dynamicBefore==1||swappedDynamic)&&requestedMode==LockedMode&&
                    lockedScale.UsesRatio(requestedMode,(displaySize[0],displaySize[1]));
                *(byte*)(dlss + DlssUseRezoScale) = (byte)(custom||useRatio ? 1 : 0);
                if (custom||useRatio)
                {
                    savedScale = *(float*)(cfg + CfgRezoScale);
                    *(float*)(cfg + CfgRezoScale) = custom?CustomScale:PresetScale.RatioFor((DlssMode)requestedMode);
                    swappedScale = true;
                }
            }
        }
        catch (Exception e)
        {
            this.log.Error($"SelectMode pre: {e}");
        }

        byte result;
        try
        {
            // With this flag clear the game bypasses the mode byte and picks DLAA.
            // Expose the requested mode only during this query, not during rendering.
            if(swappedDynamic)cfg[CfgDynActive]=1;
            result = this.selectHook!.Original(dlss, displaySize, flag);
        }
        finally
        {
            if(swappedDynamic)cfg[CfgDynActive]=dynamicBefore;
            if (swappedScale)
                *(float*)(cfg + CfgRezoScale) = savedScale;
        }

        try
        {
            var display=displaySize!=null?displaySize:(uint*)(dlss+DlssDisplay);
            uint w=*(uint*)(dlss+DlssOptimal),h=*(uint*)(dlss+DlssOptimal+4);
            int ngx=*(int*)(dlss+DlssPerfQuality);
            rebuild?.Selected(result!=0,dlss,w,h,display[0],display[1],ngx);
            ScaleForced=active&&result!=0&&config.Mode!=DlssMode.Custom&&
                ForcedFullSize(requestedMode,ngx,(w,h),(display[0],display[1]));
            lockedScale.Observe(ScaleForced&&dynamicBefore==1&&displaySize!=null?LockedMode:(byte)0,ngx,
                (display[0],display[1]),(w,h),(*(uint*)(dlss+DlssMin),*(uint*)(dlss+DlssMin+4)),
                (*(uint*)(dlss+DlssMax),*(uint*)(dlss+DlssMax+4)));
            poseDlss.Selected(dynamicBefore,requestedMode,ngx,active&&result!=0&&w!=0&&h!=0,
                Environment.TickCount64,(display[0],display[1]),w==display[0]&&h==display[1]);
            // The game asks every other frame. Format only when something changed.
            var state=(
                (result,displaySize!=null,display[0],display[1],modeBefore,cfg!=null?cfg[CfgDlssMode]:(byte)0,ngx),
                (w,h,*(uint*)(dlss+DlssMin),*(uint*)(dlss+DlssMin+4),*(uint*)(dlss+DlssMax),*(uint*)(dlss+DlssMax+4)),
                (*(byte*)(dlss+DlssUseRezoScale),*(byte*)(dlss+DlssFlags),swappedDynamic,active));
            if (state != this.lastSelect)
            {
                this.lastSelect = state;
                this.log.Enqueue($"SelectMode -> {(result != 0 ? "ok" : "FAILED")} | display={Dim(displaySize)} cfgMode {modeBefore}->{(cfg != null ? cfg[CfgDlssMode] : 0)} " +
                       $"| NGX mode={PerfQualityName(*(int*)(dlss + DlssPerfQuality))} optimal={Dim((uint*)(dlss + DlssOptimal))}{(ScaleForced?" (forced full size)":"")} " +
                       $"min={Dim((uint*)(dlss + DlssMin))} max={Dim((uint*)(dlss + DlssMax))} useRezoScale={*(byte*)(dlss + DlssUseRezoScale)} " +
                       $"flags=0x{*(byte*)(dlss + DlssFlags):X2}" + (swappedDynamic?" (GPose)":active ? string.Empty : " (pass-through)"));
            }

            bool failed=result==0&&active;
            if(failed&&!selectFailed)
                this.log.Enqueue("WARNING: DLSS SelectMode failed while forcing a mode; the game may fall back to FSR.");
            selectFailed=failed;
        }
        catch
        {
            // logging only
        }

        return result;
    }

    private byte RangeDetour(uint* displaySize, uint* optimal, uint* min, uint* max)
    {
        using var lease=callbacks.Enter();
        if(!lease.Entered)return rangeHook!.OriginalDisposeSafe(displaySize,optimal,min,max);
        var request=Pacing?.Generation?.Rebuild;
        var result = this.rangeHook!.Original(displaySize, optimal, min, max);

        try
        {
            // Outputs are uninitialised stack memory when the callback fails (FSR).
            bool known=result!=0&&optimal!=null&&min!=null&&max!=null;
            (uint,uint,uint,uint) original=known?(min[0],min[1],max[0],max[1]):default;
            var locked = false;

            if (result != 0 && this.config.Enabled && this.config.Mode != DlssMode.GameDefault && this.config.LockResolution &&
                optimal[0] != 0 && optimal[1] != 0)
            {
                // The RTM derives width = display.W * height / display.H. Make sure that never exceeds the width
                // the DLSS feature was created with.
                var h = optimal[1];
                if (displaySize[1] != 0)
                {
                    while (h > 1 && (ulong)displaySize[0] * h / displaySize[1] > optimal[0])
                        h--;
                }

                min[0] = max[0] = optimal[0];
                min[1] = max[1] = h;
                locked = true;
            }

            if(result!=0&&request is { AwaitingRange:true }&&displaySize!=null&&optimal!=null)
                request.RangeResolved(displaySize[0],displaySize[1],optimal[0],optimal[1]);

            var state=(result,displaySize!=null,displaySize!=null?(displaySize[0],displaySize[1]):default,
                known?(optimal[0],optimal[1]):default,original,known?(max[0],max[1]):default,locked);
            if (state != this.lastRange)
            {
                this.lastRange = state;
                this.log.Enqueue(result == 0
                ? $"RTM range -> no DLSS (FSR or DLSS unavailable) | display={Dim(displaySize)}"
                : $"RTM range -> ok | display={Dim(displaySize)} optimal={Dim(optimal)} NGX min={original.Item1}x{original.Item2} max={original.Item3}x{original.Item4}" +
                  (locked ? $" => LOCKED min=max={Dim(max)}" : " (game dynamic range)"));
            }
        }
        catch
        {
            // logging only
        }

        return result;
    }

    private byte CreateFeatureDetour(nint dlss)
    {
        using var lease=callbacks.Enter();
        if(!lease.Entered)return createHook!.OriginalDisposeSafe(dlss);
        var originalPreset = *(int*)(dlss + DlssPreset);
        var swapped = false;
        if (this.config.Enabled && this.config.Preset != PresetOverride.Game)
        {
            *(int*)(dlss + DlssPreset) = (int)this.config.Preset;
            swapped = true;
        }

        try
        {
            this.log.Enqueue($"CreateFeature: render={Dim((uint*)(dlss + DlssOptimal))} output={Dim((uint*)(dlss + DlssDisplay))} " +
                             $"mode={PerfQualityName(*(int*)(dlss + DlssPerfQuality))} preset {PresetName(originalPreset)} -> {PresetName(*(int*)(dlss + DlssPreset))}");
            return this.createHook!.Original(dlss);
        }
        finally
        {
            if (swapped)
                *(int*)(dlss + DlssPreset) = originalPreset;
        }
    }

    /// <summary>Set the DLSS Reset flag on the next evaluate: DLSS drops its history for one frame, and the
    /// RenoDX DLSS5 addon treats it as a scene cut (Neural Rendering history and stabilizer start over).</summary>
    public void RequestHistoryReset(string reason)
    {
        this.historyResetReason = reason;
        this.historyResetPending = true;
    }

    [ThreadStatic] internal static bool InGameDlss;

    private byte EvaluateDetour(nint args)
    {
        using var lease=callbacks.Enter();
        if(!lease.Entered)return evalHook!.OriginalDisposeSafe(args);
        float gmx = 0, gmy = 0;
        if (this.historyResetPending)
        {
            this.historyResetPending = false;
            try
            {
                *(byte*)(args + EvalReset) = 1;
                this.log.Enqueue($"forced DLSS history reset ({this.historyResetReason}); DLSS 5 sees it as a scene cut");
            }
            catch
            {
                // never block the frame
            }
        }

        try
        {
            gmx = *(float*)(args + EvalMvScale);
            gmy = *(float*)(args + EvalMvScale + 4);
            if (this.config.Enabled && this.config.MvScale == MotionVectorScale.RenderSize)
            {
                var sw = *(uint*)(args + EvalSubrect);
                var sh = *(uint*)(args + EvalSubrect + 4);
                if (sw != 0 && sh != 0)
                {
                    // keep the game's sign convention, only change the magnitude
                    *(float*)(args + EvalMvScale) = gmx < 0 ? -sw : sw;
                    *(float*)(args + EvalMvScale + 4) = gmy < 0 ? -sh : sh;
                }
            }
        }
        catch
        {
            // never block the frame
        }

        var replaced = this.Pacing?.Generation?.ReplaceDlss(args, EvalOutputTexture, EvalSubrect,
            EvalJitter, EvalMvScale, EvalReset) == true;
        byte result = 1;
        if (!replaced)
        {
            var previous = InGameDlss;
            InGameDlss = true;
            try { result = this.evalHook!.Original(args); }
            finally { InGameDlss = previous; }
        }

        if (result != 0)
        {
            var output = *(nint*)(args + EvalOutputTexture);
            try
            {
                // called every frame so the strength can glide to 0 as well as up
                this.sharpener.Apply(output, this.config.Enabled ? this.config.Sharpness : 0f);
            }
            catch (Exception e)
            {
                this.log.Enqueue($"sharpen exception: {e.Message}");
            }

        }

        try
        {
            var w = *(uint*)(args + EvalSubrect);
            var h = *(uint*)(args + EvalSubrect + 4);
            var jx = *(float*)(args + EvalJitter);
            var jy = *(float*)(args + EvalJitter + 4);
            var reset = *(byte*)(args + EvalReset);
            var umx = *(float*)(args + EvalMvScale);
            var umy = *(float*)(args + EvalMvScale + 4);
            if(result!=0) this.Pacing?.Generation?.Capture(w,h,jx,jy,umx,umy,reset,*(nint*)(args+EvalOutputTexture));
            var dlss = *(nint*)(args + EvalDlss);
            uint ow = 0, oh = 0;
            if (dlss != 0)
            {
                ow = *(uint*)(dlss + DlssDisplay);
                oh = *(uint*)(dlss + DlssDisplay + 4);
            }

            if(Depth is {} depth){
                if(result!=0&&w<ow&&h<oh){
                    var rt=RenderTargetManager.Instance();
                    var dev=Device.Instance();
                    var z=rt==null?null:rt->DepthStencil;
                    if(dev!=null&&dev->Width==ow&&dev->Height==oh&&z!=null&&z->ActualWidth==w&&z->ActualHeight==h){
                        var v=rt->Velocity;
                        var motion=v!=null&&v->ActualWidth==w&&v->ActualHeight==h&&v->TextureFormat==TextureFormat.R16G16_FLOAT
                            ?(nint)v->D3D11Texture2D:0;
                        depth.Publish((nint)dev->hWnd,(nint)z->D3D11Texture2D,w,h,ow,oh,motion);
                    }else depth.Clear();
                }else depth.Clear();
            }
            if(result!=0){
                curW=w;curH=h;outW=ow;outH=oh;
                ngxMode=dlss==0?-1:*(int*)(dlss+DlssPerfQuality);
                Interlocked.Increment(ref frames);
            }
        }
        catch
        {
            // statistics only
        }

        return result;
    }

    // ------------------------------------------------------------------ framework tick

    internal void RelieveDynamicResolution()
    {
        if(!HooksOk||!config.Enabled||config.LockResolution||config.Mode==DlssMode.GameDefault||
           pendingApply||verifyApplyAt.HasValue||forceRecreate||!FrameGeneration.GameForeground())return;
        var cfg=(byte*)GraphicsConfig.Instance();
        var rtm=(byte*)RenderTargetManager.Instance();
        var device=(byte*)Device.Instance();
        var live=Status;
        if(cfg==null||cfg[CfgUpscaleType]!=2||cfg[CfgDynActive]!=1||rtm==null||device==null||
           device[DevRequestResolutionChange]!=0||live.EvalsPerSecond<=0||live.OutputH!=*(uint*)(device+DevHeight))return;
        ushort applied=*(ushort*)(rtm+RtmAppliedH);
        ushort hint=FrameBudget.ScaleHint(live.OutputH,live.RenderH,applied,*(ushort*)(rtm+RtmTargetH),
            *(ushort*)(rtm+RtmMinH),*(ushort*)(rtm+RtmMaxH));
        if(hint==0)return;
        // Leave the mode, min/max, GPose and all user settings untouched.
        if(Interlocked.CompareExchange(ref *(ushort*)(rtm+RtmTargetH),hint,applied)==applied)
            log.Info($"GPU pressure: DLSS dynamic target {applied} -> {hint}");
    }

    public void Update(bool gpose)
    {
        // Spatial scaling also needs the worker barrier when NGX hooks are absent.
        var output=Pacing?.Generation;
        var ready=Device.Instance();
        if(output?.ResumeStalledRebuild(ready!=null&&ready->RequestResolutionChange==0)==true){
            forceRecreate|=stalledRecreate;
            recoverNrCreate|=stalledNrCreate;
            ApplyNow("previous output retired");
        }
        if (!HooksOk&&!pendingApply&&output?.Rebuild==null)return;
        // The DLSS mode is only re-selected when the render targets are rebuilt, so watch for the
        // situations where the game would otherwise keep a stale size (lobby -> in game, FSR -> DLSS).
        var cfg = (byte*)GraphicsConfig.Instance();
        if (HooksOk && cfg != null)
        {
            var watch = (cfg[CfgUpscaleType], cfg[CfgDynActive]);
            if (this.lastWatch.HasValue && this.lastWatch.Value != watch)
            {
                this.log.Info($"game state changed: upscaleType {this.lastWatch.Value.Item1}->{watch.Item1}, dynActive {this.lastWatch.Value.Item2}->{watch.Item2}");
            }
            var dev=Device.Instance();
            if(poseDlss.Rebuild(Environment.TickCount64,gpose,
                config.Enabled&&config.Mode!=DlssMode.GameDefault,EffectiveModeCode(),lastWatch,watch,
                dev==null?default:(dev->Width,dev->Height),config.Mode==DlssMode.Dlaa))
                ApplyNow("game state changed (lobby/zone or upscaler switch)");
            else if(poseDlss.ReusedOnEntry)
                log.Info("DLSS 已匹配当前画面，跳过重复入场重建");

            this.lastWatch = watch;
        }

        bool needsSelection=HooksOk&&cfg!=null&&cfg[CfgUpscaleType]==2;
        bool leftDlss=cfg!=null&&cfg[CfgUpscaleType]!=2;
        if(leftDlss)verifyApplyAt=null;
        if(ScaleForced&&needsSelection&&targetRefreshVerified&&cfg[CfgDynActive]==1&&!gpose&&LockedMode!=0&&
           output is {InWorld:true,Paused:false,Rebuild:null}&&Environment.TickCount64>=Volatile.Read(ref output.AreaReadyAt)&&
           ready!=null&&ready->RequestResolutionChange==0&&FrameGeneration.GameForeground()&&
           lockedScale.Request(LockedMode,(ready->Width,ready->Height)))
            ApplyNow("DLSS 档位返回全分辨率，按锁定比例刷新");
        if (pendingApply && Environment.TickCount64-lastApplyRequest>1000)
        {
            // Retire on the window thread without blocking its message pump. Both
            // manual edits and automatic zone/GPose/route changes take this path.
            verifyApplyAt=null;
            if(output?.CancelStalledRebuild(Environment.TickCount64)==true){
                (stalledRecreate,stalledNrCreate)=(forceRecreate,recoverNrCreate);
                pendingApply=forceRecreate=recoverNrCreate=false;
                log.Warn("DLSS rebuild cancelled before issuing the device request");
            }
            else if (output?.PrepareDlssRebuild()!=false &&
                RequestResolutionChange(pendingApplyReason,output,needsSelection))
            {
                poseDlss.Applied();
                if(needsSelection)verifyApplyAt=lastApplyRequest+3000;
            }
        }

        if (!pendingApply && this.verifyApplyAt.HasValue && Environment.TickCount64 >= this.verifyApplyAt.Value)
        {
            this.verifyApplyAt = null;
            if (output?.Rebuild is { AwaitingRange:true, Late:false } && needsSelection && FrameGeneration.GameForeground())
            {
                // A retry must never promote an internal size change to a swap-chain resize.
                var dev=Device.Instance();
                if(dev!=null&&dev->RequestResolutionChange==0&&
                   RefreshTargets((nint)cfg,(nint)RenderTargetManager.Instance(),targetRefreshVerified))
                    log.Warn("DLSS 尚未返回渲染范围，已再请求一次局部刷新");
            }
        }

        var tick=Environment.TickCount64;
        output?.ObserveRebuild(tick,pendingApply,leftDlss,Pacing?.HookOk==true);
        if(!HooksOk)return;
        if(tick>=nextStats){
            nextStats=tick+1000;
            PublishStatus();
        }
    }

    /// <summary>Re-run the game's render-target/DLSS setup after output retirement.</summary>
    public void ApplyNow(string reason)
    {
        this.pendingApplyReason = this.pendingApply && this.pendingApplyReason != reason ? $"{this.pendingApplyReason} + {reason}" : reason;
        this.pendingApply = true;
    }

    internal static bool RefreshTargets(nint config,nint targets,bool verified)
    {
        var cfg=(byte*)config;
        var rtm=(byte*)targets;
        if(!verified||cfg==null||rtm==null||cfg[CfgUpscaleType]!=2||
           cfg[CfgDynActive]>1||cfg[CfgDynRefresh]>1||rtm[RtmWasDynamic]>1)return false;
        // Leave the game in control of both heights and the active mode. It
        // consumes these flags when it queries the new min/max via RangeDetour.
        if(cfg[CfgDynActive]!=0)cfg[CfgDynRefresh]=1;
        else rtm[RtmWasDynamic]=1;
        return true;
    }

    private bool RequestResolutionChange(string reason,FrameGeneration? output=null,bool needsSelection=false)
    {
        var device = (byte*)Device.Instance();
        var cfg=(byte*)GraphicsConfig.Instance();
        var rtm=RenderTargetManager.Instance();
        if (device == null || rtm == null || cfg==null || device[DevRequestResolutionChange]!=0)
            return false;

        this.lastApplyRequest = Environment.TickCount64;
        output?.DlssRebuildIssued(lastApplyRequest,needsSelection);
        if(needsSelection&&output?.Rebuild is {} request)request.AwaitingRange=true;
        pendingApply=false;
        if(needsSelection||cfg[CfgUpscaleType]==2){
            bool notified=RefreshTargets((nint)cfg,(nint)rtm,targetRefreshVerified);
            if(notified&&needsSelection&&cfg[CfgDynActive]==1&&
               lockedScale.Activate(LockedMode,(*(uint*)(device+DevWidth),*(uint*)(device+DevHeight))))
                log.Info($"DLSS 锁定比例 · {config.Mode} · 改用 {PresetScale.RatioFor(config.Mode):P1}");
            log.Info($"DLSS 局部刷新 · {reason} · {(notified?"已通知渲染目标管理器":"等待游戏自行刷新")}");
        }else if(cfg[CfgUpscaleType]==1){
            device[DevRequestResolutionChange] = 1;
            log.Info($"Requested spatial render-target rebuild ({reason}); device size={*(uint*)(device + DevWidth)}x{*(uint*)(device + DevHeight)}");
        }
        return true;
    }

    // Only read game-owned memory during evaluation. The HUD consumes a managed snapshot.
    private void PublishStatus()
    {
        long now=Stopwatch.GetTimestamp();
        long total=Interlocked.Read(ref frames);
        long count=total-sampledFrames;
        double elapsed=Stopwatch.GetElapsedTime(sampleTime,now).TotalSeconds;
        sampleTime=now;
        sampledFrames=total;
        if(count==0 && status.EvalsPerSecond==0)return;
        Volatile.Write(ref status,new DlssStatus{
            EvalsPerSecond=count/Math.Max(.001,elapsed),
            RenderW=curW,RenderH=curH,OutputW=outW,OutputH=outH,
            NgxMode=PerfQualityName(ngxMode)
        });
    }

    // ------------------------------------------------------------------ helpers

    public float CustomScale => Math.Clamp(this.config.CustomScalePercent, 33f, 100f) / 100f;

    private byte EffectiveModeCode()
    {
        if (this.config.Mode != DlssMode.Custom)
            return (byte)this.config.Mode;

        // pick the NGX quality mode closest to the custom ratio (never UltraQuality: unsupported by DLSS 3.5+)
        var s = this.CustomScale;
        if (s >= 0.95f) return (byte)DlssMode.Dlaa;
        if (s >= 0.62f) return (byte)DlssMode.Quality;
        if (s >= 0.54f) return (byte)DlssMode.Balanced;
        if (s >= 0.42f) return (byte)DlssMode.Performance;
        return (byte)DlssMode.UltraPerformance;
    }

    public string DescribeSettings()
    {
        if (!this.config.Enabled)
            return "disabled";
        var mode = this.config.Mode == DlssMode.Custom ? $"Custom {this.config.CustomScalePercent:0.#}%" : this.config.Mode.ToString();
        return $"mode={mode} lock={(this.config.LockResolution ? "on" : "off")} preset={this.config.Preset} mv={this.config.MvScale} sharp={this.config.Sharpness:0.00}";
    }

    private void LogConfig(string reason) => this.log.Info($"settings ({reason}): {this.DescribeSettings()}");

    /// <param name="rebuild">false for settings that apply per frame (motion-vector scale).</param>
    public void OnSettingsChanged(bool rebuild = true)
    {
        this.LogConfig("changed");
        if (!rebuild)
            return;
        lockedScale.Reset();
        ScaleForced=false;
        this.lastSelect = null;
        this.lastRange = null;
        selectFailed = false;
        this.forceRecreate = true;
        this.ApplyNow("settings changed");
    }

    private static string ReadGameVersion(string exePath)
    {
        try
        {
            var ver = Path.Combine(Path.GetDirectoryName(exePath)!, "ffxivgame.ver");
            return File.Exists(ver) ? File.ReadAllText(ver).Trim() : "?";
        }
        catch
        {
            return "?";
        }
    }

    private static string Dim(uint* p) => p == null ? "null" : $"{p[0]}x{p[1]}";

    public static string PerfQualityName(int v) => v switch
    {
        0 => "Performance",
        1 => "Balanced",
        2 => "Quality",
        3 => "UltraPerformance",
        4 => "UltraQuality",
        5 => "DLAA",
        _ => $"#{v}",
    };

    private static string PresetName(int v) => v switch
    {
        0 => "Default",
        >= 1 and <= 15 => ((char)('A' + v - 1)).ToString(),
        _ => $"#{v}",
    };

    public void Dispose()
    {
        if(!HooksOk)return; // Already rolled back in the constructor.
        CloseHooks();
        if (KeepOnReload || (!this.config.Enabled && !this.originalModeByte.HasValue)) return;
        try
        {
            var cfg = (byte*)GraphicsConfig.Instance();
            if (cfg != null && this.originalModeByte.HasValue)
                cfg[CfgDlssMode] = this.originalModeByte.Value;
            var manager=(byte*)RenderManager.Instance();
            if (manager!=null && dlssManager!=0 && *(nint*)(manager+0x4220)==dlssManager)
                *(byte*)(this.dlssManager + DlssUseRezoScale) = 0;
            if(Pacing?.Generation?.OutputStillOwned==true)
                log.Info("DLSS unload: output still active, leave the rebuild to the game");
            else this.RequestResolutionChange("plugin unloaded, restoring game behaviour");
        }
        catch (Exception e)
        {
            this.log.Warn($"restore on dispose failed: {e.Message}");
        }

        this.log.Info("==== SodiumXIV stopped");
    }
}

internal sealed class DlssStatus
{
    public double EvalsPerSecond { get; init; }
    public uint RenderW { get; init; }
    public uint RenderH { get; init; }
    public uint OutputW { get; init; }
    public uint OutputH { get; init; }
    public string NgxMode { get; init; } = "?";
}
