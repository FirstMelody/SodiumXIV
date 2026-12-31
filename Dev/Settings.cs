using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace FramePerfect;

public sealed partial class Plugin
{
    private const int PresetPage=4;
    private int page=PresetPage;
    private static readonly string[] Pages=["预设","超分","补帧","运行库"];
    private static readonly string[] NrPages=[Pages[0],"DLSS NR",Pages[2],Pages[3]];
    private static readonly string[] LightPages=[..Pages,"Lightwarden"];
    private static readonly string[] NrLightPages=[..NrPages,"Lightwarden"];
    private static readonly Vector4 Panel=new(.125f,.165f,.215f,1);
    private static readonly Vector4 Selected=new(.095f,.275f,.26f,1);
    private static readonly Vector4 Warn=new(1,.77f,.46f,1);
    private static float Em=>ImGui.GetTextLineHeight();
    private static float Space=>ImGui.GetContentRegionAvail().X;

    private OutputSettings? outputDraft;
    private void HandleCommand(string command,string args)
    {
        string action=args.Trim().ToLowerInvariant();
        if(action is "lw" or "lightwarden"){OpenLighting();return;}
        if(action=="report"){visible=true;page=2;StartReport();return;}
        if(action=="hud"){SetHud(!quality.ShowPerformance);return;}
        if(action=="dtr"){SetDtr(!quality.ShowDtr);return;}
        if(action=="preset"||action.StartsWith("preset ")){PresetCommand(args.Trim()[6..].Trim());return;}
        if(fg==null){Toggle();return;}
        if(action=="traceframes"){fg.ToggleFrameTrace();return;}
        bool restoreFlip=action is "compat off" or "filters off";
        if(restoreFlip&&quality.PreferFlip&&fg.PendingSettings==null)return;
        var current=fg.SettingsMode(quality);
        var mode=OutputSettings.Command(action,quality,current);
        if(mode==null){Toggle();return;}
        mode=fg.RouteEngine(mode.Value);
        if(!quality.PreferFlip && !restoreFlip && mode is not (OutputMode.Native or OutputMode.Fsr)){
            visible=true;page=2;openDiagnostics=true;return;
        }
        if(trial.Owned && mode is OutputMode.Flip or OutputMode.FsrFlip or OutputMode.IntelFlip or OutputMode.DlssFlip or OutputMode.CudaFlip){
            visible=true;page=1;return;
        }
        outputDraft=null;
        if(!fg.KeepsFlip(mode.Value)&&fg.Runtimes.Missing(mode.Value)!=null){
            visible=true;page=2;Refresh();return;
        }
        RequestOutput(fg,OutputSettings.Read(quality,mode.Value));
    }
    private void DrawWindow()
    {
        // A command asked for another page while the window was still collapsed.
        if(poseCollapsed&&page!=PresetPage){poseCollapsed=false;collapseWindow=false;}
        if(collapseWindow is {} collapse){
            ImGui.SetNextWindowCollapsed(collapse);
            collapseWindow=null;
        }
        float unit=Em;
        ImGui.SetNextWindowSize(new Vector2(36,30)*unit,ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(31,21)*unit,new Vector2(float.MaxValue));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,new Vector2(1.1f,.85f)*unit);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding,new Vector2(.65f,.35f)*unit);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing,new Vector2(.55f,.43f)*unit);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding,.34f*unit);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding,.6f*unit);
        ImGui.PushStyleColor(ImGuiCol.WindowBg,new Vector4(.055f,.075f,.105f,.99f));
        ImGui.PushStyleColor(ImGuiCol.TitleBgActive,new Vector4(.08f,.115f,.155f,1));
        ImGui.PushStyleColor(ImGuiCol.Text,new Vector4(.92f,.95f,.99f,1));
        ImGui.PushStyleColor(ImGuiCol.Button,Panel);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered,new Vector4(.19f,.31f,.36f,1));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive,Selected);
        ImGui.PushStyleColor(ImGuiCol.FrameBg,Panel);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered,new Vector4(.17f,.25f,.32f,1));
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive,Selected);
        ImGui.PushStyleColor(ImGuiCol.SliderGrab,Mint);
        ImGui.PushStyleColor(ImGuiCol.SliderGrabActive,new Vector4(.78f,1,.91f,1));
        ImGui.PushStyleColor(ImGuiCol.Header,Panel);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered,new Vector4(.16f,.26f,.3f,1));
        try
        {
            var open=ImGui.Begin("SodiumXIV###SodiumXIV.Settings",ref visible,ImGuiWindowFlags.NoScrollbar);
            if(!ImGui.IsWindowCollapsed())poseCollapsed=false;
            try { if(open)DrawSettings(); }
            finally { ImGui.End(); }
        }
        finally { ImGui.PopStyleColor(13);ImGui.PopStyleVar(5); }
    }

    private static bool Segments(string id,ReadOnlySpan<string> options,ref int index,bool navigation=false,ReadOnlySpan<string> hints=default)
    {
        float gap=Em*.24f;
        float width=(Space-gap*(options.Length-1))/options.Length;
        bool changed=false;
        ImGui.PushID(id);
        try
        {
            for(int i=0;i<options.Length;i++)
            {
                if(i!=0)ImGui.SameLine(0,gap);
                bool selected=index==i;
                if(selected){
                    ImGui.PushStyleColor(ImGuiCol.Button,Selected);
                    ImGui.PushStyleColor(ImGuiCol.Text,Mint);
                }
                bool pressed=ImGui.Button(options[i],new Vector2(width,Em*(navigation?2.15f:1.8f)));
                if(selected)ImGui.PopStyleColor(2);
                if(i<hints.Length&&hints[i].Length>0&&ImGui.IsItemHovered())ImGui.SetTooltip(hints[i]);
                if(!selected&&pressed){index=i;changed=true;}
            }
        }
        finally { ImGui.PopID(); }
        return changed;
    }

    private static void Section(string label)
    {
        ImGui.Spacing();
        ImGui.TextColored(Mint,label);
        ImGui.SameLine();
        var start=ImGui.GetCursorScreenPos()+new Vector2(0,Em*.52f);
        ImGui.GetWindowDrawList().AddLine(start,start+new Vector2(Space,0),ImGui.GetColorU32(Panel));
        ImGui.NewLine();
    }

    private static bool Switch(string label,ref bool value,string? id=null)
    {
        float em=Em;
        var p=ImGui.GetCursorScreenPos();
        var size=new Vector2(em*2.7f+ImGui.CalcTextSize(label).X,em*1.5f);
        bool pressed=ImGui.InvisibleButton(id??label,size,ImGuiButtonFlags.None);
        if(pressed)value=!value;
        var dl=ImGui.GetWindowDrawList();
        var a=p+new Vector2(0,.18f*em);
        var b=p+new Vector2(2.12f*em,1.32f*em);
        var bg=value?Mint:ImGui.IsItemHovered()?new Vector4(.32f,.43f,.51f,1):new Vector4(.23f,.3f,.37f,1);
        dl.AddRectFilled(a,b,ImGui.GetColorU32(bg),.57f*em);
        dl.AddCircleFilled(p+new Vector2(value?1.55f:.57f,.75f)*em,.42f*em,ImGui.GetColorU32(value?Selected:Subtle));
        dl.AddText(p+new Vector2(2.65f,.25f)*em,ImGui.GetColorU32(ImGuiCol.Text),label);
        return pressed;
    }

    private static void Row(string name)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Subtle,name);
        ImGui.SameLine(Em*9.65f);
    }

    private static bool Primary(string label,float width=8)
    {
        ImGui.PushStyleColor(ImGuiCol.Button,Mint);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered,new Vector4(.58f,.99f,.84f,1));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive,new Vector4(.31f,.78f,.67f,1));
        ImGui.PushStyleColor(ImGuiCol.Text,new Vector4(.025f,.115f,.12f,1));
        try { return ImGui.Button(label,new Vector2(Em*width,Em*1.95f)); }
        finally { ImGui.PopStyleColor(4); }
    }

    private void DrawSettings()
    {
        bool nr=nrRouted&&fg is {Rtx:true};
        var tabs=(LightInstalled||lwStatus?.NeedsHost==true||LightBlocked!="")?(nr?NrLightPages:LightPages):(nr?NrPages:Pages);
        // Keep the existing page IDs used by commands, NR and Lightwarden.
        if(page==3&&tabs.Length<5)page=2;
        int selected=page==PresetPage?0:page+1;
        if(Segments("tabs",tabs,ref selected,true)){
            page=selected==0?PresetPage:selected-1;
            if(page is 2 or 3)Refresh();
        }
        if(DrawOffer())selected=page+1;
        bool nrPage=page==0&&nr;
        var size=nrPage?new Vector2(0,-Em*4.6f):page==1&&fg!=null?new Vector2(0,-Em*3.05f):Vector2.Zero;
        // Borderless children otherwise discard horizontal window padding.
        float inset=.85f*Em;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,new Vector2(inset,.48f*Em));
        bool open;
        try{open=ImGui.BeginChild(tabs[selected],size,false,ImGuiWindowFlags.AlwaysUseWindowPadding);}
        finally{ImGui.PopStyleVar();}
        try
        {
            if(!open)return;
            if(page==3&&pendingPreset?.Desired.Light!=null)ImGui.TextWrapped("正在切换光照预设，可在预设页取消。");
            else if(page==3)DrawLightingTab();
            else if(page==2)DrawLibrary();
            else if(fg==null)ImGui.TextWrapped("画面模块不可用  "+qualityInfo);
            else if(page==PresetPage)DrawPresets(fg);
            else if(pendingPreset!=null&&page==0)ImGui.TextWrapped("正在切换预设，可在预设页取消。");
            else if(nrPage)DrawNrPage(fg);
            else if(page==0)DrawQuality();
            else DrawOutput(fg);
        }
        finally{ImGui.EndChild();}
        if(nrPage&&pendingPreset==null)DrawNrFooter();
        if(page==1&&fg!=null){
            ImGui.Indent(inset);
            try{DrawOutputFooter(fg);}
            finally{ImGui.Unindent(inset);}
        }
    }

    private static void FpsSlider(string label,ref int value,int min,int max)
    {
        Row(label);
        ImGui.SetNextItemWidth(Math.Max(Em*2,Space-Em*5.35f));
        ImGui.SliderInt("##"+label,ref value,min,max,"",ImGuiSliderFlags.AlwaysClamp);
        if(ImGui.IsItemHovered())ImGui.SetTooltip("Ctrl + 点击可手动输入");
        ImGui.SameLine(0,Em*.5f);
        ImGui.TextUnformatted($"{value} FPS");
        value=Math.Clamp(value,min,max);
    }

    private OutputSettings CurrentOutput(FrameGeneration gen)
    {
        var current=gen.PendingSettings??OutputSettings.Panel(quality,gen.SettingsMode(quality));
        if(gen.AdapterReady&&current.Flip&&current.Generation)
            current.SelectEngine(current.EngineIndex,gen.Rtx);
        return current;
    }

    // XeFG and DLSSG present through their own window, which exclusive fullscreen hides.
    internal static string ExclusiveNote(OutputMode mode,bool fsrInstalled)=>mode switch{
        OutputMode.Native=>"",
        OutputMode.Flip=>"独占全屏已暂停 Flip",
        _ when !fsrInstalled=>"独占全屏补帧需安装 FSR FG",
        OutputMode.Fsr or OutputMode.FsrFlip=>"",
        _=>"独占全屏暂用 FSR FG ×2",
    };
    private void DrawOutput(FrameGeneration gen)
    {
        var current=CurrentOutput(gen);
        var draft=outputDraft??current;
        Section("输出方式");
        if(gen.WideColor){
            ImGui.TextWrapped($"画面格式 · {gen.ColorLabel}");
            if(ImGui.IsItemHovered())ImGui.SetTooltip(gen.ColorReport);
            if(gen.ScRgb&&gen.ActiveMode==OutputMode.FsrFlip&&
               gen.LastRequest is OutputMode.IntelFlip or OutputMode.CudaFlip or OutputMode.DlssFlip)
                ImGui.TextWrapped("当前引擎不支持 scRGB，已回退 FSR FG（改用 HDR10 可恢复）");
        }
        if(gen.SawRgb10||draft.Rgb10!=0){
            Row("10 位输入");
            Segments("rgb10",["自动","SDR","HDR10"],ref draft.Rgb10);
        }
        if(cleanWindow.NeedsUpdate)ImGui.TextColored(Warn,CleanWindowCompat.Warning);
        bool compatibility=!draft.Flip;
        if(Switch("FSR FG 兼容模式",ref compatibility))
            draft=draft.WithFsrCompatibility(compatibility);
        if(ImGui.IsItemHovered())ImGui.SetTooltip("在游戏原窗口补帧，适合滤镜或录屏");
        Switch("补帧",ref draft.Generation);
        if(gen.WaitingForVram)ImGui.TextColored(Warn,"显存不足 · 正在重试释放 Streamline");
        else if(gen.BudgetBlocked)ImGui.TextColored(Warn,"显存保护中 · 暂停补帧");
        else if(gen.ExclusiveOutput&&ExclusiveNote(draft.Mode,gen.Runtimes.Fsr.Installed) is {Length:>0} exclusive)
            ImGui.TextColored(Warn,exclusive);
        if(quality.TryFgOnRestart is {} retry){
            ImGui.TextWrapped($"下次启动先试 {(retry==DlssFgEngine.XeSS?"XeFG":"DLSSG")}，成功后保存");
            if(ImGui.SmallButton("取消下次尝试")){quality.TryFgOnRestart=null;quality.Save();}
        }else if(!gen.Changing&&gen.AdapterReady&&gen.Rtx&&
                 (gen.ExternalNrConflict&&gen.DlssError.Length!=0||
                  OutputSettings.IsStreamline(draft.Mode)&&(gen.ExternalNrConflict||gen.ExternalNrWarning))){
            bool cuda=OutputSettings.IsStreamline(draft.Mode)?draft.Cuda:gen.CheckedCuda;
            if(ImGui.Button($"下次启动先试 {(cuda?"XeFG":"DLSSG")}")){
                FrameGeneration.QueueRestart(quality,cuda);
                quality.Save();
            }
        }
        if(draft.Generation)
        {
            Row("补帧引擎");
            if(draft.Flip){
                if(!gen.AdapterReady)ImGui.TextUnformatted("正在识别显卡…");
                else{
                    int selected=draft.EngineIndex;
                    if(!gen.Rtx&&selected==2)selected=0;
                    Segments("engine",gen.Rtx?["FSR FG","XeFG","DLSSG"]:["FSR FG","XeFG"],ref selected);
                    draft.SelectEngine(selected,gen.Rtx);
                }
                if(draft.Intel&&gen.Radeon){
                    Row("补帧倍率");
                    int index=draft.XeMultiplier switch{2=>0,3=>1,4=>2,_=>3};
                    if(Segments("xeMult",["×2","×3","×4","自适应"],ref index))draft.XeMultiplier=index==3?0:index+2;
                    if(index>0){
                        ImGui.TextWrapped("实验性 XeMFG · 可能崩溃");
                        var model=gen.XeMfg;
                        if(!model.Installed&&!model.Busy&&ImGui.Button("下载多帧模型数据（5.1 MB）"))model.Install();
                        if(model.Status.Length!=0)ImGui.TextWrapped(model.Status);
                        if(gen.XeFallback.Length!=0)ImGui.TextWrapped(gen.XeFallback);
                    }
                }
                if(draft.Streamline){
                    if(gen.ExternalNrConflict){
                        if(gen.DlssError.Length==0)ImGui.TextColored(Warn,"外置 NR 已加载，补帧需重启游戏");
                    }else if(gen.ExternalNrWarning)ImGui.TextColored(Warn,"外置 NR 可能影响补帧启动");
                    if(gen.AdapterReady&&gen.Rtx){
                        var installer=gen.Installer(draft.Cuda);
                        if(draft.Cuda&&!FrameGeneration.ModernGpu(gen.AdapterName)&&!FrameGeneration.CompatibleGpu(gen.AdapterName))
                            ImGui.TextWrapped("当前设备不支持 CUDA XeFG。");
                        else if(!installer.Ready(draft.Cuda))DrawStreamline(installer,draft.Cuda);
                        if(gen.NeedsRuntimeRestart(draft.Mode))ImGui.TextColored(Warn,"切换补帧运行库需重启游戏");
                    }
                    if(draft.Cuda){
                        Row("光流精度");
                        Segments("cudaFlow",["粗","中","细","4K 降档"],ref draft.Flow);
                        if(ImGui.IsItemHovered())ImGui.SetTooltip("4K 起使用粗精度，其余使用中精度。");
                    }
                    Row("补帧倍率");
                    int index=draft.Multiplier switch{2=>0,3=>1,4=>2,_=>3};
                    if(Segments("fgmult",["×2","×3","×4","自适应"],ref index))draft.Multiplier=index==3?0:index+2;
                    if(gen.FrameProfile?.Warning(draft.Multiplier) is string warning)ImGui.TextWrapped(warning);
                }
            }
            else ImGui.TextUnformatted("FSR FG ×2");
            Section("补帧参数");
            Row("帧调度");
            int cadence=(int)draft.Cadence;
            if(Segments("cadence",["低延迟","均衡","流畅优先"],ref cadence,hints:["","","输入延迟略高"]))
                draft.Cadence=(FrameCadence)cadence;
            Row("帧率策略");
            int strategy=draft.Adaptive?1:draft.FollowRefresh?2:0;
            if(Segments("strategy",["原始帧优先","自适应目标","跟随刷新率"],ref strategy)){
                draft.FollowRefresh=strategy==2;
                if(strategy==1){
                    draft.Adaptive=true;
                    draft.Target=Math.Clamp(quality.OutputTarget,60,480);
                }else{
                    draft.Adaptive=false;
                    draft.Target=OutputSettings.RefreshTarget();
                }
            }
            if(draft.Adaptive){
                FpsSlider("目标提交帧率",ref draft.Target,60,480);
            }else if(draft.FollowRefresh){
                Row("目标刷新率");
                ImGui.TextColored(Subtle,$"{draft.Target} Hz");
            }
            bool fsrFlip=draft.Flip&&!draft.Streamline&&!draft.Intel;
            if(draft.Flip){
                Switch("GPU 过载保护",ref draft.BalanceQueue);
                if(ImGui.IsItemHovered())ImGui.SetTooltip("满载时自动限速或暂停补帧");
                if(draft.BalanceQueue&&gen.Rtx)Switch("允许降低 NR 推理分辨率",ref draft.AllowNrRelief);
                if(draft.BalanceQueue&&gen.Rtx&&!quality.LockResolution)
                    Switch("允许降低 DLSS 动态分辨率",ref draft.AllowDynamicRelief);
            }
            if(fsrFlip){
                Row("UI 处理");
                int method=draft.FsrUi;
                if(Segments("fsrui",["自动","AMD 双输入","独立合成","完整插值"],ref method,hints:[
                    "",
                    "由 AMD 识别界面",
                    "仅插值场景，再叠加 UI",
                    "直接插值整帧（UI 可能扭曲）"])){
                    draft.FsrUi=method;
                }
            }else if(!draft.Flip||!draft.Streamline)Switch("分离游戏 UI",ref draft.Protect);
            if(fsrFlip?draft.FsrUi is 0 or 2:draft.Protect||(draft.Flip&&draft.Streamline)){
                Row("UI 识别");
                int detect=draft.UiDetect;
                if(Segments("uidetect",["自动","兼容模式","原方式"],ref detect,hints:[
                    "",
                    "使用 ReShade 事件",
                    "仅对比画面差异"]))
                    draft.UiDetect=detect;
            }
            if(draft.Flip&&draft.Streamline&&draft.Cuda){
                bool smooth=draft.SmoothNameplates!=false;
                if(Switch("铭牌平滑",ref smooth))draft.SmoothNameplates=smooth;
            }
            if(draft.Flip)Switch("补帧降速时停用",ref draft.StopSlow);
        }
        Section("帧率限制");
        Switch("限制前台原始帧率",ref draft.Limit);
        float cap=gen.Limiter.Background?0:gen.Limiter.Current;
        var hint=cap>0?$"当前上限 {cap:0.#} FPS":null;
        int multiplier=draft.Flip&&draft.Streamline?(draft.Multiplier==0?4:draft.Multiplier):
            draft.Flip&&draft.Intel&&gen.Radeon&&gen.XeMfg.Installed?(draft.XeMultiplier==0?4:draft.XeMultiplier):2;
        if((draft.Adaptive||draft.FollowRefresh)&&draft.Limit&&draft.Generation&&multiplier*draft.Original<draft.Target)
            hint=$"手动限制后最高 {multiplier*draft.Original} FPS";
        if(hint!=null){
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Subtle,hint);
        }
        if(draft.Limit){
            FpsSlider("手动上限",ref draft.Original,30,360);
        }
        Switch("限制后台原始帧率",ref draft.LimitBackground);
        if(draft.LimitBackground)FpsSlider("后台上限",ref draft.BackgroundLimit,
            OriginalFrameLimiter.MinBackground,OriginalFrameLimiter.MaxBackground);
        outputDraft=draft==current?null:draft;
        if(!gen.Changing&&gen.DlssError.Length!=0){
            if(!ShowOutputError(gen)||ImGui.CalcTextSize(gen.DlssError).X>Space-Em*9)
                ImGui.TextWrapped(gen.DlssError);
        }
        else if(!gen.Changing&&(gen.SelectedMode==OutputMode.Native||gen.Rebuild is { Late:true })){
            var note=gen.LastRequest switch{
                OutputMode.Flip=>gen.FlipStatus,
                OutputMode.Fsr=>gen.Status,
                _=>gen.ComboStatus
            };
            if(!string.IsNullOrEmpty(note)&&note is not ("已关闭" or "关闭" or "跟随游戏原生输出"))
                ImGui.TextWrapped(note);
        }
        else if(!gen.Changing&&gen.FallbackNote.Length!=0)ImGui.TextWrapped(gen.FallbackNote);
    }

    private bool ShowOutputError(FrameGeneration gen)=>!outputDraft.HasValue&&!gen.Changing&&
        gen.SelectedMode==OutputMode.Native&&gen.DlssError.Length!=0;

    private static void DrawOutputError(string error){
        if(ImGui.CalcTextSize(error).X<=Space){ImGui.TextColored(Warn,error);return;}
        ImGui.TextColored(Warn,"补帧启动失败，悬停查看详情");
        if(ImGui.IsItemHovered())ImGui.SetTooltip(error);
    }

    private void DrawOutputFooter(FrameGeneration gen)
    {
        var current=CurrentOutput(gen);
        var draft=outputDraft??current;
        ImGui.Separator();
        if(gen.PendingSettings!=null&&outputDraft==null){
            if(ImGui.Button("取消应用")){
                gen.CancelSettings(quality);
                pendingPreset=null;
                return;
            }
            ImGui.SameLine();
            ImGui.TextColored(Subtle,gen.ExclusiveOutput?"等待退出独占全屏":gen.WaitingForWorld?"等待进入游戏":
                gen.Paused?"等待切回游戏":gen.Changing?"正在切换":
                draft.Generation&&gen.WaitingForXeScene?FrameGeneration.XeSceneWaitLabel:
                draft.Generation?"等待首个补帧":"等待输出确认");
            return;
        }
        if(outputDraft.HasValue){
            if(ImGui.Button("撤销编辑")){outputDraft=null;return;}
            ImGui.SameLine();
            // A background-only edit needs no engine, swap chain or runtime.
            if(gen.PendingSettings==null&&draft.OnlyBackgroundChanged(current)){
                if(Primary("应用",5)){
                    draft.WriteBackground(quality);
                    quality.Save();
                    outputDraft=null;
                }
                return;
            }
        }
        if(gen.LightFrames&&draft.Generation){
            ImGui.TextColored(Warn,FrameGeneration.LightFrameMessage);
            return;
        }
        if(draft.Flip&&trial.Owned){
            if(ImGui.Button("恢复无边框"))trial.Request();
            ImGui.SameLine();
            ImGui.TextColored(Warn,"请先退出独占全屏");
            return;
        }
        if(!gen.KeepsFlip(draft.Mode)&&gen.Runtimes.Missing(gen.RouteEngine(draft.Mode)) is {} missing){
            if(Primary("安装运行库",7)){page=2;Refresh();}
            ImGui.SameLine();
            // A failed Streamline session can fall back to Flip with no FSR runtime.
            // Installing that runtime won't resolve the original support error.
            if(ShowOutputError(gen))DrawOutputError(gen.DlssError);
            else ImGui.TextColored(Warn,missing.Description);
            return;
        }
        if(Primary("应用",5)){
            RequestOutput(gen,draft);
        }
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        if(ShowOutputError(gen)){
            DrawOutputError(gen.DlssError);
            return;
        }
        var status=outputDraft.HasValue?"待应用":gen.Changing?"正在应用":gen.LightFrames?"Lightwarden 补帧已开启":gen.ExclusiveOutput?(gen.Enabled?"独占全屏 · FSR FG":"独占全屏 · 原生输出"):gen.Paused?"后台暂停，切回自动恢复":
            gen.Rebuild is { Late:true, Deferred:not null }?"等待画面稳定后恢复":
            gen.WaitingForMemory?"显存充足后重试补帧":
            gen.SettingsMode(quality)!=gen.SelectedMode?"等待前台窗口":gen.WaitingForWorld?"进入游戏后补帧":
            gen.WaitingForXeScene?FrameGeneration.XeSceneWaitLabel:gen.Preparing?"正在准备":gen.RemainingSeconds>0?$"试用剩余 {gen.RemainingSeconds} 秒":
            gen.Combined?gen.ComboHud.Length>0?gen.ComboHud:"输出采样中":
            gen.Enabled?gen.Rate.Length>0?gen.Rate:"等待补帧输入":
            gen.Flip?"仅输出原始帧":"游戏原生输出";
        ImGui.TextColored(outputDraft.HasValue?Warn:Mint,status);
    }
}
