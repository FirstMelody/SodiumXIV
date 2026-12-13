using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace FramePerfect;

public sealed partial class Plugin
{
    private int page;
    private static readonly string[] Pages=["超分","补帧与 Flip","运行库与状态"];
    private static readonly Vector4 Panel=new(.125f,.165f,.215f,1);
    private static readonly Vector4 Selected=new(.095f,.275f,.26f,1);
    private static readonly Vector4 Warn=new(1,.77f,.46f,1);
    private static float Em=>ImGui.GetTextLineHeight();
    private static float Space=>ImGui.GetContentRegionAvail().X;

    private void StartOutput(bool test)
    {
        if(quality.PreferIntel)fg?.StartIntel(test);
        else fg?.SetCombined(true,test);
    }
    private void HandleCommand(string command,string args)
    {
        switch(args.Trim().ToLowerInvariant()){
            case "hud": SetHud(!quality.ShowPerformance);break;
            case "xefg on":
            case "xefg":
                if(fg==null||trial.Owned||fg.Flip||fg.Enabled||(fg.Combined&&!fg.IntelActive)){
                    visible=true;
                    break;
                }
                bool timed=args.Trim().Equals("xefg",StringComparison.OrdinalIgnoreCase);
                if(!fg.IntelActive)fg.StartIntel(timed);
                else if(timed)StopOutput();
                break;
            case "off": StopOutput();break;
            case "on":
            case "combo":
                if(fg==null||trial.Owned||fg.Enabled||fg.Flip){
                    visible=true;
                    break;
                }
                bool test=args.Trim().Equals("combo",StringComparison.OrdinalIgnoreCase);
                if(!fg.Combined)StartOutput(test);
                else if(test)StopOutput();
                break;
            case "fg": fg?.Set(!fg.Enabled);break;
            case "flip": fg?.ToggleOutput(!fg.Flip);break;
            default: Toggle();break;
        }
    }
    private void StopOutput()
    {
        if(fg==null)return;
        fg.CancelAutomaticFg();
        if(fg.Combined)fg.SetCombined(false);
        else if(fg.Flip)fg.ToggleOutput(false);
        else if(fg.Enabled)fg.Set(false);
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

    private static bool Segments(string id,string[] options,ref int index,bool navigation=false)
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

    private static bool Switch(string label,ref bool value)
    {
        float em=Em;
        var p=ImGui.GetCursorScreenPos();
        var size=new Vector2(em*2.7f+ImGui.CalcTextSize(label).X,em*1.5f);
        bool pressed=ImGui.InvisibleButton(label,size,ImGuiButtonFlags.None);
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
        ImGui.SameLine(Em*8.8f);
    }

    private static bool Primary(string label)
    {
        ImGui.PushStyleColor(ImGuiCol.Button,Mint);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered,new Vector4(.58f,.99f,.84f,1));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive,new Vector4(.31f,.78f,.67f,1));
        ImGui.PushStyleColor(ImGuiCol.Text,new Vector4(.025f,.115f,.12f,1));
        try { return ImGui.Button(label,new Vector2(Em*8,Em*1.95f)); }
        finally { ImGui.PopStyleColor(4); }
    }

    private void DrawSettings()
    {
        Segments("tabs",Pages,ref page,true);
        var open=ImGui.BeginChild(Pages[page],Vector2.Zero,false);
        try
        {
            if(!open)return;
            if(page==2)DrawLibrary();
            else if(fg==null)ImGui.TextWrapped("画面模块不可用  "+qualityInfo);
            else if(page==0)DrawQuality();
            else DrawOutput(fg);
        }
        finally{ImGui.EndChild();}
    }

    private static bool FpsSlider(string label,ref int value,int min,int max)
    {
        Row(label);
        ImGui.SetNextItemWidth(-1);
        ImGui.SliderInt("##"+label,ref value,min,max,"%d FPS",ImGuiSliderFlags.AlwaysClamp);
        value=Math.Clamp(value,min,max);
        return ImGui.IsItemDeactivatedAfterEdit();
    }

    private void DrawOutput(FrameGeneration gen)
    {
        bool active=gen.Combined||gen.Enabled||gen.Flip;
        bool flip=active?gen.Combined||gen.Flip:quality.PreferFlip;
        bool generate=active?gen.Combined||gen.Enabled:quality.PreferGeneration;
        bool save=false;
        Section(active?"输出方式    ·    请先停止再切换":"输出方式");
        ImGui.BeginDisabled(active);
        try
        {
            if(Switch("无边框 Flip",ref flip)){
                gen.CancelAutomaticFg();
                quality.PreferFlip=flip;
                save=true;
            }
            ImGui.SameLine(Em*16);
            if(Switch("补帧",ref generate)){
                gen.CancelAutomaticFg();
                quality.PreferGeneration=generate;
                save=true;
            }
            if(generate)
            {
                Row("补帧引擎");
                if(flip){
                    int selected=(active?gen.IntelActive:quality.PreferIntel)?1:0;
                    if(Segments("engine",["FSR FG","XeFG  ·  XeLL"],ref selected)){
                        quality.PreferIntel=selected==1;save=true;
                    }
                }
                else ImGui.TextUnformatted("FSR FG   ·   XeFG 需开启 Flip");
            }
        }
        finally { ImGui.EndDisabled(); }
        if(generate)
        {
            if(flip&&ImGui.IsItemHovered())ImGui.SetTooltip("XeFG 尚在试验中，运行时会以 XeLL 接管 Reflex。");
            Section("补帧参数");
            Row("帧率策略");
            int strategy=quality.AdaptiveOutput?1:0;
            if(Segments("strategy",["固定 ×2","自适应目标"],ref strategy)){
                quality.AdaptiveOutput=strategy==1;save=true;
            }
            if(quality.AdaptiveOutput){
                int target=quality.OutputTarget;
                save|=FpsSlider("目标提交帧率",ref target,60,480);
                quality.OutputTarget=target;
                if(ImGui.IsItemHovered())ImGui.SetTooltip("根据实际提交比例调整原始帧上限，最高 ×2。按 Ctrl 点击可输入数值。");
            }
            bool protect=quality.ProtectHud;
            if(Switch("分离游戏 UI，减少重影",ref protect)){
                quality.ProtectHud=gen.SeparateHud=protect;save=true;
            }
        }
        Section("帧率限制");
        bool limit=quality.LimitOriginal;
        if(Switch("限制原始帧率",ref limit)){quality.LimitOriginal=limit;save=true;}
        ImGui.SameLine();
        float cap=gen.Limiter.Current;
        ImGui.AlignTextToFramePadding();
        var hint=cap>0?$"当前上限 {cap:0.#} FPS":"仅前台生效";
        if(limit&&generate&&quality.AdaptiveOutput&&2*quality.OriginalLimit<quality.OutputTarget)
            hint=$"手动限制后最高 {2*quality.OriginalLimit} FPS";
        ImGui.TextColored(Subtle,hint);
        if(limit){
            int fps=quality.OriginalLimit;
            save|=FpsSlider("手动上限",ref fps,30,360);
            quality.OriginalLimit=fps;
            if(ImGui.IsItemHovered())ImGui.SetTooltip("仅限制前台游戏的原始帧。与自适应同时使用时取较低值。");
        }
        if(save)quality.Save();

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        if(active)
        {
            if(Primary("停止输出"))StopOutput();
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Mint,gen.Preparing?"正在准备":gen.RemainingSeconds>0?$"试用剩余 {gen.RemainingSeconds} 秒":
                gen.Combined&&gen.ComboHud.Length>0?gen.ComboHud:generate?gen.Rate.Length>0?gen.Rate:"等待补帧输入":"Flip 已启用");
        }
        else if(!flip&&!generate)ImGui.TextColored(Subtle,"使用游戏原生输出");
        else if(flip&&trial.Owned){
            if(Primary("恢复无边框"))trial.Request();
        }
        else
        {
            void Start(bool test)
            {
                gen.CancelAutomaticFg();
                if(generate&&flip)StartOutput(test);
                else if(flip)gen.ToggleOutput(true,test);
                else gen.Set(true,test);
            }
            if(Primary("启动输出"))Start(false);
            ImGui.SameLine();
            if(ImGui.Button("试用 15 秒",new Vector2(Em*7,Em*1.95f)))Start(true);
            if(flip){ImGui.SameLine();ImGui.AlignTextToFramePadding();ImGui.TextColored(Subtle,"需无边框全屏");}
            if(gen.Combined||gen.Flip||gen.Enabled)return;
            var note=flip?generate?gen.ComboStatus:gen.FlipStatus:gen.Status;
            if(note is not ("已关闭" or "关闭" or "跟随游戏原生输出"))
                ImGui.TextWrapped(note);
        }
    }
}
