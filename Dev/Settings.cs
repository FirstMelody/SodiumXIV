using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace FramePerfect;

public sealed partial class Plugin
{
    private int page;
    private static readonly string[] Pages=["超分","补帧与 Flip","运行库与状态"];
    private static readonly string[] NrPages=["DLSS NR",Pages[1],Pages[2]];
    private static readonly Vector4 Panel=new(.125f,.165f,.215f,1);
    private static readonly Vector4 Selected=new(.095f,.275f,.26f,1);
    private static readonly Vector4 Warn=new(1,.77f,.46f,1);
    private static float Em=>ImGui.GetTextLineHeight();
    private static float Space=>ImGui.GetContentRegionAvail().X;

    private OutputSettings? outputDraft;
    private void HandleCommand(string command,string args)
    {
        string action=args.Trim().ToLowerInvariant();
        if(action=="hud"){SetHud(!quality.ShowPerformance);return;}
        if(fg==null){Toggle();return;}
        if(action=="traceframes"){fg.ToggleFrameTrace();return;}
        var current=fg.SettingsMode(quality);
        OutputMode? mode=action switch{
            "dlssg"=>OutputMode.DlssFlip,
            "dlssgxefg"=>OutputMode.CudaFlip,
            "off"=>OutputMode.Native,
            "fg"=>current==OutputMode.Fsr?OutputMode.Native:OutputMode.Fsr,
            "flip"=>current==OutputMode.Flip?OutputMode.Native:OutputMode.Flip,
            "xefg" when current is OutputMode.IntelFlip or OutputMode.CudaFlip=>OutputMode.Native,
            "xefg" or "xefg on"=>OutputMode.IntelFlip,
            "combo" when current is OutputMode.FsrFlip or OutputMode.IntelFlip or OutputMode.DlssFlip or OutputMode.CudaFlip=>OutputMode.Native,
            "on" or "combo"=>quality.PreferStreamline?(quality.DlssEngine==DlssFgEngine.XeSS?OutputMode.CudaFlip:OutputMode.DlssFlip):quality.PreferIntel?OutputMode.IntelFlip:OutputMode.FsrFlip,
            _=>null
        };
        if(mode==null){Toggle();return;}
        mode=fg.RouteEngine(mode.Value);
        if(trial.Owned && mode is OutputMode.Flip or OutputMode.FsrFlip or OutputMode.IntelFlip or OutputMode.DlssFlip or OutputMode.CudaFlip){
            visible=true;page=1;return;
        }
        outputDraft=null;
        if(!fg.KeepsFlip(mode.Value)&&fg.Runtimes.Missing(mode.Value)!=null){
            visible=true;page=2;Refresh();return;
        }
        fg.RequestMode(mode.Value);
        if(fg.SettingsMode(quality)==mode.Value){
            OutputSettings.Read(quality,mode.Value).Write(quality);
            quality.Save();
        }
    }
    private void DrawWindow()
    {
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
                if(i<hints.Length&&ImGui.IsItemHovered())ImGui.SetTooltip(hints[i]);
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
        var tabs=nrRouted&&fg is {Rtx:true}?NrPages:Pages;
        if(Segments("tabs",tabs,ref page,true)&&page==2)Refresh();
        bool nrPage=page==0&&tabs==NrPages;
        var size=nrPage?new Vector2(0,-Em*4.6f):page==1&&fg!=null?new Vector2(0,-Em*3.05f):Vector2.Zero;
        // Borderless children otherwise discard horizontal window padding.
        float inset=.85f*Em;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,new Vector2(inset,.48f*Em));
        bool open;
        try{open=ImGui.BeginChild(tabs[page],size,false,ImGuiWindowFlags.AlwaysUseWindowPadding);}
        finally{ImGui.PopStyleVar();}
        try
        {
            if(!open)return;
            if(page==2)DrawLibrary();
            else if(fg==null)ImGui.TextWrapped("画面模块不可用  "+qualityInfo);
            else if(nrPage)DrawNrPage(fg);
            else if(page==0)DrawQuality();
            else DrawOutput(fg);
        }
        finally{ImGui.EndChild();}
        if(nrPage)DrawNrFooter();
        if(page==1&&fg!=null){
            ImGui.Indent(inset);
            try{DrawOutputFooter(fg);}
            finally{ImGui.Unindent(inset);}
        }
    }

    private static void FpsSlider(string label,ref int value,int min,int max)
    {
        Row(label);
        ImGui.SetNextItemWidth(-1);
        ImGui.SliderInt("##"+label,ref value,min,max,"%d FPS",ImGuiSliderFlags.AlwaysClamp);
        value=Math.Clamp(value,min,max);
    }

    private void DrawOutput(FrameGeneration gen)
    {
        var current=OutputSettings.Read(quality,gen.SettingsMode(quality));
        if(gen.AdapterReady&&current.Flip&&current.Generation)
            current.SelectEngine(current.EngineIndex,gen.Rtx);
        var draft=outputDraft??current;
        Section("输出方式");
        if(gen.ExclusiveOutput)ImGui.TextWrapped("独占全屏暂停 Flip 和依赖它的补帧引擎，返回窗口模式后恢复。");
        if(gen.CaptureConflict)ImGui.TextWrapped(FrameGeneration.CaptureWarning);
        Switch("Flip",ref draft.Flip);
        if(ImGui.IsItemHovered())ImGui.SetTooltip("支持普通窗口和无边框全屏。Windows 可用时使用 Independent Flip，否则使用合成 Flip。");
        ImGui.SameLine(Em*16);
        Switch("补帧",ref draft.Generation);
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
                        ImGui.TextWrapped("AMD XeMFG 实验版 · 使用第三方模型适配，可能引起游戏崩溃。自适应根据原帧率和队列拥堵在 ×2–×4 间自动调节倍率。");
                        var model=gen.XeMfg;
                        if(!model.Installed&&!model.Busy&&ImGui.Button("下载多帧模型数据（5.1 MB）"))model.Install();
                        if(model.Status.Length!=0)ImGui.TextWrapped(model.Status);
                        if(gen.XeFallback.Length!=0)ImGui.TextWrapped(gen.XeFallback);
                    }
                }
                if(draft.Streamline){
                    if(gen.AdapterReady&&gen.Rtx){
                        var installer=gen.Installer(draft.Cuda);
                        if(draft.Cuda&&!FrameGeneration.ModernGpu(gen.AdapterName)&&!FrameGeneration.CompatibleGpu(gen.AdapterName))
                            ImGui.TextWrapped("当前设备不支持 CUDA XeFG。");
                        else if(!installer.Ready(draft.Cuda))DrawStreamline(installer,draft.Cuda);
                        if(FrameGeneration.IsAdaGaming(gen.AdapterName)){
                            ImGui.TextWrapped("RTX 40 · 全倍率使用第三方后端，改倍率无需重启。");
                            if(installer.Ready(draft.Cuda))ImGui.TextWrapped(ThirdPartyWarning);
                        }else if(gen.HasOptionalFg&&draft.Cuda){
                            if(installer.Ready(draft.Cuda))ImGui.TextWrapped(ThirdPartyWarning);
                            ImGui.TextWrapped("与官方运行库隔离。切换运行库后需完全重启游戏。");
                        }
                    }
                    if(ImGui.SmallButton("运行库下载与安装说明")){
                        try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://github.com/FirstMelody/SodiumXIV/blob/main/Dev/DlssG/README.md"){UseShellExecute=true});}
                        catch(Exception ex){error="无法打开运行库说明 · "+ex.Message;}
                    }
                    if(draft.Cuda)ImGui.TextWrapped("XeFG 使用 CUDA 后端。");
                    if(draft.Cuda){
                        Row("光流精度");
                        Segments("cudaFlow",["粗","中","细","4K 降档"],ref draft.Flow);
                        if(ImGui.IsItemHovered())ImGui.SetTooltip("4K 降档在输出达到 829 万像素时使用粗精度，其他分辨率使用中精度。更改精度会重建输出。");
                    }
                    Row("补帧倍率");
                    int index=draft.Multiplier switch{2=>0,3=>1,4=>2,_=>3};
                    if(Segments("fgmult",["×2","×3","×4","自适应"],ref index))draft.Multiplier=index==3?0:index+2;
                    ImGui.TextWrapped("自适应根据原帧率和队列拥堵在 ×2–×4 间自动选择；×3/×4 受运行库报告的能力限制。");
                }
            }
            else ImGui.TextUnformatted("FSR FG · 其他引擎需开启 Flip");
            Section("补帧参数");
            Row("帧调度");
            int cadence=(int)draft.Cadence;
            if(Segments("cadence",["低延迟","均衡","流畅优先"],ref cadence,hints:[
                "跳过额外的平滑等待，优先响应操作。帧间隔可能波动。",
                "根据帧耗时缩短等待，兼顾操作响应与画面平稳。",
                "适当延后过早到达的帧，减少提交间隔波动。可能增加延迟。"]))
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
                if(ImGui.IsItemHovered())ImGui.SetTooltip("按插帧提交比例调整原始帧上限，按实际提交倍率计算。Ctrl + 点击输入数值。");
            }else if(draft.FollowRefresh){
                Row("目标刷新率");
                ImGui.TextColored(Subtle,$"{draft.Target} Hz");
                if(ImGui.IsItemHovered())ImGui.SetTooltip("按刷新率和实测倍率限制原始帧。例如 144 Hz、×4 时约为 36 FPS。");
            }
            else ImGui.TextWrapped("不按倍率限制原始帧率。手动上限仍生效。");
            bool fsrFlip=draft.Flip&&!draft.Streamline&&!draft.Intel;
            if(draft.Flip){
                Switch("GPU 满载或队列拥堵时保护补帧",ref draft.BalanceQueue);
                if(ImGui.IsItemHovered())ImGui.SetTooltip("持续满载且输出处理时间接近原帧间隔时，预留约 6% 余量。队列持续拒收输入时按处理速度限帧。压力缓解后自动恢复。");
            }
            if(fsrFlip){
                Row("UI 处理");
                int method=draft.FsrUi;
                if(Segments("fsrui",["自动","AMD 双输入","独立合成","完整插值"],ref method,hints:[
                    "默认用 AMD 双输入。启用 ReShade 分层或指定识别方式时用独立合成。",
                    "实验功能。提交完整画面和无 UI 底图，由 AMD 识别界面，缺少底图时使用完整画面。",
                    "只插值场景，再叠加单独的 UI 图层。",
                    "仅插值最终画面。关闭 UI 分离，文字或图标可能扭曲。"])){
                    draft.FsrUi=method;
                }
            }else if(!draft.Flip||!draft.Streamline)Switch("分离游戏 UI，减少重影",ref draft.Protect);
            if(fsrFlip?draft.FsrUi is 0 or 2:draft.Protect||(draft.Flip&&draft.Streamline)){
                Row("UI 识别");
                int detect=draft.UiDetect;
                if(Segments("uidetect",["自动","兼容模式","原方式"],ref detect,hints:[
                    "按画面差异识别 UI，定期检查遮罩和合成结果。底图缺失或异常持续时仅显示原始帧，稳定后恢复。",
                    "优先按游戏绘制识别 UI，需要 Flip 和支持完整插件的 ReShade。收不到绘制事件时使用画面差异。",
                    "仅比较画面差异，不重放 UI 绘制，也不采样覆盖率。"]))
                    draft.UiDetect=detect;
            }
            if(gen.SeparateHud&&gen.UiStatusText.Length>0&&(gen.Combined||gen.Enabled)&&draft.Mode==current.Mode)
                ImGui.TextColored(Subtle,gen.UiStatusText);
            if(draft.Flip){
                Switch("连续 2 秒提交低于输入时停止补帧",ref draft.StopSlow);
                if(ImGui.IsItemHovered())ImGui.SetTooltip("默认关闭。开启后仅停止补帧，保留Flip。");
            }
        }
        Section("帧率限制");
        Switch("限制原始帧率",ref draft.Limit);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        float cap=gen.Limiter.Current;
        var hint=cap>0?$"当前上限 {cap:0.#} FPS":"仅前台生效";
        int multiplier=draft.Flip&&draft.Streamline?(draft.Multiplier==0?4:draft.Multiplier):
            draft.Flip&&draft.Intel&&gen.Radeon&&gen.XeMfg.Installed?(draft.XeMultiplier==0?4:draft.XeMultiplier):2;
        if((draft.Adaptive||draft.FollowRefresh)&&draft.Limit&&draft.Generation&&multiplier*draft.Original<draft.Target)
            hint=$"手动限制后最高 {multiplier*draft.Original} FPS";
        ImGui.TextColored(Subtle,hint);
        if(draft.Limit){
            FpsSlider("手动上限",ref draft.Original,30,360);
            if(ImGui.IsItemHovered())ImGui.SetTooltip("仅限制前台游戏的原始帧。与帧率策略同时使用时取较低值。");
        }
        outputDraft=draft==current?null:draft;
        if(!gen.Changing&&gen.DlssError.Length!=0)ImGui.TextWrapped(gen.DlssError);
        else if(!gen.Changing&&gen.SelectedMode==OutputMode.Native){
            var note=gen.LastRequest switch{
                OutputMode.Flip=>gen.FlipStatus,
                OutputMode.Fsr=>gen.Status,
                _=>gen.ComboStatus
            };
            if(!string.IsNullOrEmpty(note)&&note is not ("已关闭" or "关闭" or "跟随游戏原生输出"))
                ImGui.TextWrapped(note);
        }
    }

    private void DrawOutputFooter(FrameGeneration gen)
    {
        var draft=outputDraft??OutputSettings.Read(quality,gen.SettingsMode(quality));
        ImGui.Separator();
        if(draft.Flip&&trial.Owned){
            if(ImGui.Button("恢复无边框"))trial.Request();
            ImGui.SameLine();
            ImGui.TextColored(Warn,"启用 Flip 前请先退出独占全屏");
            return;
        }
        if(!gen.KeepsFlip(draft.Mode)&&gen.Runtimes.Missing(gen.RouteEngine(draft.Mode)) is {} missing){
            if(Primary("安装运行库",7)){page=2;Refresh();}
            ImGui.SameLine();
            ImGui.TextColored(Warn,missing.Description);
            return;
        }
        if(gen.CaptureConflict&&draft.Generation){
            ImGui.TextColored(Warn,"请关闭补帧开关或停用 CleanWindow");
            return;
        }
        if(Primary("应用",5)){
            draft.Write(quality);
            gen.SeparateHud=draft.Protect;
            gen.UiDetect=draft.UiDetect;
            gen.FsrUi=draft.FsrUi;
            gen.Cadence=draft.Cadence;
            gen.XeFallback="";
            gen.ConfigureGeneration(quality);
            gen.RequestMode(draft.Mode);
            outputDraft=null;
            quality.Save();
        }
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        var status=outputDraft.HasValue?"待应用":gen.Changing?"正在应用":gen.ExclusiveOutput?(gen.Enabled?"独占全屏 · FSR FG":"独占全屏 · 原生输出"):gen.Paused?"后台暂停，切回自动恢复":
            gen.SettingsMode(quality)!=gen.SelectedMode?"等待前台窗口":gen.WaitingForWorld?"进入游戏后补帧":gen.Preparing?"正在准备":gen.RemainingSeconds>0?$"试用剩余 {gen.RemainingSeconds} 秒":
            gen.Combined?gen.ComboHud.Length>0?gen.ComboHud:"联合输出采样中":
            gen.Enabled?gen.Rate.Length>0?gen.Rate:"等待补帧输入":
            gen.Flip?"Flip 已开启":"游戏原生输出";
        ImGui.TextColored(outputDraft.HasValue?Warn:Mint,status);
    }
}
