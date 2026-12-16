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
    internal bool Valid=>float.IsFinite(Edit)&&Edit>=Low&&Edit<=High&&(Kind is 0 or 4||Edit==MathF.Truncate(Edit));
    internal string Group=>Live?"实时 · "+(Key.StartsWith("NRLook")?"画面风格":Key.StartsWith("NRModel")?"模型参数":"强度与合成")
        :Kind==3?"只读 · 运行库与生命周期":Kind>=4?"重启 · 高级原始值":
        Key.StartsWith("NRPass")&&Key!="NRPasses"?"重启 · 多遍渲染":"重启 · 推理与输出";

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

    private bool NrConfig(nint host,string key,string? value,out float current){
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
            nrGroups=nrSettings.GroupBy(x=>x.Group).ToArray();
            int live=nrSettings.Count(x=>x.Live);
            nrMessage=$"实时 {live} 项 · 重启 {nrSettings.Count(x=>!x.Live&&x.Kind!=3)} 项";
            if(live==0)nrMessage+=" · 实时接口不可用";
            if(!nrSettings.Any(x=>!x.Live))nrMessage+=" · 未读取到启动配置";
            using var file=new FileStream(Path.Combine(NrDir,"ReShade.log"),FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            file.Position=Math.Max(0,file.Length-65536);
            using var reader=new StreamReader(file);
            while(reader.ReadLine() is { } line){
                int i=line.IndexOf("NR cost: gpu_ms=",StringComparison.Ordinal);
                if(i>=0)nrCost="最近日志样本 · "+line[..Math.Min(i,8)]+" · "+line[(i+9)..].Split('|')[0];
            }
        }catch(Exception e){nrMessage+=" · "+e.Message;}
    }

    private void DrawNrControls(){
        if(!ImGui.TreeNode("NR 参数与性能"))return;
        if(nrReadProvider!=nrProvider)RefreshNr();
        if(ImGui.SmallButton("重新读取并放弃编辑"))RefreshNr();
        ImGui.SameLine();
        if(ImGui.SmallButton("还原本次读取值"))foreach(var x in nrSettings)x.Edit=x.Original;
        ImGui.TextWrapped(nrMessage);
        if(nrCost.Length>0)ImGui.TextWrapped(nrCost);
        var toggle=nrSettings.Find(x=>x.Key=="NRToggleKey");
        if(toggle!=null)ImGui.TextUnformatted("配置的实时开关快捷键 · "+(toggle.Saved is >=112 and <=135?$"F{toggle.Saved-111}":$"VK {toggle.Saved}"));
        ImGui.TextWrapped("实时项应用后由 RenoDX 保存。重启项写入 ReShade 配置缓存，需重启游戏验证。降低工作分辨率可能损失细节。");
        bool profileAvailable=nrSettings.Exists(x=>x.Key=="NRResolutionScale"&&x.Kind==0)&&
            nrSettings.Exists(x=>x.Key=="NRPasses"&&x.Kind==1)&&nrSettings.Exists(x=>x.Key=="NRFollowInputRes"&&x.Kind==2);
        if(profileAvailable&&ImGui.SmallButton("性能预设 · 75% 单遍")){
            foreach(var x in nrSettings)if(x.Kind!=3)x.Edit=x.Key switch{
                "NRResolutionScale"=>.75f,"NRPasses"=>1,"NRFollowInputRes" or "NRGpuTimers" or "NRDiagnostics" or "NREditTrace"=>0,_=>x.Edit};
            nrMessage="已暂存性能预设，请检查改动后应用。";
        }
        if(profileAvailable)ImGui.SameLine();
        if(ImGui.SmallButton("应用 NR 修改")){
            try{
                int saved=0;
                if(nrSettings.Any(x=>x.Dirty&&!x.Valid))throw new IOException("存在超出范围的修改");
                foreach(var x in nrSettings.Where(x=>x.Dirty)){
                    if(!fg!.NrApply(nrReadProvider,nrHost,x))throw new IOException(x.Key+" 写入或回读失败，请重新读取");
                    saved++;
                }
                nrMessage=$"已回读确认 {saved} 项 · 重启项请在重启后复查";
            }catch(Exception e){nrMessage=e.Message;}
        }
        foreach(var x in nrSettings)if(x.Dirty)ImGui.TextUnformatted($"{x.Key}  {x.Saved:G5} → {x.Edit:G5}");
        ImGui.InputText("筛选参数",ref nrFilter,96);
        foreach(var group in nrGroups){
            bool filter=nrFilter.Length>0;
            if(!filter&&!ImGui.TreeNode(group.Key))continue;
            if(group.Key=="重启 · 高级原始值")
                ImGui.TextWrapped("这些参数没有公开有效取值表。只填已知可用的值，错误设置可能导致启动失败。模式编号须为整数。");
            foreach(var x in group){
                string label=x.Key switch {
                    "NeuralUplift"=>"启用 NR","NRResolutionScale"=>"工作分辨率比例","NRPasses"=>"推理遍数",
                    "NRFollowInputRes"=>"跟随输入分辨率","NRIntensity"=>"强度","NRPreset"=>"预设","NRStyle"=>"风格",
                    "NRGpuTimers"=>"GPU 计时","NRDiagnostics"=>"诊断","NRCostMeter"=>"耗时统计","NRToggleKey"=>"切换键",
                    "NRUICorrection"=>"界面修正","NRChainedHistory"=>"连续历史","NREnableUpscaling"=>"启用上采样",_=>""};
                if(filter&&!x.Key.Contains(nrFilter,StringComparison.OrdinalIgnoreCase)&&!label.Contains(nrFilter,StringComparison.OrdinalIgnoreCase))continue;
                ImGui.PushID(x.Key);
                ImGui.TextUnformatted((x.Dirty?"* ":"")+(filter?group.Key+" · ":"")+label+" "+x.Key);
                if(x.Kind==2){
                    bool on=x.Edit!=0;
                    if(ImGui.Checkbox("##enabled",ref on))x.Edit=on?1:0;
                }else if(x.Kind==1){
                    int v=(int)x.Edit;
                    if(ImGui.SliderInt("##choice",ref v,(int)x.Low,(int)x.High,"%d",ImGuiSliderFlags.AlwaysClamp))x.Edit=v;
                }else if(x.Kind==0)ImGui.SliderFloat("##value",ref x.Edit,x.Low,x.High,"%.4f",ImGuiSliderFlags.AlwaysClamp);
                else if(x.Kind>=4){
                    ImGui.InputFloat("##raw",ref x.Edit,0,0,"%.5g");
                    if(!x.Valid)ImGui.TextUnformatted("无效数值");
                }else ImGui.TextUnformatted(x.Saved.ToString("G"));
                ImGui.PopID();
            }
            if(!filter)ImGui.TreePop();
        }
        ImGui.TreePop();
    }
}
