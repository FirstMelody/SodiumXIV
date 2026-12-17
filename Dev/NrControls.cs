using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Bindings.ImGui;

namespace FramePerfect;

internal sealed class NrSetting(string key,float value,float low,float high,uint kind,bool live)
{
    internal readonly string Key=key;
    internal readonly bool Live=live;
    internal readonly float Original=value,Low=low,High=high;
    internal readonly uint Kind=kind;
    internal float Saved=value,Edit=value,Stock=value;
    internal bool Dirty=>Edit!=Saved;
    internal bool Valid=>float.IsFinite(Edit)&&Edit>=Low&&Edit<=High&&(Kind is 0 or 3 or 4||Edit==MathF.Truncate(Edit));
    internal readonly (string Group,string Name,int Order) Label=NrLabels.All.GetValueOrDefault(key,("其他参数","未识别参数",int.MaxValue));
    internal bool Model=>Live && Key.StartsWith("NRModel",StringComparison.Ordinal)
        && Key is not ("NRModelSliderMin" or "NRModelSliderMax" or "NRModelArchetype");
    internal string Effect=>Kind==3?"只读":Model?"重载":Live?"即时":"重启";
    internal static bool StageOrder(NrSetting order,NrSetting ratio,NrSetting follow,int next){
        if(next is <0 or >2||order.Kind==3||next<order.Low||next>order.High)return false;
        if(next==2){order.Edit=next;return true;}
        if(follow.Kind!=2||ratio.Kind!=0||ratio.Low>1||ratio.High<1||next<follow.Low||next>follow.High)return false;
        order.Edit=next;
        follow.Edit=next;
        ratio.Edit=1;
        return true;
    }
    internal static NrSetting Startup(string k,float v){
        (float min,float max,uint kind)=k switch {
            "NRResolutionScale"=>(.33f,1f,0u),
            "NRPasses"=>(1,4,1u),
            "NRHookPoint"=>(0,2,1u),
            "NRToggleKey" or "NRScreenshotKey" or "NRShotKey"=>(0,255,1u),
            "NRScreenshotJpegQuality"=>(1,100,1u),
            "NRMVecScaleX" or "NRMVecScaleY"=>(-4,4,0u),
            "NRColorStrength" or "NRTransferStrength" or "NRLocalStructure" or "NRLocalTone"=>(0,1,0u),
            "NeuralUplift" or "NREnableUpscaling" or "NRFollowInputRes" or "NRChainedHistory" or
            "NRChromaClamp" or "NRCostMeter" or "NRDiagnostics" or "NRGpuTimers" or "NREditTrace" or
            "NRDirectFinalWrite" or "NRNormCutAware" or "NRPresentFgMotion" or "NRPresentGuides" or
            "NRPresentNonBlocking" or "NRPresentSdrBlackCorrection" or "NRPresentUICorrection" or
            "NRNeuralFloorGuard" or "NRSkinIndependent" or "NRStyleHighlightGuard" or "NRUICorrection"=>(0,1,2u),
            _ when k.StartsWith("NRPass") && (k.EndsWith("AutoMask")||k.EndsWith("FollowPass1")||k.EndsWith("UICorrection"))=>(0,1,2u),
            "NRSkinStructure"=>(-1,2,0u),
            _ when k.StartsWith("NRPass") && k.EndsWith("Skin")=>(-1,2,0u),
            _ when k.StartsWith("NRPass") && !k.EndsWith("Style")=>(0,1,0u),
            // No published slider bounds. Keep unknown keys and lifetime controls read-only.
            "NRCodecMode" or "NRDepthMode" or "NRFeedMode" or "NRNormGovernor" or
            "NRPresentEncoding" or "NRPresentWhiteSource" or "NRProxyAnchor" or "NRScreenshotFormat" or
            "NRScreenshotLayout" or "NRScreenshotSource" or "NRSdrBlackRestore" or "NRSleepMode" or
            "NRSourceEncoding" or "NRTransferMode" or "NRPass2Style" or "NRPass3Style" or "NRPass4Style"=>(0,255,5u),
            "NRDiffuseWhiteNits" or "NRLinearUnitNits" or "NRPresentWhiteNits" or "NRPaperWhiteScale" or
            "NRPQCalibration" or "NRNormAttackStops" or "NRNormReleaseStops" or "NRNormSlewStops" or
            "NRDetailStability" or "NRDisplayPedestal"=>(0,10000,4u),
            _=>(v,v,3u)
        };
        return new(k,v,min,max,kind,false);
    }
}

