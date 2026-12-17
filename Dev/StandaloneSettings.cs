using Dalamud.Bindings.ImGui;

namespace FramePerfect;

public sealed partial class Plugin
{
    private StandaloneBridge? standalone;
    private long nextStandaloneCheck,nextNrRead;
    private SodiumNR.Status snapshot;
    private SodiumNR.Config? pendingNr;
    private float workScale;
    private bool editingScale;
    private int nrModelState;
    private string standaloneError="";
    private NrSetting[] nrDisplay=[];
    private NrSetting? nrPasses;
    private readonly NrSetting?[] nrFollow=new NrSetting?[5];

    private void CheckStandalone()
    {
        if(NrModule("renodx-dlss5.addon64")!=0)
        {
            if(standalone!=null)
            {
                standalone.Dispose();
                standalone=null;
                nrProvider=0;
                nrCheck=0;
                nrRouted=false;
                dlss?.RequestHistoryReset("RenoDX loaded");
            }
            return;
        }
        if(standalone!=null || dlss?.HooksOk!=true || fg is not {Rtx:true} ||
            NrModule("nvngx_dlss.dll")==0)return;
        var directory=Path.Combine(qualityDir,"SodiumNR");
        if(!File.Exists(Path.Combine(directory,"standalone.enabled")) ||
            !File.Exists(Path.Combine(directory,"SodiumNR.dll")))return;
        try
        {
            if(NrModule("nvngx_dlssnr.dll")!=0)throw new InvalidOperationException("已有 NR 推理库驻留，跳过独立版");
            if(NrModule("SodiumNR.dll")!=0)throw new InvalidOperationException("旧实例尚未释放");
            var ini=Path.Combine(directory,"SodiumNR.ini");
            bool active=File.Exists(ini)&&File.ReadLines(ini).Contains("NeuralUplift=1");
            standalone=new StandaloneBridge(directory,Write);
            standaloneError="";
            snapshot=default;
            nrModelState=0;
            requestedSwitch=null;
            pendingNr=null;
            editingScale=false;
            nrSettings.Clear();
            nrMessage="";
            nextNrRead=0;
            RouteNr(active);
            Write("SodiumNR · 已接入游戏 DLSS，等待 DX11 输入");
        }
        catch(Exception e)
        {
            standaloneError=e.Message;
            Write("SodiumNR · "+e.Message);
            nextStandaloneCheck=Environment.TickCount64+10000;
        }
    }

    private bool? requestedSwitch;
    private void RouteNr(bool active)
    {
        if(nrRouted==active)return;
        nrRouted=active;
        fg?.RetryXe();
        dlss?.RequestHistoryReset("NR route");
    }

    // Keep the switch and the SR route in sync even with the settings window closed.
    private void UpdateStandalone(StandaloneBridge bridge)
    {
        if(bridge.Failure.Length!=0){RouteNr(false);return;}
        var now=Environment.TickCount64;
        if(now<nextNrRead)return;
        if(requestedSwitch is bool enabled){
            // A switch can arrive before the first snapshot. Preserve all
            // other settings when the renderer finishes starting.
            if(snapshot.Running==0 && !bridge.Control(null,out snapshot)){
                nextNrRead=now+250;
                return;
            }
            var c=pendingNr??snapshot.Desired;
            c.Enabled=enabled?1u:0u;
            pendingNr=c;
        }
        if(!bridge.Control(pendingNr,out var updated)){
            nextNrRead=now+(pendingNr.HasValue?32:250);
            return;
        }
        if(pendingNr!=null)dlss?.RequestHistoryReset("SodiumNR settings");
        snapshot=updated;
        if(visible && page==0 && snapshot.Desired.Enabled!=0){
            int state=bridge.ModelState();
            if(state!=-2)nrModelState=state;
        }
        requestedSwitch=null;
        pendingNr=null;
        nextNrRead=now+250;
        RouteNr(snapshot.Desired.Enabled!=0);
    }

