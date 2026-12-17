using System.Reflection;
using System.IO.MemoryMappedFiles;
using System.Runtime.Loader;
using Dalamud.Bindings.ImGui;

namespace FramePerfect;

public sealed partial class Plugin
{
    private IDisposable? fullPanel;
    private Action<bool>? panelDraw;
    private Func<bool>? panelEnabled;
    private Action<bool>? setUserOnly;
    private bool externalPanel,legacyControls;
    private int mix=3;
    private MemoryMappedViewAccessor? master;
    private int lastMaster;
    private bool panelDrawn,panelVisible;
    private string panelFailure="";
    private Assembly? panelAssembly;
    private long lastLightSequence;
    private (float Ms,int Load) LightPerformanceSample(){
        if(fg is not {AdapterReady:true,InWorld:true} gen||pacing?.History is not {} history||
           !FrameGeneration.GameForeground())return (0,-1);
        var sequence=history.Sequence;
        var load=gpuLoad.Read(gen.AdapterLuid);
        if(sequence==lastLightSequence||load==null)return (0,-1);
        lastLightSequence=sequence;
        Span<float> samples=stackalloc float[256];
        int count=history.Read(samples,out var mean,out _);
        return count>=6?(mean,load.Percent):(0,-1);
    }
    private bool LightInstalled=>lwSetup.BuiltIn&&lwStatus is {Installed:true};
    private const string PanelResource="SodiumLightPanel.dll";
    private static readonly bool HavePanel=typeof(Plugin).Assembly.GetManifestResourceInfo(PanelResource)!=null;

    private void OpenLighting(){
        visible=true;
        page=LightInstalled?3:2;
        lwExpand=page==2;
        Refresh();
    }
    private void HideLightingTab(){
        if(!panelVisible)return;
        panelVisible=false;
        panelDraw?.Invoke(false);
    }
    private void ReleaseLightingPanel(){
        var instance=fullPanel;
        panelEnabled=null;
        setUserOnly=null;
        if(master!=null){
            if(lastMaster!=0){
                if(externalPanel){
                    master.Write(320,0);
                    if(master.Capacity>=360&&master.ReadInt32(352)==1)master.Write(356,0);
                }else if(master.ReadInt32(56)==lastMaster){
                    // A zero restores the host's previous (often enabled) preset.
                    // Keep dedicated effects off until another panel takes over.
                    master.Write(56,lwLoaded?0:2);
                }
            }
            master.Dispose();
            master=null;
            lastMaster=0;
        }
        externalPanel=false;
        panelDraw=null;
        fullPanel=null;
        panelVisible=false;
        instance?.Dispose();
    }
    private void UpdateMaster(){
        if(master==null||panelEnabled==null)return;
        if(externalPanel){
            int flags=(panelEnabled()?mix:2)|(panelVisible?8:0);
            master.Write(344,Environment.TickCount64);
            if(lastMaster!=flags){master.Write(320,flags);lastMaster=flags;}
            return;
        }
        int state=panelEnabled()?1:2;
        if(lastMaster!=state){master.Write(56,state);lastMaster=state;}
    }