internal sealed unsafe partial class FrameGeneration
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NrEntry {
        public fixed byte Name[96];
        public float Low,High,Value;
        public uint Kind;
    }
    private nint NrExport(string name){
        if(disposed)throw new ObjectDisposedException(nameof(FrameGeneration));
        if(module==0)Load();
        if(!NativeLibrary.TryGetExport(module,name,out var entry))throw new IOException("请更新原生桥并重启游戏");
        return entry;
    }

    internal List<NrSetting> NrRead(nint provider,nint reshade,string ini){
        var result=new List<NrSetting>();
        lock(gate){
            var read=(delegate* unmanaged<nint,NrEntry*,uint,int,int>)NrExport("nrControls");
            NrEntry* rows=stackalloc NrEntry[256];
            int count=read(provider,rows,256,0);
            for(int i=0;i<count;i++){
                var r=rows+i;
                result.Add(new(Marshal.PtrToStringUTF8((nint)r->Name)!,r->Value,r->Low,r->High,r->Kind,true));
            }
        }
        if(reshade==0||!File.Exists(ini))return result;
        var keys=new HashSet<string>(result.Select(x=>x.Key),StringComparer.Ordinal);
        bool section=false;
        foreach(var raw in File.ReadLines(ini)){
            string line=raw.Trim();
            if(line.StartsWith('[')){section=line=="[RenoDX.DLSS5]";continue;}
            if(!section||line.IndexOf('=')<=0)continue;
            string key=line[..line.IndexOf('=')].Trim();
            if(!(key.StartsWith("NR")||key=="NeuralUplift")||key.Length>95||!key.All(char.IsAsciiLetterOrDigit)||!keys.Add(key))continue;
            if(NrConfig(reshade,key,null,out float v))result.Add(NrSetting.Startup(key,v));
        }
        return result;
    }

    internal bool NrConfig(nint host,string key,string? value,out float current){
        lock(gate){
            var config=(delegate* unmanaged<nint,byte*,byte*,byte*,int>)NrExport("nrConfig");
            byte* output=stackalloc byte[64];
            current=0;
            fixed(byte* k=Encoding.ASCII.GetBytes(key+"\0"))
            fixed(byte* v=value==null?null:Encoding.ASCII.GetBytes(value+"\0")){
                if(config(host,k,v,output)==0)return false;
                output[63]=0;
                return float.TryParse(Marshal.PtrToStringUTF8((nint)output),NumberStyles.Float,CultureInfo.InvariantCulture,out current)&&float.IsFinite(current);
            }
        }
    }

    [DllImport("kernel32.dll",ExactSpelling=true)]
    private static extern uint GetModuleFileNameW(nint module,char* path,uint size);
    private nint verifiedNr;
    internal int NrMaster(nint provider,int desired,int key){
        lock(gate){
            if(provider==0||disposed)return -1;
            if(verifiedNr!=provider){
                char* path=stackalloc char[1024];
                uint length=GetModuleFileNameW(provider,path,1024);
                if(length is 0 or >=1024)return -1;
                using var file=File.OpenRead(new string(path,0,(int)length));
                if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file))!=
                    "79871879324053D49931A9F8C1865FCB83E8146DF4A56B146D7A8A14CC7E70FE")return -1;
                verifiedNr=provider;
            }
            var master=(delegate* unmanaged<nint,int,int,int>)NrExport("nrMaster");
            return master(provider,desired,key);
        }
    }

    internal bool NrApply(nint provider,nint host,NrSetting item){
        if(item.Key=="NeuralUplift")return false;
        if(!item.Valid||item.Kind==3)return false;
        if(item.Live){
            lock(gate){
                var write=(delegate* unmanaged<nint,NrEntry*,uint,int,int>)NrExport("nrControls");
                NrEntry entry=default;
                Encoding.UTF8.GetBytes(item.Key,new Span<byte>(entry.Name,95));
                entry.Value=item.Edit;
                if(write(provider,&entry,1,1)!=1||entry.Value!=item.Edit)return false;
            }
        }else if(!NrConfig(host,item.Key,null,out float before)||before!=item.Saved||
                 !NrConfig(host,item.Key,item.Edit.ToString("R",CultureInfo.InvariantCulture),out float after)||after!=item.Edit)return false;
        item.Saved=item.Edit;
        return true;
    }
}

