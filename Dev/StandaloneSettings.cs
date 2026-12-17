using Dalamud.Bindings.ImGui;

namespace FramePerfect;

public sealed partial class Plugin
{
    private StandaloneBridge? standalone;
    private long nextStandaloneCheck,nextNrRead;
    private SodiumNR.Status snapshot;
    private SodiumNR.Config? pendingNr;
    private SodiumNR.Config? nrRouteDraft;
    private SodiumNR.Config DisplayRoute=>nrRouteDraft??pendingNr??snapshot.Desired;
    private float workScale;
    private bool editingScale;
    private int nrModelState;
    private string standaloneError="",srWait="";
    private NrSetting[] nrDisplay=[];
    private NrSetting? nrPasses;
    private readonly NrSetting?[] nrFollow=new NrSetting?[5];

    private void CheckStandalone()
    {
        if(NrModule("renodx-dlss5.addon64")!=0)
        {
            srWait="";
            if(standalone!=null)
            {
                if(fg!=null)fg.NrPresent=null;
                standalone.Dispose();
                standalone=null;
                nrProvider=0;
                nrCheck=0;
                nrRouted=false;
                dlss?.RequestHistoryReset("RenoDX loaded");
            }
            return;
        }
        if(standalone!=null || nrInstalling || dlss?.HooksOk!=true || fg is not {Rtx:true})return;
        var directory=Path.Combine(qualityDir,"SodiumNR");
        if(!NrInstaller.Installed(directory))return;
        try
        {
            if(StandaloneBridge.StopState is {Length:>0} state){
                standaloneError=state;
                return;
            }
            if(NrModule("nvngx_dlssnr.dll")!=0)throw new InvalidOperationException("已有 NR 推理库驻留，跳过独立版");
            if(NrModule("SodiumNR.dll")!=0)throw new InvalidOperationException("旧实例尚未释放");
            var ini=Path.Combine(directory,"SodiumNR.ini");
            bool active=File.Exists(ini)&&File.ReadLines(ini).Contains("NeuralUplift=1");
            var sr=DlssSrModule.Acquire(out srWait);
            if(sr==null){
                standaloneError="";
                nextStandaloneCheck=Environment.TickCount64+3000;
                return;
            }
            string? devHost=pi.IsDev ? Path.Combine(Path.GetDirectoryName(devFile)!,"NR","SodiumNR.dll") : null;
            if(!File.Exists(devHost))devHost=null;
            standalone=new StandaloneBridge(directory,Write,sr,devHost);
            if(devHost!=null)Write("SodiumNR · 已使用 Dev 运行库");
            standaloneError="";
            snapshot=default;
            nrModelState=0;
            requestedSwitch=null;
            pendingNr=null;
            nrRouteDraft=null;
            editingScale=false;
            nrSettings.Clear();
            nrMessage="";
            nextNrRead=0;
            RouteNr(active);
            Write($"SodiumNR · 已接入 DLSS SR {sr.Label}，等待 DX11 输入");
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
        if(fg!=null)fg.NrPresent=bridge.NeedsPresent(snapshot.Desired,fg.MemoryPressure)?bridge:null;
        if(visible && page==0 && snapshot.Desired.Enabled!=0){
            int state=bridge.ModelState();
            if(state!=-2)nrModelState=state;
        }
        requestedSwitch=null;
        pendingNr=null;
        nextNrRead=now+250;
        RouteNr(snapshot.Desired.Enabled!=0);
        if(bridge.Recovery.TakeRequest(nrRouted))dlss?.RecoverNrCreate();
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
    }

    private void DrawModelSlot(NrSetting slot)
    {
        int index=(int)slot.Edit-1;
        Choice("权重槽位",["1","2","3","4","5","6","7","8"],ref index);
        slot.Edit=index+1;
        var save=ImGui.Button("保存权重");
        ImGui.SameLine();
        var load=ImGui.Button("读取权重");
        if(!save && !load)return;
        try{
            var path=Path.Combine(qualityDir,"SodiumNR",$"Model-{index+1}.json");
            var axes=nrSettings.Where(x=>x.Model).ToArray();
            if(axes.Length!=31)throw new InvalidDataException("权重参数不完整");
            if(save){
                if(axes.Any(x=>!x.Valid))throw new InvalidDataException("权重数值无效");
                File.WriteAllText(path+".tmp",System.Text.Json.JsonSerializer.Serialize(axes.ToDictionary(x=>x.Key,x=>x.Edit)));
                File.Move(path+".tmp",path,true);
                nrMessage="权重已保存";
            }else{
                if(!File.Exists(path)){nrMessage="空槽位";return;}
                var values=System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,float>>(File.ReadAllText(path));
                if(values?.Count!=axes.Length || axes.Any(x=>!values.TryGetValue(x.Key,out float v) ||
                    !float.IsFinite(v) || v<x.Low || v>x.High))throw new InvalidDataException("权重文件无效");
                foreach(var axis in axes)axis.Edit=values[axis.Key];
                nrMessage="已读取权重，等待应用";
            }
        }catch(Exception e){Write("NR 权重槽位 · "+e.Message);nrMessage="权重槽位读写失败";}
    }

    private void DrawNrSharing()
    {
        bool extended=(snapshot.Capabilities&32)!=0;
        if(ImGui.SmallButton("RenoDX 经典")){
            var model=new FileInfo(Path.Combine(NrRoot,NrInstaller.Model));
            bool native=model.Exists && model.Length==NrInstaller.Native.Size;
            var classic=NrPreset.Classic(native);
            if(classic.Keys.Any(key=>!NrPreset.Routing(key)&&!nrSettings.Exists(x=>x.Key==key)))
                nrMessage="请更新 SodiumNR 运行库";
            else StageNrPreset(classic,true);
        }
        if(ImGui.IsItemHovered())ImGui.SetTooltip("模拟 RenoDX 3.0.8 · 重置画质和权重 · 超分后 100% 推理");
        ImGui.SameLine();
        if(ImGui.SmallButton("导出配置##nr")){
            try{
                var c=DisplayRoute;
                var fields=nrSettings.Select(x=>(x.Key,x.Edit))
                    .Append(("NRHookPoint",(float)c.Before)).Append(("NRFollowInputRes",(float)c.Follow))
                    .Append(("NRResolutionScale",c.Scale));
                ImGui.SetClipboardText(NrPreset.Export(fields));
                nrMessage="NR 配置已复制";
            }catch(Exception){nrMessage="剪贴板不可用";}
        }
        ImGui.SameLine();
        if(ImGui.SmallButton("导入配置##nr")){
            try{
                var allowed=nrSettings.Select(x=>(x.Key,x.Low,x.High,x.Kind!=0))
                    .Append(("NRHookPoint",0f,extended?2f:1f,true))
                    .Append(("NRFollowInputRes",0f,1f,true))
                    .Append(("NRResolutionScale",extended ? .33f : .5f,1f,false));
                var values=NrPreset.Parse(ImGui.GetClipboardText()??"",allowed);
                if(values.Count==0)nrMessage="未找到 NR 配置";
                else StageNrPreset(values,false);
            }catch(Exception){nrMessage="NR 配置无效，未导入";}
        }
    }

    private void StageNrPreset(Dictionary<string,float> values,bool classic)
    {
        foreach(var row in nrSettings){
            if(values.TryGetValue(row.Key,out float v))row.Edit=v;
            else if(classic && row.Key is not ("NRCostMeter" or "NRGpuTimers" or "NRModelArchetype"))
                row.Edit=row.Stock;
        }
        if(values.TryGetValue("NRHookPoint",out float order)){
            var c=pendingNr??snapshot.Desired;
            c.Before=(uint)order;
            c.Follow=(uint)values["NRFollowInputRes"];
            c.Scale=values["NRResolutionScale"];
            nrRouteDraft=c;
            editingScale=false;
        }
        nrMessage=classic?"RenoDX 经典 · 等待应用":"NR 配置已读取";
    }

    private void DrawStandalone(FrameGeneration gen,StandaloneBridge bridge)
    {
        DrawStandaloneSwitch();
        if(!nrRouted)return;
        Section("DLSS 超分辨率");
        DrawDlssOptions(gen,true);
        Section("神经渲染  ·  SodiumNR");
        if(gen.BudgetWidth!=0)ImGui.TextColored(Warn,$"显存保护 · 推理宽度上限 {gen.BudgetWidth} px");
        else if(gen.BudgetHostMissing)ImGui.TextColored(Warn,"显存紧张 · 自动降档需更新 SodiumNR");
        if(bridge.Failure.Length!=0)ImGui.TextColored(Warn,bridge.Failure);
        else if(snapshot.Running==0)ImGui.TextColored(Subtle,"等待游戏 DLSS 输入");
        else
        {
            var c=DisplayRoute;
            bool changed=false;
            int order=(int)c.Before;
            bool extended=(snapshot.Capabilities&32)!=0;
            Choice("处理顺序",extended?["先超分，再 NR","先 NR，再超分","最终呈现（含 UI）"]:["先超分，再 NR","先 NR，再超分"],ref order);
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
                if(ImGui.SliderFloat("##nrScale",ref workScale,extended?33:50,100,"",ImGuiSliderFlags.AlwaysClamp))
                    editingScale=true;
                if(ImGui.IsItemDeactivatedAfterEdit())
                {
                    editingScale=false;
                    c.Scale=Math.Clamp(workScale/100,extended ? .33f : .5f,1f);
                    changed=true;
                }
                ImGui.SameLine(0,.5f*Em);
                ImGui.TextUnformatted($"{workScale:F1}%");
            }
            else editingScale=false;
            if(changed){
                if(nrRouteDraft.HasValue)nrRouteDraft=c;
                else {pendingNr=c;nextNrRead=0;}
            }
            if(pendingNr.HasValue || snapshot.Requested!=snapshot.Committed)
                ImGui.TextColored(Subtle,"等待下一帧应用");
            else if(snapshot.Applied.Enabled==0)ImGui.TextColored(Subtle,"神经渲染已关闭");
        }
        if(snapshot.Running==0)return;
        if(nrSettings.Count==0){
            if(!bridge.Settings(nrSettings)){
                ImGui.TextColored(Subtle,"等待读取 NR 参数，请确认独立库已更新");
                return;
            }
            Write($"SodiumNR · 已读取 {nrSettings.Count} 项画质参数");
            nrMessage="";
            nrPasses=nrSettings.Find(x=>x.Key=="NRPasses");
            for(int i=2;i<=4;i++)nrFollow[i]=nrSettings.Find(x=>x.Key==$"NRPass{i}FollowPass1");
            // Keep the wire order intact. Only the presentation list groups model
            // response and gain controls by their localized labels.
            nrDisplay=nrSettings.OrderBy(x=>x.Model?x.Label.Order+1:0).ToArray();
        }
        DrawNrSharing();
        var modelLow=nrSettings.Find(x=>x.Key=="NRModelSliderMin");
        var modelHigh=nrSettings.Find(x=>x.Key=="NRModelSliderMax");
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
            if(key.StartsWith("NRPresent",StringComparison.Ordinal) && DisplayRoute.Before!=2)continue;
            var next=x.Key switch {
                "NRDepthMode" or "NRMVecScaleX" or "NRMVecScaleY"=>"深度与运动矢量",
                "NRFeedMode" or "NRNormGovernor" or "NRNormCutAware" or "NRNormAttackStops" or
                "NRNormReleaseStops" or "NRNormSlewStops" or "NRProxyAnchor" or "NRLinearUnitNits"=>"亮度与归一化",
                "NRPasses" or "NRChainedHistory"=>"多遍推理  ·  Multi Pass",
                "NRIntensity" or "NRPreset" or "NRStyle"=>"模型与强度",
                "NRTransferMode" or "NRTransferStrength" or "NRColorStrength" or "NRChromaClamp" or
                "NRStyleHighlightGuard" or "NRNeuralFloorGuard"=>"色彩迁移与保护",
                "NRCostMeter" or "NRGpuTimers"=>"性能统计",
                "NRCodecMode" or "NRSourceEncoding"=>"色彩处理",
                "NRSdrBlackRestore" or "NRDisplayPedestal" or "NRPQCalibration" or
                "NRDiffuseWhiteNits" or "NRPaperWhiteScale"=>"黑位与亮度",
                _=>x.Label.Group
            };
            if(group!=next){
                Section(group=next);
                if(x.Model && next=="模型响应"){
                    ImGui.TextColored(Subtle,"实验性权重  ·  应用后重新加载 SodiumXIV 生效");
                    ImGui.TextColored(nrModelState<0?Warn:Subtle,nrModelState switch {
                        -1=>"当前模型不匹配或资源不可用，保留原始权重",
                        1=>"等待首次模型加载",2=>"自定义权重已载入",3=>"权重已修改，等待重载",_=>"当前使用原始权重"});
                }
            }
            ImGui.PushID(key);
            try{
                string[]? choices=x.Key switch {
                    "NRStyle" or "NRPass2Style" or "NRPass3Style" or "NRPass4Style"=>["运行库自动","自然","电影"],
                    "NRDepthMode"=>["跟随游戏","正向深度","反向深度"],
                    "NRFeedMode"=>["自动","逐帧测光","游戏曝光"],
                    "NRNormGovernor"=>["关闭","限速","稳定"],
                    "NRPresentWhiteSource"=>["自动","Windows","游戏"],
                    "NRPreset"=>["默认","预设 1","预设 2","预设 3"],
                    "NRCodecMode"=>["经典","固定锚点","自动","显示映射","感知色彩（实验）","保留原色（实验 · FP32）"],
                    "NRSourceEncoding"=>["自动","sRGB","线性","PQ","Gamma 2.2","Gamma 2.4"],
                    "NRSdrBlackRestore"=>["自动（近黑区域）","所有区域","平滑过渡","关闭"],
                    "NRDisplayPedestal"=>["自动","始终开启","平滑自动","关闭"],
                    "NRDetailStability"=>["自动（推荐）","关闭","始终开启"],
                    "NRLookStabilize"=>["关闭","静态","运动"],
                    "NRLookUpsample"=>["自动","边缘感知","经典","边缘感知（区域输入）"],
                    "NRTransferMode"=>["限制比例","匹配曲线"],
                    _=>null
                };
                if(key.StartsWith("NRLayer",StringComparison.Ordinal) && key.EndsWith("Stage",StringComparison.Ordinal)){
                    int pos=(int)x.Edit;
                    Choice(x.Label.Name,["NR 前","NR 后"],ref pos);
                    x.Edit=pos;
                }
                else if(choices!=null){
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
                        ValueSlider("##skinStrength",ref x.Edit,0,x.High,$"{x.Edit:F3}");
                    }
                }
                else if(x.Model && modelLow!=null && modelHigh!=null)
                    DrawNrRow(x,Math.Max(x.Low,modelLow.Edit),Math.Min(x.High,modelHigh.Edit));
                else if(key=="NRModelArchetype")DrawModelSlot(x);
                else if(key is "NRModelSliderMin" or "NRModelSliderMax"){
                    Row(x.Label.Name);
                    if(ImGui.InputFloat("##bound",ref x.Edit,.1f,1f,"%.3f") && float.IsFinite(x.Edit))
                        x.Edit=Math.Clamp(x.Edit,x.Low,x.High);
                }
                else DrawNrRow(x);
            }finally{ImGui.PopID();}
        }
    }
}
