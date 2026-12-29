using Dalamud.Bindings.ImGui;
using Dalamud.IoC;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
namespace FramePerfect;

public sealed partial class Plugin
{
    [PluginService] internal static IGameInteropProvider GameInterop {get;private set;}=null!;
    [PluginService] internal static ISigScanner SigScanner {get;private set;}=null!;
    [PluginService] internal static INotificationManager Notifications {get;private set;}=null!;
    [PluginService] internal static IPluginLog PluginLog {get;private set;}=null!;
    [PluginService] internal static IDalamudPluginInterface PluginInterface {get;private set;}=null!;
    [PluginService] internal static IClientState ClientState {get;private set;}=null!;
    [PluginService] internal static ICondition Condition {get;private set;}=null!;
    [PluginService] internal static IGameGui GameGui {get;private set;}=null!;
    [PluginService] internal static IPlayerState PlayerState {get;private set;}=null!;
    [PluginService] internal static IGameConfig GameConfig {get;private set;}=null!;
    private DlssController? dlss;
    private FrameGeneration? fg;
    private FramePacing? pacing;
    private Configuration quality = new();
    private bool applyNrDlss;
    private bool fixedScale=true,applyQuality,antiLag2,earlyWait;
    private int mvScale,mode,preset,reflexMode,superResolution;
    private float scale=66.7f,sharp;
    private XeScale xeDraft=XeScale.Default;
    private XeScale SavedXe=>XeScale.From(quality.XeSpatialMode,quality.XeSpatialPercent,quality.XeSpatialLock,quality.XeSpatialSharpness);
    private string qualityInfo="", inputInfo="";
    private string qualityDir="";
    private long nextQualityInit;
    private long nextInputs;
    private static readonly DlssMode[] Modes=[DlssMode.GameDefault,DlssMode.Dlaa,DlssMode.Quality,DlssMode.Balanced,DlssMode.Performance,DlssMode.UltraPerformance,DlssMode.Custom];
    private static readonly PresetOverride[] Presets=[PresetOverride.Game,PresetOverride.NvidiaDefault,PresetOverride.F,PresetOverride.J,PresetOverride.K,PresetOverride.L,PresetOverride.M];
    private void InitQuality(string dir)
    {
        qualityDir=dir;
        try
        {
            if(pi.InstalledPlugins.Any(p=>p.IsLoaded && p.InternalName is "FramePerfect" or "FramePerfectCN" or "XivDlssFix"))
                throw new InvalidOperationException("请先停用 FramePerfectCN、Frame Perfect 或 DLSS Fix");
            quality=pi.GetPluginConfig() as Configuration ?? new Configuration{UseAutomaticOutput=true,Mode=DlssMode.GameDefault,Preset=PresetOverride.Game,Reflex=ReflexMode.On,Enabled=false};
            OutputSettings.RestoreFlipPreference(quality);
            quality.GraphicsPresets=(quality.GraphicsPresets??[]).Where(p=>p!=null&&GraphicsPreset.ValidName(p.Name))
                .DistinctBy(p=>p.Name,StringComparer.OrdinalIgnoreCase).ToList();
            LoadQualityDraft(GraphicsPreset.Capture("",quality,OutputSettings.SavedMode(quality)).NormalizeQuality());
            quality.Mode=Modes[mode];
            quality.Preset=Presets[preset];
            quality.Reflex=(ReflexMode)reflexMode;
            quality.CustomScalePercent=scale;
            quality.Sharpness=sharp/100;
            quality.MvScale=(MotionVectorScale)mvScale;
            quality.OriginalLimit=Math.Clamp(quality.OriginalLimit,30,360);
            quality.OutputTarget=Math.Clamp(quality.OutputTarget,60,480);
            if(!Enum.IsDefined(quality.Cadence))quality.Cadence=FrameCadence.Balanced;
            fg=new FrameGeneration(dir,Write){SeparateHud=quality.ProtectHud,UiDetect=quality.UiDetection,FsrUi=OutputSettings.SavedFsrUi(quality),Cadence=quality.Cadence};
            Interlocked.Exchange(ref checkCapturePlugins,1);
            fg.GpuMonitor=gpuLoad;
            fg.AdoptWorker();
            fg.RestartRequest=FrameGeneration.TakeRestartRequest(quality);
            if(fg.RestartRequest!=null)quality.Save();
            fg.ConfigureGeneration(quality);
            fg.InitHud();
            pacing=new FramePacing(quality,log){Generation=fg};
            fg.SourceTiming=pacing.History;
            // Older builds saved false here when a game update broke the hooks.
            quality.Enabled|=WantsDlss;
            dlss=new DlssController(quality,log){Pacing=pacing};
            Write($"画质模块 {dlss.HooksOk} · Present {pacing.HookOk}");
        }
        catch(Exception e){qualityInfo=e.Message;Write("画质 "+e);DisposeQuality();}
    }
    // Derived from the choices only. Hook availability is runtime state and
    // must never be written into the saved configuration.
    private bool WantsDlss=>mode!=0||preset!=0||quality.Sharpness>0||mvScale!=0;
    private readonly CleanWindowCompat cleanWindow=new();
    private AcrylicNameplates? acrylicNameplates;
    // Separate, so a Dalamud without Harmony only loses this fix.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void RefreshAcrylic(Version? version)=>(acrylicNameplates??=new(Write)).Refresh(version);
    private int checkCapturePlugins=1;
    private void OnActivePluginsChanged(IActivePluginsChangedEventArgs _){
        Interlocked.Exchange(ref checkCapturePlugins,1);
        Interlocked.Exchange(ref lightCheckPlugins,1);
        scanRequested=true;
    }