public sealed partial class Plugin
{
    private List<NrSetting> nrSettings=[];
    private IGrouping<string,NrSetting>[] nrGroups=[];
    private nint nrReadProvider,nrHost;
    private string nrMessage="",nrFilter="";
    private NrResolution nrSample=new();
    private static readonly string NrDir=Path.GetDirectoryName(Environment.ProcessPath!)!;
    private void RefreshNr(){
        nrReadProvider=nrProvider;
        nrHost=NrModule(Path.Combine(NrDir,"dxgi.dll"));
        nrSettings=[];
        nrGroups=[];
        nrMessage="";nrSample=new();
        try{
            nrSettings=fg!.NrRead(nrProvider,nrHost,Path.Combine(NrDir,"ReShade.ini"));
            nrSettings.RemoveAll(x=>x.Key=="NeuralUplift");
            try{nrMasterState=fg.NrMaster(nrReadProvider,-1,0);}
            catch(Exception e){nrMasterState=-1;Write("NR · 实时开关不可用 "+e.Message);}
            nrNextToggle=Environment.TickCount64+500;
            Write($"NR · 实时开关读取 {nrMasterState}");
            nrGroups=nrSettings.OrderBy(x=>x.Label.Order).GroupBy(x=>x.Label.Group).ToArray();
            int live=nrSettings.Count(x=>x.Live);
            nrMessage=$"实时 {live} 项 · 重启 {nrSettings.Count(x=>!x.Live&&x.Kind!=3)} 项";
            if(live==0)nrMessage+=" · 实时接口不可用";
            if(!nrSettings.Any(x=>!x.Live))nrMessage+=" · 未读取到启动配置";
            ReadNrSample();
        }catch(Exception e){nrMessage+=" · "+e.Message;}
    }

    private bool NrDlssDirty=>nrRouted&&(mvScale!=(int)quality.MvScale||quality.Mode!=Modes[mode]||
        quality.Preset!=Presets[preset]||quality.LockResolution!=fixedScale||
        Math.Abs(quality.CustomScalePercent-scale)>.01f);

    private void DrawNrPage(FrameGeneration gen){
        if(standalone!=null){DrawStandalone(gen,standalone);return;}
        ImGui.TextColored(Mint,"DLSS NR  ·  神经渲染");
        ImGui.SameLine();
        ImGui.TextColored(Subtle,nrProfile switch{
            "fp16"=>"FP16 第三方未签名版","native"=>"原生版",_=>"本地配置"});
        ImGui.TextColored(nrInput&&nrRuntime!=0?Mint:Warn,nrRuntime==0?"等待推理库加载":
            !nrInput?"等待游戏 DLSS 输入":nrResumed?"已接续运行库  ·  已收到 DLSS 输入":"已收到 DLSS 输入");
        ImGui.SameLine();
        if(ImGui.SmallButton("重置历史"))dlss?.RequestHistoryReset("manual NR reset");
        DrawNrControls();
    }

