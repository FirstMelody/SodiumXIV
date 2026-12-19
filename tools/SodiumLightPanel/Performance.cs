// SodiumXIV integration for Lightwarden. AGPL-3.0-or-later.
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Newtonsoft.Json;

namespace Lightwarden;

public sealed partial class Plugin
{
    private readonly LightBudget sodiumBudget=new();
    private Func<(float Ms,int Load)>? readPerformance;
    private Func<(int Load,int Memory)>? readRelief;
    private bool protectOriginal=true;
    private bool PanelTiming=>PanelRequest!=null&&window.IsOpen&&LwOn&&!SweepRunning;
    private string performanceError="";
    private static readonly string[] PerformanceModes=["原生","均衡","性能","自适应"];
    private static readonly string[] BudgetNames=["原生","均衡","轻量","性能","优先帧率"];
    private static readonly string[] TimingNames=[
        "日光阴影","皮肤","环境光遮蔽与胶囊阴影","全局光照","场景反射","水面反射",
        "皮肤与树叶透光","发丝边缘","灯光阴影","镜头光晕","","环境光","水面镜像",
        "雨天湿润表面","水面涟漪","雾效"];
    private static string PerformanceFile=>Path.Combine(PanelDirectory,"performance.json");
    private sealed record Options(int Mode,int Target,bool? ProtectOriginal=null);

    private Action<string>? reportPerformance;
    private string shadowInfo="";
    private long nextShadowRead;
    private (int,int,int,int,int,int,int,int) lastMaps;
    private bool lastManaged;
    private void ReportShadows(long now){
        if(reportPerformance==null||now<nextShadowRead)return;
        nextShadowRead=now+1000;
        bool managed=shadowMaps.Active&&shadowMaps.Installed;
        var maps=managed?shadowMaps.SizeFields():default;
        if(lastManaged==managed&&lastMaps==maps&&shadowInfo.Length!=0)return;
        lastManaged=managed;
        lastMaps=maps;
        shadowInfo=managed?$" · 阴影 日光 {maps.Item1}×{maps.Item2} 角色 {maps.Item5}×{maps.Item6} 场景 {maps.Item3}×{maps.Item4}":" · 阴影未接管";
        ReportPerformance();
    }
    private void ReportPerformance(){
        var b=sodiumBudget;
        var target=b.Mode==LightBudget.Adaptive?$" · 目标 {b.Target} FPS":"";
        var timing=b.Sampling?$" · 切换时 {b.FrameMs:F1} ms · GPU {b.Load}%":"";
        reportPerformance?.Invoke($"性能模式 {PerformanceModes[b.Mode]}{target} · 档位 {BudgetNames[b.Level]}{timing} · GPose {b.InPose}{shadowInfo}");
    }
    private void InitPerformance(Func<(float Ms,int Load)> read,Action<string> report,bool existing){
        readPerformance=read;
        reportPerformance=report;
        try{
            var prefs=File.Exists(PerformanceFile)?JsonConvert.DeserializeObject<Options>(File.ReadAllText(PerformanceFile)):null;
            protectOriginal=prefs?.ProtectOriginal??true;
            // Older installations may have used Original without ever opening
            // the performance selector. Keep that choice across upgrades.
            if(prefs==null&&!existing){SetPerformance(LightBudget.Adaptive,50);return;}
            sodiumBudget.Configure(prefs?.Mode??LightBudget.Original,prefs?.Target??50,Environment.TickCount64);
        }catch(Exception ex){performanceError="性能设置读取失败，已使用原生模式 · "+ex.Message;}
        ReportPerformance();
    }
    private void SetPerformance(int mode,int target){
        sodiumBudget.Configure(mode,target,Environment.TickCount64);
        ReportPerformance();
        try{
            Directory.CreateDirectory(PanelDirectory);
            var path=PerformanceFile;
            var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                File.WriteAllText(temp,JsonConvert.SerializeObject(new Options(sodiumBudget.Mode,sodiumBudget.Target,protectOriginal)));
                File.Move(temp,path,true);
            }finally{if(File.Exists(temp))File.Delete(temp);}
            performanceError="";
        }catch(Exception ex){performanceError="当前模式已生效，但未能保存 · "+ex.Message;}
    }
    private void UpdatePerformance(){
        long now=Environment.TickCount64;
        var previous=sodiumBudget.Level;
        bool pose=sodiumBudget.InPose;
        bool scene=sodiumBudget.Scene(state,now);
        if(readPerformance==null)return;
        bool active=LwOn&&scene&&!fadeHeld&&!SweepRunning;
        var pressure=readRelief?.Invoke()??default;
        sodiumBudget.Protect(active?pressure.Load:0,protectOriginal,pressure.Memory);
        sodiumBudget.Update(now,active,window.IsOpen,readPerformance);
        if(pose!=sodiumBudget.InPose){
            nextShadowRead=0;
            shadowInfo="";
        }
        if(pose!=sodiumBudget.InPose||sodiumBudget.Level!=previous)ReportPerformance();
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
            if(b.Mode==LightBudget.Original&&ImGui.Checkbox("允许过载时降低光照质量",ref protectOriginal))
                SetPerformance(b.Mode,b.Target);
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
        if(b.MemoryLimited)ImGui.TextDisabled("显存保护 · "+BudgetNames[b.Level]);
        else if(b.Mode!=LightBudget.Adaptive&&b.Relieved)ImGui.TextDisabled("过载保护 · "+BudgetNames[b.Level]);
        if(b.Sampling)ImGui.TextUnformatted($"原始帧率 {1000f/b.FrameMs:F0} FPS   {b.FrameMs:F1} ms   GPU {b.Load}%");
        else if(b.Mode==LightBudget.Adaptive)ImGui.TextDisabled("等待前台采样");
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
        ImGui.TextUnformatted($"场景采样合计 {total:F2} ms / 帧");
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
        if((flags&4)!=0)ImGui.TextWrapped("部分项目未计入");
    }
}