    private void UpdateQuality()
    {
        if(fg==null)
        {
            if(qualityDir.Length==0 || !ClientState.IsLoggedIn || Environment.TickCount64<nextQualityInit) return;
            nextQualityInit=Environment.TickCount64+3000;
            InitQuality(qualityDir);
            if(fg==null)return;
        }
        try
        {
            // Earliest framework callback available here, before plugin rendering work.
            if(Condition[ConditionFlag.BetweenAreas]||Condition[ConditionFlag.BetweenAreas51])
                Volatile.Write(ref fg.AreaReadyAt,Environment.TickCount64+3000);
            var pose=inGPose;
            fg.UpdateGameplay(ClientState.IsLoggedIn,PlayerState.IsLoaded,quality.StopSlowGeneration,pose);
            UpdateNameplates(fg);
            OutputSettings.SampleRefresh();
            fg.ConfigureGeneration(quality);
            if(pacing!=null)pacing.FrameStart();
            else fg.LimitOriginalFrame(quality);
            if(Interlocked.Exchange(ref checkCapturePlugins,0)!=0){
                var plugins=pi.InstalledPlugins;
                var acrylic=plugins.FirstOrDefault(p=>p.IsLoaded && p.InternalName.Equals("AcrylicXIV",StringComparison.OrdinalIgnoreCase));
                fg.AcrylicLoaded=acrylic!=null;
                if(acrylic!=null||acrylicNameplates!=null)
                    try{RefreshAcrylic(acrylic?.Version);}
                    catch(Exception e){Write("AcrylicXIV 铭牌处理不可用："+e.GetBaseException().Message);}
                var capture=plugins.FirstOrDefault(p=>p.IsLoaded && p.InternalName.Equals("CleanWindow",StringComparison.OrdinalIgnoreCase));
                if(cleanWindow.Refresh(capture?.Version)){
                    Write($"CleanWindow {cleanWindow.LoadedVersion} · {CleanWindowCompat.Warning}");
                    Notifications.AddNotification(new Notification{
                        Title="SodiumXIV",Content=CleanWindowCompat.Warning,Type=NotificationType.Warning
                    });
                }
            }
            FinishSettings(fg);
            if(applyQuality)ApplyQualityChanges();
            fg?.UpdateXe(!NrOwnsDlss() && quality.SkipsDlss,quality.FsrUpscaling,dlss?.HooksOk==true,SavedXe);
            // Pre-SR TargetW is the dynamic render width. Anchor limits to
            // display pixels so a varying render scale cannot churn NR buffers.
            fg?.CheckBudget(nrRouted?standalone:null,dlss?.Status.OutputW??0,quality.AllowNrRelief,snapshot.ModelUs,LightEnabled&&fullPanel!=null);
            fg?.CheckDisplay(quality,trial.Owned);
            if(fg is {AdapterReady:true} ready)ApplyStartupDefaults(ready);
            if(fg is { RouteRebuildRequested:true } && dlss!=null){
                fg.RouteRebuildRequested=false;
                dlss.ApplyNow("upscaler route or spatial scale");
            }
            dlss?.Update(pose);
            fg?.AutoFlip(quality,trial.Owned);
            fg?.OutputTick();
            if(fg?.TakeBindingNotice() is string warning){
                try{
                    Notifications.AddNotification(new Notification{
                        Title="SodiumXIV · 补帧未启动",Content=warning,Type=NotificationType.Warning
                    });
                }catch(Exception ex){Write("补帧通知失败 · "+ex.Message);}
            }
            if(!pose&&fg is {RequestScaleStep:true,Combined:true,Paused:false}&&quality.AllowDynamicRelief)
                dlss?.RelieveDynamicResolution();
            SampleDiagnostics();
            if(visible && page==2 && Environment.TickCount64>=nextInputs)
            {
                nextInputs=Environment.TickCount64+5000;
                inputInfo=FrameInputs.Read();
            }
        }
        catch(Exception e){qualityInfo=e.Message;Write("画质更新 "+e);DisposeQuality();}
    }
    private bool checkedStartupEngine;
    private void ApplyStartupDefaults(FrameGeneration gen)
    {
        if(checkedStartupEngine&&quality.StartupScaleApplied)return;
        var device=DeviceForPreset(gen);
        // Also repair the automatic 0.17.16 choice after scale setup. Explicit
        // output settings opt out of automatic routing in OutputSettings.Write.
        if(!checkedStartupEngine&&quality.UseAutomaticOutput&&device.Gpu==PresetGpu.Rtx50&&
            (!quality.PreferStreamline||quality.DlssEngine!=DlssFgEngine.XeSS)){
            quality.PreferStreamline=true;
            quality.DlssEngine=DlssFgEngine.XeSS;
            if(quality.StartupScaleApplied)quality.Save();
        }
        checkedStartupEngine=true;
        if(quality.StartupScaleApplied)return;
        if(!device.HasSize||(gen.Rtx&&dlss?.HooksOk!=true)||pendingPreset!=null||QualityEdited)return;
        if(device.ApplyStartupScale(quality)){
            var current=CurrentPreset(gen);
            LoadQualityDraft(current);
            if(gen.Rtx)dlss!.OnSettingsChanged();
            Write($"自动超分 · {device.Adapter} · {device.Width}×{device.Height} · {PresetSize(current,device)}");
        }
        quality.Save();
    }
    private void ApplyQualityChanges()
    {
        applyQuality=false;
        quality.StartupScaleApplied=true;
        var rebuild=quality.Mode!=Modes[mode] || quality.Preset!=Presets[preset] ||
            quality.LockResolution!=fixedScale || (Modes[mode]==DlssMode.Custom && quality.CustomScalePercent!=scale);
        if(quality.MvScale!=(MotionVectorScale)mvScale){
            quality.MvScale=(MotionVectorScale)mvScale;
            dlss?.RequestHistoryReset("DLSS motion scale");
        }
        quality.Mode=Modes[mode];quality.Preset=Presets[preset];quality.LockResolution=fixedScale;
        quality.CustomScalePercent=scale;
        if(!applyNrDlss){
            if(fg is {Rtx:false,NeedsXeAttention:true}&&xeDraft!=SavedXe)fg.RetryXe();
            quality.XeSpatialMode=xeDraft.Mode;
            quality.XeSpatialPercent=xeDraft.Percent;
            quality.XeSpatialLock=xeDraft.Locked;
            quality.XeSpatialSharpness=xeDraft.Sharpness;
            quality.Sharpness=sharp/100f;
            quality.AntiLag2=antiLag2;
            quality.EarlyFrameWait=earlyWait;
            quality.Reflex=(ReflexMode)reflexMode;
            if(quality.ForceXeSS!=(superResolution==1)||quality.FsrUpscaling!=(superResolution==2)){
                quality.ForceXeSS=superResolution==1;
                quality.FsrUpscaling=superResolution==2;
                fg?.RetryXe();
                dlss?.RequestHistoryReset("super resolution switch");
            }
        }
        applyNrDlss=false;
        quality.Enabled=WantsDlss;
        quality.Save();
        if(dlss?.HooksOk==true) dlss.OnSettingsChanged(rebuild);
        qualityInfo="已保存";
    }