    private long nrNextToggle;
    private int nrMasterState=-1;
    private void DrawNrMaster(){
        var key=nrSettings.Find(x=>x.Key=="NRToggleKey");
        int vk=(int)(key?.Saved??0);
        string hotkey=vk is >=112 and <=135?$"F{vk-111}":vk==0?"未绑定":$"键码 {vk}";
        try{
            long now=Environment.TickCount64;
            if(nrMasterState is not (-1 or -3)&&now>=nrNextToggle){
                nrNextToggle=now+500;
                nrMasterState=fg!.NrMaster(nrReadProvider,-1,0);
            }
            Row("DLSS NR");
            if(nrMasterState is 0 or 1){
                bool on=nrMasterState==1;
                if(Switch(on?"已开":"已关",ref on,"##nrMaster")){
                    nrMasterState=fg!.NrMaster(nrReadProvider,on?1:0,vk);
                    nrMessage=nrMasterState==(on?1:0)?(on?"已开启神经渲染":"已关闭神经渲染"):"切换未确认，请重新读取";
                    if(nrMasterState>=0)RouteNr(nrMasterState==1);
                    Write($"NR · {nrMessage} · 状态 {nrMasterState}");
                }
                if(ImGui.IsItemHovered())ImGui.SetTooltip("立即切换并由 RenoDX 保存，无需应用或重启。");
                ImGui.SameLine();
                ImGui.TextColored(Subtle,$"实时  ·  {hotkey}");
            }else ImGui.TextColored(Warn,nrMasterState==-2?"捕获期间暂不可用":$"请用快捷键切换 · {hotkey}");
        }catch(Exception e){nrMasterState=-1;nrMessage=e.Message;}
    }

    private void ReadNrSample(){
        try{nrSample=NrResolution.Read(Path.Combine(NrDir,"ReShade.log"));}
        catch(IOException){nrSample=new();}
        catch(UnauthorizedAccessException){nrSample=new();}
    }