    private void DrawStandaloneSwitch()
    {
        bool on=nrRouted;
        if(Switch("DLSS NR",ref on,"##standaloneToggle")){
            nextNrRead=0;
            requestedSwitch=on;
            RouteNr(on);
        }
        if(standalone!.Failure.Length!=0)ImGui.TextColored(Warn,standalone.Failure);
        else if(!on)ImGui.TextColored(Subtle,"开启后使用 DLSS，关闭后恢复原超分引擎");
    }

    private void DrawStandalone(FrameGeneration gen,StandaloneBridge bridge)
    {
        DrawStandaloneSwitch();
        if(!nrRouted)return;
        Section("DLSS 超分辨率");
        DrawDlssOptions(gen,true);
        Section("神经渲染  ·  SodiumNR");
        if(bridge.Failure.Length!=0)ImGui.TextColored(Warn,bridge.Failure);
        else if(snapshot.Running==0)ImGui.TextColored(Subtle,"等待游戏 DLSS 输入");
        else
        {
            var c=pendingNr??snapshot.Desired;
            bool changed=false;
            int order=(int)c.Before;
            Choice("处理顺序",["先超分，再 NR","先 NR，再超分"],ref order);
            int follow=(int)c.Follow;
            Choice("推理尺寸",["固定比例","跟随游戏输入"],ref follow);
            changed|=order!=c.Before || follow!=c.Follow;
            c.Before=(uint)order;
            c.Follow=(uint)follow;
            if(follow==0)
            {
                if(!editingScale)workScale=c.Scale*100;
                Row("推理比例");
                ImGui.SetNextItemWidth(Space-Em*4.75f);
                if(ImGui.SliderFloat("##nrScale",ref workScale,50,100,"",ImGuiSliderFlags.AlwaysClamp))
                    editingScale=true;
                if(ImGui.IsItemDeactivatedAfterEdit())
                {
                    editingScale=false;
                    c.Scale=Math.Clamp(workScale/100,.5f,1f);
                    changed=true;
                }
                ImGui.SameLine(0,.5f*Em);
                ImGui.TextUnformatted($"{workScale:F1}%");
            }
            else editingScale=false;
            if(changed){pendingNr=c;nextNrRead=0;}
            if(pendingNr.HasValue || snapshot.Requested!=snapshot.Committed)
                ImGui.TextColored(Subtle,"等待下一帧应用");
            else if(snapshot.Applied.Enabled==0)ImGui.TextColored(Subtle,"神经渲染已关闭");
            else
            {
                ImGui.TextUnformatted($"累计交付 {snapshot.Delivered} 帧  ·  跳过 {snapshot.Skipped} 帧");
                if(snapshot.WorkW!=0)
                    ImGui.TextUnformatted($"最近推理 {snapshot.WorkW} × {snapshot.WorkH}  ·  目标 {snapshot.TargetW} × {snapshot.TargetH}");
                if(snapshot.Sample!=0 && snapshot.TotalUs!=0)
                    ImGui.TextColored(Subtle,$"最近 GPU 采样  ·  模型 {snapshot.ModelUs/1000f:F2} ms  ·  总计 {snapshot.TotalUs/1000f:F2} ms");
            }
        }
        if(snapshot.Running==0)return;
        if(nrSettings.Count==0){
            if(!bridge.Settings(nrSettings)){
                ImGui.TextColored(Subtle,"等待读取 NR 参数，请确认独立库已更新");
                return;
            }
            Write($"SodiumNR · 已读取 {nrSettings.Count} 项画质参数");
            nrMessage="调整参数后，点击应用修改";
            nrPasses=nrSettings.Find(x=>x.Key=="NRPasses");
            for(int i=2;i<=4;i++)nrFollow[i]=nrSettings.Find(x=>x.Key==$"NRPass{i}FollowPass1");
            // Keep the wire order intact. Only the presentation list groups model
            // response and gain controls by their localized labels.
            nrDisplay=nrSettings.OrderBy(x=>x.Model?x.Label.Order+1:0).ToArray();
        }
        string group="";
        int passes=(int)(nrPasses?.Edit??1);
        foreach(var x in nrDisplay)
        {
            var key=x.Key;
            bool pass=key.StartsWith("NRPass",StringComparison.Ordinal)&&key.Length>6&&key[6] is >= '2' and <= '4';
            if(pass){
                int number=key[6]-'0';
                if(number>passes)continue;
                if(nrFollow[number]?.Edit==1 && key[7..] is not ("Intensity" or "Transfer" or "Color" or "FollowPass1"))continue;
            }
            if(key=="NRChainedHistory" && passes==1)continue;
            var next=x.Key switch {
                "NRPasses" or "NRChainedHistory"=>"多遍推理  ·  Multi Pass",
                "NRIntensity" or "NRPreset" or "NRStyle"=>"模型与强度",
                "NRTransferMode" or "NRTransferStrength" or "NRColorStrength" or "NRChromaClamp" or
                "NRStyleHighlightGuard" or "NRNeuralFloorGuard"=>"色彩迁移与保护",
                "NRCostMeter" or "NRGpuTimers"=>"性能统计",
                "NRSdrBlackRestore" or "NRDisplayPedestal" or "NRPQCalibration" or
                "NRDiffuseWhiteNits" or "NRPaperWhiteScale"=>"黑位与亮度",
                _=>x.Label.Group
            };
            if(group!=next){
                Section(group=next);
                if(x.Key=="NRPasses")ImGui.TextColored(Subtle,"每增加一遍都会额外占用 GPU 和显存，建议从 1 遍开始");
                if(x.Model && next=="模型响应"){
                    ImGui.TextColored(Subtle,"实验性权重  ·  应用后重新加载 SodiumXIV 生效");
                    ImGui.TextColored(nrModelState<0?Warn:Subtle,nrModelState switch {
                        -1=>"当前模型不匹配或资源不可用，保留原始权重",
                        1=>"等待首次模型加载",2=>"自定义权重已载入",3=>"权重已修改，等待重载",_=>"当前使用原始权重"});
                }
                if(x.Key=="NRSdrBlackRestore")ImGui.TextColored(Subtle,"按 NR 输入格式生效。PQ 校准只影响 PQ 编码的 HDR 输入");
                if(x.Key=="NRLookMode")ImGui.TextColored(Subtle,"开启风格模式后，下方风格参数生效");
            }
            ImGui.PushID(key);
            try{
                string[]? choices=x.Key switch {
                    "NRStyle" or "NRPass2Style" or "NRPass3Style" or "NRPass4Style"=>["运行库自动","自然","电影"],
                    "NRPreset"=>["默认","预设 1","预设 2","预设 3"],
                    "NRSdrBlackRestore"=>["自动（近黑区域）","所有区域","平滑过渡","关闭"],
                    "NRDisplayPedestal"=>["自动","始终开启","平滑自动","关闭"],
                    "NRDetailStability"=>["自动（推荐）","关闭","始终开启"],
                    "NRLookStabilize"=>["关闭","静态","运动"],
                    "NRLookUpsample"=>["自动","边缘感知","经典","边缘感知（区域输入）"],
                    "NRTransferMode"=>["限制比例","匹配曲线"],
                    _=>null
                };
                if(choices!=null){
                    int index=Math.Clamp((int)x.Edit,0,choices.Length-1);
                    Choice(x.Label.Name,choices,ref index);
                    x.Edit=index;
                }
                else if(x.Key=="NRSkinStructure" || (pass && key.EndsWith("Skin",StringComparison.Ordinal))){
                    bool auto=x.Edit<0;
                    Row("皮肤结构");
                    if(Switch("自动",ref auto))x.Edit=auto?-1:0;
                    if(!auto){
                        Row("皮肤强度");
                        ImGui.SetNextItemWidth(-1);
                        ValueSlider("##skinStrength",ref x.Edit,0,1,$"{x.Edit:F3}");
                    }
                }
                else DrawNrRow(x);
            }finally{ImGui.PopID();}
        }
    }
}