    private static void Choice(string name,ReadOnlySpan<string> items,ref int index)
    {
        Row(name);
        ImGui.SetNextItemWidth(-1);
        if(!ImGui.BeginCombo("##"+name,items[index]))return;
        try{for(var i=0;i<items.Length;i++)if(ImGui.Selectable(items[i],index==i))index=i;}
        finally{ImGui.EndCombo();}
    }

    // XeSS and FSR replace DLSS on the same game settings.
    internal static string FullScaleName(int engine)=>engine switch{1=>"XeSS AA",2=>"FSR AA",_=>"DLAA"};
    private void DrawDlssOptions(FrameGeneration gen,bool nrPage)
    {
        if(gen.AdapterReady&&gen.Rtx&&dlss?.HooksOk==true)
        {
            Choice("渲染模式",["跟随游戏",FullScaleName(nrPage||nrRouted?0:superResolution)+"  ·  100%","质量  ·  67%","平衡  ·  58%","性能  ·  50%","超级性能  ·  33%","自定义"],ref mode);
            Row("渲染比例");
            float percent=mode switch{1=>100f,2=>66.7f,3=>58f,4=>50f,5=>33.3f,_=>scale};
            ImGui.SetNextItemWidth(-1);
            if(ValueSlider("##scale",ref percent,33,100,mode==0?"跟随游戏":$"{percent:F1}%")){
                scale=Math.Clamp(percent,33,100);
                if(mode!=6)fixedScale=true;
                mode=6;
            }
            if(mode!=0){
                if(dlss.ScaleForced&&!QualityEdited)ImGui.TextColored(Warn,"当前档位未缩放，可手动调整比例");
                Row("动态分辨率");
                Switch("锁定比例",ref fixedScale);
            }
            if(superResolution==0||nrRouted)Choice("DLSS 预设",["跟随游戏","NVIDIA 推荐","F","J","K","L","M"],ref preset);
            if(nrPage || (superResolution==0&&ImGui.TreeNode("DLSS 高级诊断"))){
                Choice("运动矢量尺度",["游戏默认（推荐）","渲染尺寸"],ref mvScale);
                if(ImGui.IsItemHovered())ImGui.SetTooltip("仅排查拖影用");
                if(!nrPage)ImGui.TreePop();
            }
            if(nrPage)return;
            Row("CAS 锐化");
            ImGui.SetNextItemWidth(-1);
            ValueSlider("##cas",ref sharp,0,100,$"{sharp:F0}%");
        }
        else if(gen.AdapterReady&&!gen.Rtx&&!nrPage)DrawSpatialOptions(gen);
        else if(gen.AdapterReady)ImGui.TextWrapped("此客户端无法调整 DLSS 参数。");
    }

