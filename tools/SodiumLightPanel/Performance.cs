// SodiumXIV integration for Lightwarden. AGPL-3.0-or-later.
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Newtonsoft.Json;

namespace Lightwarden;

public sealed partial class Plugin
{
    private readonly LightBudget sodiumBudget=new();
    private Func<(float Ms,int Load)>? readPerformance;
    private bool PanelTiming=>PanelRequest!=null&&window.IsOpen&&LwOn&&!SweepRunning;
    private string performanceError="";
    private static readonly string[] PerformanceModes=["原生","均衡","性能","自适应"];
    private static readonly string[] BudgetNames=["原生","均衡","轻量","性能","优先帧率"];
    private static readonly string[] TimingNames=[
        "日光阴影","皮肤","环境光遮蔽与胶囊阴影","全局光照","场景反射","水面反射",
        "皮肤与树叶透光","发丝边缘","灯光阴影","镜头光晕","","环境光","水面镜像",
        "雨天湿润表面","水面涟漪","雾效"];
    private static string PerformanceFile=>Path.Combine(PanelDirectory,"performance.json");
    private sealed record Options(int Mode,int Target);

    private void InitPerformance(Func<(float Ms,int Load)> read){
        readPerformance=read;
        try{
            if(!File.Exists(PerformanceFile))return;
            var prefs=JsonConvert.DeserializeObject<Options>(File.ReadAllText(PerformanceFile));
            if(prefs!=null)sodiumBudget.Configure(prefs.Mode,prefs.Target,Environment.TickCount64);
        }catch(Exception ex){performanceError="性能设置读取失败，已使用原生模式 · "+ex.Message;}
    }
    private void SetPerformance(int mode,int target){
        sodiumBudget.Configure(mode,target,Environment.TickCount64);
        try{
            Directory.CreateDirectory(PanelDirectory);
            var path=PerformanceFile;
            var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                File.WriteAllText(temp,JsonConvert.SerializeObject(new Options(sodiumBudget.Mode,sodiumBudget.Target)));
                File.Move(temp,path,true);
            }finally{if(File.Exists(temp))File.Delete(temp);}
            performanceError="";
        }catch(Exception ex){performanceError="当前模式已生效，但未能保存 · "+ex.Message;}
    }
    private void UpdatePerformance(){
        if(readPerformance==null)return;
        var previous=sodiumBudget.Level;
        sodiumBudget.Update(Environment.TickCount64,LwOn&&state=="Gameplay"&&!fadeHeld&&!SweepRunning,
            window.IsOpen,readPerformance);
        if(sodiumBudget.Level!=previous)
            Log.Information($"SodiumLight · 自适应 {BudgetNames[previous]} → {BudgetNames[sodiumBudget.Level]} · {sodiumBudget.FrameMs:F1} ms · GPU {sodiumBudget.Load}%");
    }

    private void DrawPerformance(){
        var b=sodiumBudget;
        ImGui.BeginDisabled(SweepRunning);
        try{
            var width=(ImGui.GetContentRegionAvail().X-ImGui.GetStyle().ItemSpacing.X*3)/4;
            for(int i=0;i<PerformanceModes.Length;i++){
                if(i!=0)ImGui.SameLine();
                bool active=b.Mode==i;
                if(active)ImGui.PushStyleColor(ImGuiCol.Button,new Vector4(.09f,.41f,.36f,1));
                if(ImGui.Button(PerformanceModes[i]+"##sodiumLW"+i,new Vector2(Math.Max(1,width),0))&&!active)
                    SetPerformance(i,b.Target);
                if(active)ImGui.PopStyleColor();
            }
            if(b.Mode==LightBudget.Adaptive){
                ImGui.SetNextItemWidth(ImGui.GetFontSize()*5);
                if(ImGui.BeginCombo("目标原始帧率##lwRaw",b.Target.ToString())){
                    for(int fps=30;fps<=90;fps+=5)
                        if(ImGui.Selectable(fps+" FPS",fps==b.Target))SetPerformance(b.Mode,fps);
                    ImGui.EndCombo();
                }
                ImGui.SameLine();
                ImGui.TextDisabled("当前 · "+BudgetNames[b.Level]);
            }
        }finally{ImGui.EndDisabled();}
        ImGui.TextWrapped(b.Level switch{
            0=>"使用下方预设的原始画质。性能模式只限制实际渲染，不改预设。",
            1=>"半分辨率水面镜像，阴影贴图上限 2048，间接光降采样，角色上限 6 人。",
            2=>"保留屏幕内水面反射，停用水面镜像和流体雾，角色上限 5 人。",
            3=>"精简全局光照、反射和雾效，停用水面镜像，角色上限 3 人。",
            _=>"优先帧率，进一步停用场景反射和灯光间接照明，角色上限 2 人。"
        });
        if(b.Mode!=0)ImGui.TextDisabled("下方显示预设原值，切回原生可解除限制。");
        if(b.Sampling)ImGui.TextUnformatted($"原始帧率 {1000f/b.FrameMs:F0} FPS   {b.FrameMs:F1} ms   GPU {b.Load}%");
        else if(b.Mode==LightBudget.Adaptive)ImGui.TextDisabled("等待游戏前台的有效 GPU 和原帧数据");
        if(performanceError.Length>0)ImGui.TextWrapped(performanceError);
        if(ImGui.CollapsingHeader("各功能 GPU 耗时##lwSodiumTiming"))DrawPerformanceTimes();
        ImGui.Separator();
    }

    private void DrawPerformanceTimes(){
        var source=bridge;
        if(!LwOn||SweepRunning){ImGui.TextDisabled("光照已暂停或正在运行开销测试");return;}
        if(source==null||source.AddonStatus!=3||source.AddonMinor<61){ImGui.TextDisabled("等待兼容的光照渲染组件");return;}
        var flags=source.ProfStatus;
        if((flags&8)!=0){ImGui.TextDisabled("GPU 计时查询不可用");return;}
        float total=source.ProfTotal;
        if((flags&2)==0||total<0||!float.IsFinite(total)){ImGui.TextDisabled("正在采集 GPU 耗时…");return;}
        ImGui.TextUnformatted($"已测项目合计 {total:F2} ms / 帧");
        Span<(float Ms,int Index)> rows=stackalloc (float,int)[16];
        int n=0;
        for(int i=0;i<TimingNames.Length;i++){
            float ms=source.ProfMs(i);
            if(ms<0||!float.IsFinite(ms)||TimingNames[i].Length==0)continue;
            int j=n++;
            while(j>0&&rows[j-1].Ms<ms){rows[j]=rows[j-1];j--;}
            rows[j]=(ms,i);
        }
        foreach(var (ms,i) in rows[..n]){
            string lower=(flags&(1u<<(16+i)))!=0?"至少 ":"";
            ImGui.TextUnformatted($"{lower}{ms:F2} ms");
            ImGui.SameLine(10*ImGui.GetFontSize());
            ImGui.TextUnformatted(TimingNames[i]);
        }
        ImGui.TextWrapped("约 1 秒均值。日光阴影、皮肤和灯光阴影包含部分游戏开销，合计不代表净增耗时。");
        if((flags&4)!=0)ImGui.TextWrapped("上帧超过计时容量，部分开销未计入。");
    }
}