    private bool DrawNrResolution(){
        var ratio=nrSettings.Find(x=>x.Key=="NRResolutionScale"&&x.Kind==0);
        var follow=nrSettings.Find(x=>x.Key=="NRFollowInputRes"&&x.Kind==2);
        if(ratio==null||follow==null){if(nrSample.Cost is float cost)ImGui.TextColored(Subtle,$"推理耗时 {cost:F2} 毫秒");return false;}
        var order=nrSettings.Find(x=>x.Key=="NRHookPoint");
        Section("神经渲染执行顺序");
        if(order!=null&&order.Kind!=3){
            ImGui.SetNextItemWidth(Em*14);
            if(ImGui.BeginCombo("##nrOrder",NrResolution.Name((int)order.Edit))){
                for(int i=0;i<=2&&i<=order.High;i++){
                    if(ImGui.Selectable(NrResolution.Name(i),order.Edit==i)&&!NrSetting.StageOrder(order,ratio,follow,i))
                        nrMessage="当前运行库不支持此执行顺序";
                    if(ImGui.IsItemHovered())ImGui.SetTooltip(i==2?"实验选项，可能同时处理界面。保留当前工作尺寸设置。":i==1?"将工作尺寸设为跟随 DLSS 输入，比例重置为 100%。":"恢复超分后处理，工作尺寸设为输出的 100%。");
                }
                ImGui.EndCombo();
            }
            ImGui.SameLine();
            ImGui.TextColored(order.Dirty?Warn:Subtle,order.Dirty?"待应用":order.Effect);
        }else ImGui.TextColored(Subtle,"运行库未提供可修改的执行顺序");
        var sample=nrSample;
        if(ImGui.SmallButton("刷新采样")){ReadNrSample();sample=nrSample;}
        ImGui.SameLine();
        ImGui.TextColored(Subtle,sample.Work==""?"尚无工作尺寸记录":
            $"{sample.Time}  记录 {sample.Work}"+(sample.Enabled==false?" · 已关闭":sample.Cost is float ms?$" · {ms:F2} 毫秒":""));
        if(sample.Order is int actual)
            ImGui.TextColored(order!=null&&actual!=order.Saved?Warn:Subtle,
                $"{sample.OrderTime}  运行库配置 · {NrResolution.Name(actual)}"+(sample.Enabled==false?" · 已关闭":""));
        else ImGui.TextColored(Subtle,"尚无执行顺序记录");
        ImGui.TextUnformatted("工作分辨率");
        if(sample.Input!="")ImGui.TextColored(Subtle,$"DLSS 输入 {sample.Input}  ·  输出 {sample.Output}");
        string selected=follow.Edit!=0?"跟随输入":$"{ratio.Edit*100:0.#}%";
        ImGui.SetNextItemWidth(Em*10);
        if(ImGui.BeginCombo("##nrWork",selected)){
            if(ImGui.Selectable("跟随输入",follow.Edit!=0)){follow.Edit=1;ratio.Edit=1;}
            foreach(int pct in NrResolution.Steps){
                if(ImGui.Selectable($"{pct}%",follow.Edit==0&&Math.Abs(ratio.Edit-pct/100f)<.0001f)){
                    follow.Edit=0;ratio.Edit=pct/100f;
                }
            }
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if(ImGui.SmallButton("性能预设 · 75% 单遍")){
            foreach(var x in nrSettings)if(x.Kind!=3)x.Edit=x.Key switch{
                "NRResolutionScale"=>.75f,"NRPasses"=>1,"NRFollowInputRes" or "NRGpuTimers" or "NRDiagnostics" or "NREditTrace"=>0,_=>x.Edit};
        }
        if(ImGui.IsItemHovered())ImGui.SetTooltip("同时关闭跟随输入、显卡计时和调试记录。可能损失画面细节。");
        bool changed=ratio.Dirty||follow.Dirty||order?.Dirty==true;
        ImGui.TextColored(changed?Warn:Subtle,
            (changed?"待应用  ·  ":"")+(ratio.Live&&follow.Live&&order?.Live!=false?"应用后刷新采样核对工作尺寸":"应用后重启游戏，再刷新采样核对工作尺寸"));
        return order!=null;
    }

    private void DrawNrControls(){
        if(nrReadProvider!=nrProvider)RefreshNr();
        DrawNrMaster();
        bool orderVisible=nrFilter.Length==0||"神经渲染执行顺序 接入位置 NRHookPoint 先 NR 再超分".Contains(nrFilter,StringComparison.OrdinalIgnoreCase);
        bool orderShown=orderVisible&&DrawNrResolution();
        ImGui.SetNextItemWidth(Space-Em*5);
        ImGui.InputTextWithHint("##nrFilter","搜索中文名称或参数原名",ref nrFilter,96);
        ImGui.SameLine();
        if(ImGui.Button("清空"))nrFilter="";
        bool found=orderShown;
        bool showDlss=nrRouted&&(nrFilter.Length==0||"DLSS 超分辨率 渲染模式 渲染比例 动态分辨率 锁定比例 预设 运动矢量尺度".Contains(nrFilter,StringComparison.OrdinalIgnoreCase));
        foreach(var group in nrGroups){
            bool heading=false;
            foreach(var x in group){
                if(x.Key=="NRHookPoint"&&orderShown)continue;
                if(nrFilter.Length!=0&&!x.Key.Contains(nrFilter,StringComparison.OrdinalIgnoreCase)&&
                    !x.Label.Name.Contains(nrFilter,StringComparison.OrdinalIgnoreCase)&&!group.Key.Contains(nrFilter,StringComparison.OrdinalIgnoreCase))continue;
                if(!heading){Section(group.Key);heading=found=true;}
                DrawNrRow(x);
            }
            if(group.Key=="神经渲染"&&showDlss){
                Section("DLSS 超分辨率");
                DrawDlssOptions(fg!,true);
                showDlss=false;
                found=true;
            }
        }
        if(showDlss){Section("DLSS 超分辨率");DrawDlssOptions(fg!,true);}
        else if(!found&&nrFilter.Length>0)ImGui.TextColored(Subtle,"没有匹配的配置项");
    }

    private static bool ValueSlider(string id,ref float v,float min,float max,string display,float width=-1){
        float space=width<0?Space:width;
        float field=Math.Max(Em*4.1f,ImGui.CalcTextSize(display).X+.3f*Em);
        ImGui.SetNextItemWidth(Math.Max(Em*2,space-field-.65f*Em));
        bool changed=ImGui.SliderFloat(id,ref v,min,max,"",ImGuiSliderFlags.AlwaysClamp);
        if(id=="##scale" && ImGui.IsItemHovered())ImGui.SetTooltip("拖动即切换到自定义。");
        ImGui.SameLine(0,.5f*Em);
        ImGui.TextUnformatted(display);
        return changed;
    }

    private static void DrawNrRow(NrSetting x,float? low=null,float? high=null){
        ImGui.PushID(x.Key);
        try{
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(x.Dirty?Mint:Subtle,x.Label.Name);
            if(ImGui.IsItemHovered())ImGui.SetTooltip($"{x.Key}  ·  已保存 {x.Saved:G6}"+
                (x.Kind>=4?"\n原始数值，取值表未公开。错误设置可能导致启动失败。":""));
            ImGui.SameLine(Em*11.8f);
            float width=Space-Em*3.6f;
            float right=ImGui.GetCursorPosX()+width+Em*.65f;
            if(x.Kind is not (2 or 3))ImGui.SetNextItemWidth(width);
            if(x.Kind==2){
                bool on=x.Edit!=0;
                if(Switch(on?"已开":"已关",ref on,"##toggle"))x.Edit=on?1:0;
            }else if(x.Kind==1){
                int v=(int)x.Edit;
                string format=x.Key.EndsWith("Key")&&v is >=112 and <=135?$"F{v-111}": "%d";
                ImGui.SetNextItemWidth(Math.Max(Em*2,width-Em*4.75f));
                if(ImGui.SliderInt("##choice",ref v,(int)x.Low,(int)x.High,"",ImGuiSliderFlags.AlwaysClamp))x.Edit=v;
                ImGui.SameLine(0,.5f*Em);
                ImGui.TextUnformatted(format.StartsWith('F')?$"F{v-111}":v.ToString());
            }else if(x.Kind==0){
                if(x.Key=="NRResolutionScale"){
                    float percent=x.Edit*100;
                    if(ValueSlider("##value",ref percent,x.Low*100,x.High*100,$"{percent:F1}%",width))x.Edit=percent/100;
                }else ValueSlider("##value",ref x.Edit,low??x.Low,high??x.High,$"{x.Edit:F3}",width);
            }else if(x.Kind>=4)ImGui.InputFloat("##raw",ref x.Edit,0,0,"%.5g");
            else ImGui.TextUnformatted(x.Saved.ToString("G"));
            ImGui.SameLine(right);
            ImGui.TextColored(!x.Valid||x.Kind>=4?Warn:x.Live?Mint:Subtle,!x.Valid?"无效":x.Effect);
            if(ImGui.IsItemHovered())ImGui.SetTooltip(x.Kind==3?"由运行库管理":x.Model?"应用后重新加载 SodiumXIV 生效":x.Live?"应用后即时生效":"应用后重启游戏生效");
        }finally{ImGui.PopID();}
    }

    private void DrawNrFooter(){
        ImGui.Separator();
        bool dirty=nrSettings.Exists(x=>x.Dirty)||NrDlssDirty||nrRouteDraft.HasValue;
        if(Primary("应用修改",6)&&dirty){
            try{
                if(nrSettings.Any(x=>x.Dirty&&!x.Valid))throw new IOException("请先修正无效数值");
                if(nrSettings.Any(x=>x.Dirty&&(x.Key is "NRResolutionScale" or "NRFollowInputRes" or "NRHookPoint"))){
                    foreach(var x in nrSettings)
                        if(!x.Live&&(x.Key is "NRResolutionScale" or "NRFollowInputRes" or "NRHookPoint")&&
                           (!fg!.NrConfig(nrHost,x.Key,null,out float value)||value!=x.Saved))
                            throw new IOException("执行顺序或工作分辨率已变更，请重新读取");
                }
                bool weights=standalone!=null && nrSettings.Exists(x=>x.Dirty&&x.Model);
                bool restart=nrSettings.Any(x=>x.Dirty&&!x.Live);
                if(standalone!=null && nrSettings.Exists(x=>x.Dirty) && !standalone.Settings(nrSettings,true))
                    throw new IOException("NR 正忙，请再次应用");
                if(standalone!=null && nrRouteDraft is {} route){
                    route.Enabled=(pendingNr??snapshot.Desired).Enabled;
                    pendingNr=route;
                    nrRouteDraft=null;
                    nextNrRead=0;
                }
                if(standalone==null)foreach(var x in nrSettings.Where(x=>x.Dirty))
                    if(!fg!.NrApply(nrReadProvider,nrHost,x))throw new IOException(x.Label.Name+" 写入失败，请重新读取");
                if(NrDlssDirty){applyQuality=applyNrDlss=true;qualityInfo="";}
                nrMessage=weights?"权重已提交，重新加载 SodiumXIV 后生效":restart?"已保存，标有「重启」的设置需重启游戏":"已应用修改";
            }catch(Exception e){nrMessage=e.Message;}
        }
        ImGui.SameLine();
        if(ImGui.Button("撤销编辑")){
            nrRouteDraft=null;
            editingScale=false;
            foreach(var x in nrSettings)x.Edit=x.Saved;
            if(nrRouted){
                mode=Math.Max(0,Array.IndexOf(Modes,quality.Mode));
                preset=Math.Max(0,Array.IndexOf(Presets,quality.Preset));
                mvScale=quality.MvScale==MotionVectorScale.RenderSize?1:0;
                scale=quality.CustomScalePercent;fixedScale=quality.LockResolution;
            }
            nrMessage="已撤销未应用的修改";
        }
        ImGui.SameLine();
        if(standalone!=null){
            if(ImGui.Button("恢复 NR 默认")){
                foreach(var x in nrSettings)x.Edit=x.Stock;
                var c=pendingNr??snapshot.Desired;
                c.Before=c.Follow=1;
                c.Scale=1;
                nrRouteDraft=c;
                editingScale=false;
                nrMessage="";
            }
            ImGui.SameLine();
            if(ImGui.Button("重置历史"))dlss?.RequestHistoryReset("SodiumNR");
            ImGui.TextColored(dirty?Warn:Subtle,dirty?"有修改待应用  "+nrMessage:nrMessage);
            return;
        }
        if(ImGui.Button("重新读取"))RefreshNr();
        if(ImGui.IsItemHovered())ImGui.SetTooltip("重新读取 NR 值和最近耗时，放弃 NR 草稿");
        ImGui.SameLine();
        if(ImGui.Button("还原初值"))foreach(var x in nrSettings)x.Edit=x.Original;
        if(ImGui.IsItemHovered())ImGui.SetTooltip("恢复到上次读取时的 NR 值，再点击应用修改");
        if(dirty){ImGui.TextColored(Warn,"待应用");ImGui.SameLine();}
        ImGui.TextColored(Subtle,nrMessage);
        if(ImGui.IsItemHovered())ImGui.SetTooltip(nrMessage);
    }
}