    private void DrawSpatialOptions(FrameGeneration gen){
        int selected=xeDraft.Mode;
        if(superResolution==2)Choice("质量模式",["跟随游戏","FSR AA · 100%","超高质量 · 76.9%","质量 · 66.7%",
            "平衡 · 58.8%","性能 · 50%","高性能 · 43.5%","超级性能 · 33.3%","自定义"],ref selected);
        else Choice("质量模式",["跟随游戏","XeSS AA · 100%","超高质量+ · 76.9%","超高质量 · 66.7%",
            "质量 · 58.8%","平衡 · 50%","性能 · 43.5%","超级性能 · 33.3%","自定义"],ref selected);
        xeDraft=xeDraft with{Mode=selected};
        float percent=selected is 0 or XeScale.Custom?xeDraft.Percent:xeDraft.Ratio*100;
        Row("渲染比例");
        ImGui.SetNextItemWidth(-1);
        if(ValueSlider("##xeScale",ref percent,100f/3,100,selected==0?"跟随游戏":$"{percent:F1}%"))
            xeDraft=xeDraft with{Mode=XeScale.Custom,Percent=percent};
        if(xeDraft.Mode!=0){
            bool locked=xeDraft.Locked;
            Row("动态分辨率");
            if(Switch("锁定比例",ref locked))xeDraft=xeDraft with{Locked=locked};
        }
        Row("CAS 锐化");
        float amount=xeDraft.Sharpness*100;
        ImGui.SetNextItemWidth(-1);
        if(ValueSlider("##xeCas",ref amount,0,100,$"{amount:F0}%"))xeDraft=xeDraft with{Sharpness=amount/100};
        if(gen.XeActive){Row("实际尺寸");ImGui.TextUnformatted(gen.XeDimensions);}
    }

