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
    internal float Saved=value,Edit=value;
    internal bool Dirty=>Edit!=Saved;
    internal bool Valid=>float.IsFinite(Edit)&&Edit>=Low&&Edit<=High&&(Kind is 0 or 3 or 4||Edit==MathF.Truncate(Edit));
    internal readonly (string Group,string Name,int Order) Label=NrLabels.All.GetValueOrDefault(key,("其他参数","未识别参数",int.MaxValue));
    internal string Effect=>Kind==3?"只读":Live?"即时":"重启";
    internal static NrSetting Startup(string k,float v){
        (float min,float max,uint kind)=k switch {
            "NRResolutionScale"=>(.5f,1f,0u),
            "NRPasses"=>(1,4,1u),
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
            _ when k.StartsWith("NRPass") && k.EndsWith("Skin")=>(-1,1,0u),
            _ when k.StartsWith("NRPass") && !k.EndsWith("Style")=>(0,1,0u),
            // No published slider bounds. Keep unknown keys and lifetime controls read-only.
            "NRCodecMode" or "NRDepthMode" or "NRFeedMode" or "NRHookPoint" or "NRNormGovernor" or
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

    internal bool NrApply(nint provider,nint host,NrSetting item){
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
    private string nrMessage="",nrFilter="",nrCost="";
    private static readonly string NrDir=Path.GetDirectoryName(Environment.ProcessPath!)!;
    private void RefreshNr(){
        nrReadProvider=nrProvider;
        nrHost=NrModule(Path.Combine(NrDir,"dxgi.dll"));
        nrSettings=[];
        nrGroups=[];
        nrMessage=nrCost="";
        try{
            nrSettings=fg!.NrRead(nrProvider,nrHost,Path.Combine(NrDir,"ReShade.ini"));
            nrGroups=nrSettings.OrderBy(x=>x.Label.Order).GroupBy(x=>x.Label.Group).ToArray();
            int live=nrSettings.Count(x=>x.Live);
            nrMessage=$"实时 {live} 项 · 重启 {nrSettings.Count(x=>!x.Live&&x.Kind!=3)} 项";
            if(live==0)nrMessage+=" · 实时接口不可用";
            if(!nrSettings.Any(x=>!x.Live))nrMessage+=" · 未读取到启动配置";
            if(!File.Exists(Path.Combine(NrDir,"ReShade.log")))return;
            using var file=new FileStream(Path.Combine(NrDir,"ReShade.log"),FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            file.Position=Math.Max(0,file.Length-65536);
            using var reader=new StreamReader(file);
            while(reader.ReadLine() is { } line){
                int i=line.IndexOf("NR cost: gpu_ms=",StringComparison.Ordinal);
                if(i<0)continue;
                string ms=line[(i+16)..].Split(' ')[0];
                if(float.TryParse(ms,NumberStyles.Float,CultureInfo.InvariantCulture,out float cost))
                    nrCost=$"{line[..Math.Min(i,8)]} 采样  ·  推理耗时 {cost:F2} 毫秒";
            }
        }catch(Exception e){nrMessage+=" · "+e.Message;}
    }

    private bool NrDlssDirty=>nrRouted&&(mvScale!=(int)quality.MvScale||quality.Mode!=Modes[mode]||
        quality.Preset!=Presets[preset]||quality.LockResolution!=fixedScale||
        Math.Abs(quality.CustomScalePercent-scale)>.01f);

    private void DrawNrPage(FrameGeneration gen){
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
    private void DrawNrControls(){
        if(nrReadProvider!=nrProvider)RefreshNr();
        // F6 also updates the saved start preference. Never overwrite a user draft.
        if(nrHost!=0&&Environment.TickCount64>=nrNextToggle){
            nrNextToggle=Environment.TickCount64+1000;
            if(nrSettings.Find(x=>x.Key=="NeuralUplift") is {Dirty:false} start){
                try{
                    if(fg!.NrConfig(nrHost,start.Key,null,out float saved)&&saved is 0 or 1)
                        start.Saved=start.Edit=saved;
                }catch(Exception ex){nrMessage=ex.Message;}
            }
        }
        if(nrSettings.Find(x=>x.Key=="NRToggleKey") is {} key){
            string hotkey=key.Saved is >=112 and <=135?$"F{key.Saved-111}":$"键码 {key.Saved}";
            ImGui.TextColored(Subtle,$"游戏内即时切换  ·  {hotkey}    启动设置需重启");
        }
        if(nrCost.Length>0)ImGui.TextColored(Subtle,nrCost);
        ImGui.SetNextItemWidth(Space-Em*5);
        ImGui.InputTextWithHint("##nrFilter","搜索中文名称或参数原名",ref nrFilter,96);
        ImGui.SameLine();
        if(ImGui.Button("清空"))nrFilter="";
        if(nrFilter.Length==0&&nrSettings.Exists(x=>x.Key=="NRResolutionScale"&&x.Kind==0)&&
               nrSettings.Exists(x=>x.Key=="NRPasses"&&x.Kind==1)&&nrSettings.Exists(x=>x.Key=="NRFollowInputRes"&&x.Kind==2)){
            if(ImGui.SmallButton("性能预设 · 75% 单遍")){
                foreach(var x in nrSettings)if(x.Kind!=3)x.Edit=x.Key switch{
                    "NRResolutionScale"=>.75f,"NRPasses"=>1,"NRFollowInputRes" or "NRGpuTimers" or "NRDiagnostics" or "NREditTrace"=>0,_=>x.Edit};
                nrMessage="性能预设已暂存，应用并重启后生效";
            }
            if(ImGui.IsItemHovered())ImGui.SetTooltip("降低工作分辨率，关闭跟随输入、显卡计时和调试记录。可能损失画面细节。");
        }
        bool found=false;
        bool showDlss=nrRouted&&(nrFilter.Length==0||"DLSS 超分辨率 渲染模式 渲染比例 动态分辨率 锁定比例 预设 运动矢量尺度".Contains(nrFilter,StringComparison.OrdinalIgnoreCase));
        foreach(var group in nrGroups){
            bool heading=false;
            foreach(var x in group){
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

    private static void DrawNrRow(NrSetting x){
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
                if(ImGui.SliderInt("##choice",ref v,(int)x.Low,(int)x.High,format,ImGuiSliderFlags.AlwaysClamp))x.Edit=v;
            }else if(x.Kind==0){
                if(x.Key=="NRResolutionScale"){
                    float percent=x.Edit*100;
                    if(ImGui.SliderFloat("##value",ref percent,x.Low*100,x.High*100,"%.1f%%",ImGuiSliderFlags.AlwaysClamp))x.Edit=percent/100;
                }else ImGui.SliderFloat("##value",ref x.Edit,x.Low,x.High,"%.3f",ImGuiSliderFlags.AlwaysClamp);
            }else if(x.Kind>=4)ImGui.InputFloat("##raw",ref x.Edit,0,0,"%.5g");
            else ImGui.TextUnformatted(x.Saved.ToString("G"));
            ImGui.SameLine(right);
            ImGui.TextColored(!x.Valid||x.Kind>=4?Warn:x.Live?Mint:Subtle,!x.Valid?"无效":x.Effect);
            if(ImGui.IsItemHovered())ImGui.SetTooltip(x.Kind==3?"由运行库管理":x.Live?"应用后即时生效":"应用后重启游戏生效");
        }finally{ImGui.PopID();}
    }

    private void DrawNrFooter(){
        ImGui.Separator();
        bool dirty=nrSettings.Exists(x=>x.Dirty)||NrDlssDirty;
        if(Primary("应用修改",6)&&dirty){
            try{
                if(nrSettings.Any(x=>x.Dirty&&!x.Valid))throw new IOException("请先修正无效数值");
                bool restart=nrSettings.Any(x=>x.Dirty&&!x.Live);
                foreach(var x in nrSettings.Where(x=>x.Dirty))
                    if(!fg!.NrApply(nrReadProvider,nrHost,x))throw new IOException(x.Label.Name+" 写入失败，请重新读取");
                if(NrDlssDirty){applyQuality=applyNrDlss=true;qualityInfo="";}
                nrMessage=restart?"已保存，标有「重启」的设置需重启游戏":"已应用修改";
            }catch(Exception e){nrMessage=e.Message;}
        }
        ImGui.SameLine();
        if(ImGui.Button("撤销编辑")){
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