    private bool SharedHost=>lwStatus is {Mode:LightwardenSetup.Host.ReShade,Live:{External.Length:>0,Multiple:false,Limited:false}};
    private bool FullPanelAvailable=>HavePanel&&(lwStatus is {Mode:LightwardenSetup.Host.SodiumLight,Live.Route:1}
        ||(SharedHost&&!legacyControls));
    private void AttachLightingPanel(){
        if(fullPanel!=null||panelFailure!=""||lwLoaded||!FullPanelAvailable)return;
        try{
            var host=typeof(Plugin).Assembly;
            if(panelAssembly==null){
                using var stream=host.GetManifestResourceStream(PanelResource)!;
                panelAssembly=AssemblyLoadContext.GetLoadContext(host)!.LoadFromStream(stream);
            }
            var create=panelAssembly.GetType("Lightwarden.Plugin",true)!.GetMethod("CreatePanel",BindingFlags.Static|BindingFlags.Public)!;
            using var map=MemoryMappedFile.OpenExisting(@"Local\SodiumXIV.Light."+Environment.ProcessId,MemoryMappedFileRights.ReadWrite);
            master=map.CreateViewAccessor(0,0);
            var shared=SharedHost;
            if(master.ReadUInt32(0)!=0x584C5753||master.ReadInt32(52)!=(shared?0:1))
                throw new InvalidDataException("请更新 SodiumLight 控制组件并重启游戏");
            if(shared&&(master.ReadUInt32(60)!=0x31475846||master.Capacity<352)){
                master.Dispose();master=null;legacyControls=true;
                return;
            }
            externalPanel=shared;
            master.Write(32,lightWindow);
            object?[] args=[pi,(Action)OpenLighting,null,null,(Func<(float,int)>)LightPerformanceSample,shared,null];
            fullPanel=(IDisposable)create.Invoke(null,args)!;
            panelDraw=(Action<bool>)args[2]!;
            panelEnabled=(Func<bool>)args[3]!;
            setUserOnly=(Action<bool>)args[6]!;
            if(shared&&mix==2)setUserOnly(true);
            UpdateMaster();
            Write("Lightwarden · 已接入独立中文控制面板 1.208.4");
        }catch(Exception e){
            ReleaseLightingPanel();
            panelFailure="光照控制器未启动 · "+e.GetBaseException().Message;
            Write("Lightwarden · "+e);
        }
    }
    private void DrawEffectGroups(){
        if(master==null)return;
        if(master.Capacity>=360&&master.ReadInt32(352)==1){
            if(ImGui.Button("打开 ReShade 面板"))master.Write(356,1);
            if(master.ReadInt32(356)==-1){ImGui.SameLine();ImGui.TextDisabled("未能打开 ReShade 面板");}
        }
        int selected=panelEnabled?.Invoke()==true?mix-1:1;
        if(Segments("reshadeMix",["仅 LW","仅用户滤镜","叠加"],ref selected)){
            mix=selected+1;
            setUserOnly?.Invoke(mix==2);
        }
        long stamp=master.ReadInt64(336);
        if(stamp>0&&Environment.TickCount64-stamp is >=0 and <1500)
            ImGui.TextDisabled($"后期 GPU   LW {master.ReadSingle(328):F2} ms    用户滤镜 {master.ReadSingle(332):F2} ms");
        var overlaps=master.ReadInt32(324);
        if((overlaps&0x100)!=0&&selected!=1)ImGui.TextDisabled("请在 ReShade 中勾选 LW 后期");
        else if(selected==2&&overlaps!=0){
            ReadOnlySpan<string> names=["泛光","调色","锐化","景深","动态模糊","镜头光斑"];
            var list="";
            for(int i=0;i<names.Length;i++)if((overlaps&(1<<i))!=0)list+=" "+names[i];
            ImGui.TextColored(Warn,"可能重复 ·"+list);
        }
    }
    private void DrawLightingTab(){
        if(lwStatus is {NeedsHost:true} missing){
            ImGui.TextWrapped(missing.Guidance(lwResult=="等待退出",true));
            if(!lwRunning&&lwResult!="等待退出"&&ImGui.Button("补装 SodiumLight")){
                page=2;lwExpand=true;lwConfirm=missing.Mode;Refresh();
            }
            return;
        }
        if(lwStatus is {AddonHint.Length:>0}&&LwBlock==""){
            DrawAddonRepair();
            if(lwProgress.StartsWith("未完成"))ImGui.TextWrapped(lwProgress);
            if(lwResult.Contains("失败"))ImGui.TextWrapped(lwResult);
        }
        if(lwLoaded){DrawLightLook(lwStatus);return;}
        if(panelDraw!=null){
            panelDrawn=panelVisible=true;
            if(externalPanel)DrawEffectGroups();
            panelDraw(!externalPanel||mix!=2);
            return;
        }
        if(panelFailure!="")ImGui.TextWrapped(panelFailure);
        else if(!FullPanelAvailable){
            if(legacyControls)ImGui.TextDisabled("兼容模式 · 请更新控制组件");
            DrawLightLook(lwStatus);
        }else ImGui.TextWrapped(lightMessage.Length>0?lightMessage:"正在连接光照控制器…");
        if(ImGui.Button("管理光照组件")){page=2;lwExpand=true;Refresh();}
    }
}