    private const string FsrHint="RX 6000 及以上为 FSR 4.1，其余 3.1";
    private void DrawQuality()
    {
        var gen=fg!;
        Section("超分辨率");
        Row("引擎");
        if(!gen.AdapterReady)ImGui.TextUnformatted("正在识别显卡…");
        else if(gen.Rtx&&nrRouted)ImGui.TextUnformatted("DLSS · NR 接管");
        else if(gen.Rtx)Segments("sr",["DLSS","XeSS","FSR"],ref superResolution,hints:["","",FsrHint]);
        else{
            int pick=superResolution==2?1:0;
            if(Segments("sr",["XeSS","FSR"],ref pick,hints:["",FsrHint]))superResolution=pick*2;
        }
        DrawDlssOptions(gen,false);
        if(!nrRouted&&gen.AdapterReady&&FrameGeneration.ChooseXe(superResolution!=0,gen.Rtx)&&!gen.Runtimes.Upscaler(superResolution==2).Installed){
            if(ImGui.Button($"前往安装 {(superResolution==2?"FSR":"XeSS")} 超分")){page=2;Refresh();}
        }
        if(gen.NeedsXeAttention||((nrRouted||!quality.SkipsDlss)&&gen.DlssPending)){
            ImGui.TextWrapped(gen.XeStatus);
            if(ImGui.SmallButton("重新检测输入"))gen.RetryXe();
        }

        if(pacing!=null){
            Section("低延迟");
            Switch("输入前等待",ref earlyWait);
            if(gen.WantsXeLL||gen.WantsStreamline){
                ImGui.TextUnformatted(gen.LatencyLabel);
            }
            else if(gen.Radeon){
                Switch("Anti-Lag 2（实验）",ref antiLag2);
                ImGui.TextWrapped("勿与驱动 Anti-Lag 同时开启");
            }else if(gen.Rtx){
                Row("NVIDIA Reflex");
                Segments("latency",["关闭","开启","Boost"],ref reflexMode);
            }
        }
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        if(Primary("应用设置"))applyQuality=true;
        ImGui.SameLine();
        if(ImGui.Button("恢复默认",new System.Numerics.Vector2(Em*7,Em*1.95f))){
            if(!gen.Rtx)xeDraft=XeScale.Default;
            earlyWait=antiLag2=true;reflexMode=(int)ReflexMode.On;superResolution=mvScale=mode=preset=0;fixedScale=true;sharp=0;scale=66.7f;applyQuality=true;
        }
        bool dirty=QualityEdited;
        if(dirty&&!applyQuality){
            ImGui.SameLine();
            if(ImGui.SmallButton("撤销编辑"))LoadQualityDraft(CurrentPreset(gen));
        }else if(dirty||qualityInfo=="已保存"){
            ImGui.SameLine();
            ImGui.TextColored(dirty?Warn:Mint,dirty?"待应用":"已保存");
        }
        if(qualityInfo.Length>0&&qualityInfo!="已保存")ImGui.TextWrapped(qualityInfo);
        ImGui.Spacing();
        UpdateScaleAndLatency();
        ImGui.TextColored(Subtle,"当前    "+hudScale+"    ·    "+hudReflex);
        if(gen.Rtx){
            Section("神经渲染");
            if(standalone!=null)DrawStandaloneSwitch();
            else if(nrProvider!=0)DrawNrMaster();
            else {
                bool unavailable=false;
                ImGui.BeginDisabled();
                Switch("DLSS NR",ref unavailable);
                ImGui.EndDisabled();
                DrawNrDownload(gen);
            }
        }
    }
    private void DrawRenderDetails()
    {
        ImGui.TextWrapped(inputInfo);
        if(fg is {UseXe:true} or {NeedsXeAttention:true})ImGui.TextWrapped($"{fg.XeStatus} · 已接管 {fg.XeFrames} 帧");
        else if(fg is {DlssPending:true})ImGui.TextWrapped(fg.RouteReason);
        else if(dlss!=null){
            var s=dlss.Status;
            ImGui.TextWrapped(s.EvalsPerSecond>0?$"DLSS   {s.RenderW} × {s.RenderH} → {s.OutputW} × {s.OutputH}    {s.NgxMode}    {s.EvalsPerSecond:F1} 帧/秒":"未检测到近期 DLSS 帧，请检查游戏图形设置。");
            ImGui.TextWrapped("CAS  "+dlss.SharpenState);
        }
        if(pacing!=null)ImGui.TextWrapped(pacing.WaitStatus);
        if(fg is {} output&&(output.WantsXeLL||output.WantsStreamline||output.Radeon&&quality.AntiLag2))
            ImGui.TextWrapped(output.LatencyStats.Length>0?output.LatencyStats:output.LatencyLabel);
        else if(pacing!=null&&fg?.Rtx==true)ImGui.TextWrapped($"Reflex  {pacing.ReflexState}  {pacing.ReflexLatency}");
    }
    private void DisposeQuality()
    {
        pendingPreset=null;
        var cleanup=new Teardown(log.Warn);
        cleanup.Release(acrylicNameplates);acrylicNameplates=null;
        if(fg!=null)fg.NrPresent=null;
        cleanup.Release(standalone);
        standalone=null;
        nrRouted=false;
        nrProvider=0;
        nrCheck=0;
        cleanup.Release(dlss);dlss=null;
        cleanup.Release(pacing);pacing=null;
        cleanup.Release(fg);fg=null;
    }
}
