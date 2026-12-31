using System.Reflection;
using System.IO.MemoryMappedFiles;
using System.Runtime.Loader;
using Dalamud.Bindings.ImGui;

namespace FramePerfect;

public sealed partial class Plugin
{
    private IDisposable? fullPanel;
    private Action<bool>? panelDraw;
    private Func<string>? capturePanel;
    private Action<string,bool>? loadPanel;
    private Action<bool>? tickPanelPreset;
    private Func<bool>? panelEnabled;
    private Action<bool>? setUserOnly;
    private bool externalPanel,legacyControls;
    private int mix=3;
    private MemoryMappedViewAccessor? master;
    private int lastMaster;
    private bool panelDrawn,panelVisible;
    private string panelFailure="";
    private Assembly? panelAssembly;
    private Task<Assembly>? panelPrepare;
    private long lastLightSequence;
    private volatile string lightBudget="";
    private void ReportLightBudget(string status){
        lightBudget=status;
        Write("Lightwarden · "+status);
    }
    private (float Ms,int Load) LightPerformanceSample(){
        if(fg is not {AdapterReady:true,InWorld:true} gen||pacing?.History is not {} history||
           !FrameGeneration.GameForeground())return (0,-1);
        var sequence=history.Sequence;
        var load=gpuLoad.Read(gen.AdapterLuid);
        if(sequence==lastLightSequence||load==null)return (0,-1);
        lastLightSequence=sequence;
        Span<float> samples=stackalloc float[256];
        int count=history.Read(samples,out var mean,out _);
        // A 1 s history at 4–5 FPS is still a useful sample.
        return count>=3&&count*mean>=500?(mean,load.Percent):(0,-1);
    }
    // Only for players who used the built-in controls and still have the files.
    private string LightBlocked=>lwSetup.BuiltIn&&!lwLoaded&&lightLook is {Managed:true}&&lwStatus is {Files:>0}?lwSetup.Unusable(lwStatus,lwVersion):"";
    private bool LightInstalled=>lwSetup.BuiltIn&&lwStatus is {Installed:true}&&!KeepLight;
    private const string PanelResource="SodiumLightPanel.dll";
    private static readonly bool HavePanel=typeof(Plugin).Assembly.GetManifestResourceInfo(PanelResource)!=null;

    private void OpenLighting(){
        visible=true;
        page=LightInstalled||LightBlocked!=""?3:2;
        lwExpand=page==2;
        Refresh();
    }
    private void HideLightingTab(){
        if(!panelVisible)return;
        panelVisible=false;
        panelDraw?.Invoke(false);
    }
    private void ReleaseLightingPanel(bool keepControl=false){
        lightBudget="";
        var instance=fullPanel;
        panelEnabled=null;
        setUserOnly=null;
        panelDraw=null;
        capturePanel=null;
        loadPanel=null;
        tickPanelPreset=null;
        fullPanel=null;
        panelVisible=false;
        if(panelPrepare is {IsCompleted:true})panelPrepare=null;
        try{
            if(master==null)return;
            if(keepControl){UpdateMaster();return;}
            try{LightMaster.Release(master,externalPanel,lastMaster,lwLoaded);}
            finally{
                master.Dispose();
                master=null;
                lastMaster=0;
                externalPanel=false;
            }
        }finally{instance?.Dispose();}
    }
    private void UpdateMaster(){
        if(master==null)return;
        bool active=LightEnabled&&panelEnabled?.Invoke()==true;
        lastMaster=LightMaster.Publish(master,externalPanel,active,mix,panelVisible,lastMaster);
    }

    private bool SharedHost=>lwStatus is {Mode:LightwardenSetup.Host.ReShade,Live:{External.Length:>0,Multiple:false,Limited:false}};
    private bool FullPanelAvailable=>HavePanel&&(lwStatus is {Mode:LightwardenSetup.Host.SodiumLight,Live.Route:1}
        ||(SharedHost&&!legacyControls));
    private Assembly PrepareLightingPanel(){
        var host=typeof(Plugin).Assembly;
        var assembly=panelAssembly;
        if(assembly==null){
            using var stream=host.GetManifestResourceStream(PanelResource)!;
            assembly=AssemblyLoadContext.GetLoadContext(host)!.LoadFromStream(stream);
        }
        if(shuttingDown==0){
            var prewarm=assembly.GetType("Lightwarden.Plugin",true)!.GetMethod("PrewarmPanel",BindingFlags.Static|BindingFlags.Public);
            prewarm?.Invoke(null,[pi,SigScanner]);
        }
        return assembly;
    }
    private void AttachLightingPanel(bool preparePreset=false){
        if(fullPanel!=null||panelFailure!=""||lwLoaded||!FullPanelAvailable)return;
        try{
            var shared=SharedHost;
            if(master==null){
                using var map=MemoryMappedFile.OpenExisting(@"Local\SodiumXIV.Light."+Environment.ProcessId,MemoryMappedFileRights.ReadWrite);
                master=map.CreateViewAccessor(0,0);
                if(master.ReadUInt32(0)!=0x584C5753||master.ReadInt32(52)!=(shared?0:1))
                    throw new InvalidDataException("请更新 SodiumLight 控制组件并重启游戏");
                if(shared&&(master.ReadUInt32(60)!=0x31475846||master.Capacity<352)){
                    master.Dispose();master=null;legacyControls=true;
                    return;
                }
                externalPanel=shared;
                master.Write(32,lightWindow);
                UpdateMaster();
            }
            if(!LightEnabled&&!preparePreset)return;
            if(panelAssembly==null){
                if(preparePreset){
                    var task=panelPrepare;
                    panelPrepare=null;
                    panelAssembly=task!=null?task.GetAwaiter().GetResult():PrepareLightingPanel();
                }else{
                    if(panelPrepare==null){
                        panelPrepare=Task.Run(PrepareLightingPanel);
                        return;
                    }
                    if(!panelPrepare.IsCompleted)return;
                    var task=panelPrepare;
                    panelPrepare=null;
                    panelAssembly=task.GetAwaiter().GetResult();
                }
            }
            var create=panelAssembly.GetType("Lightwarden.Plugin",true)!.GetMethod("CreatePanel",BindingFlags.Static|BindingFlags.Public)!;
            object?[] args=[pi,(Action)OpenLighting,null,null,(Func<(float,int)>)LightPerformanceSample,shared,null,
                (Action<string>)ReportLightBudget,(Func<(int,int)>)(()=>fg is {} gen?(gen.Relief,gen.LightingMemory):default),
                (Action)(()=>WarnLightFrames("已关闭内置 Lightwarden 补帧，请在 SodiumXIV 中设置补帧。"))];
            fullPanel=(IDisposable)create.Invoke(null,args)!;
            var type=fullPanel.GetType();
            capturePanel=type.GetMethod("CaptureGraphicsPreset")!.CreateDelegate<Func<string>>(fullPanel);
            loadPanel=type.GetMethod("LoadGraphicsPreset")!.CreateDelegate<Action<string,bool>>(fullPanel);
            tickPanelPreset=type.GetMethod("TickGraphicsPreset")!.CreateDelegate<Action<bool>>(fullPanel);
            panelDraw=(Action<bool>)args[2]!;
            panelEnabled=(Func<bool>)args[3]!;
            setUserOnly=(Action<bool>)args[6]!;
            setUserOnly(false);
            UpdateMaster();
            Write($"Lightwarden · 已接入独立中文控制面板 · 渲染组件 {lwStatus?.LocalVersion}");
        }catch(Exception e){
            ReleaseLightingPanel(keepControl:lastMaster!=0);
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
        if(!LightEnabled||panelEnabled==null)return;
        int selected=panelEnabled()?mix-1:1;
        if(Segments("reshadeMix",["仅 LW","仅用户滤镜","叠加"],ref selected)){
            if(selected==1)SetLightEnabled(false);
            else{
                mix=selected+1;
                setUserOnly?.Invoke(false);
            }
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
        if(lwLoaded){DrawLightLook(lwStatus);return;}
        if(LightBlocked is {Length:>0} blocked){
            ImGui.TextWrapped(blocked);
            if(ImGui.Button("管理光照组件")){page=2;lwExpand=true;Refresh();}
            return;
        }
        if(lightLook!=null){
            bool enabled=LightEnabled;
            if(Switch("启用 Lightwarden",ref enabled,"##lwMaster"))SetLightEnabled(enabled);
        }
        if(lightSaveError!="")ImGui.TextWrapped(lightSaveError);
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
        if(externalPanel)DrawEffectGroups();
        if(LightEnabled&&panelDraw!=null){
            panelDrawn=panelVisible=true;
            panelDraw(true);
            return;
        }
        if(panelFailure!="")ImGui.TextWrapped(panelFailure);
        else if(LightEnabled&&!FullPanelAvailable){
            if(legacyControls)ImGui.TextDisabled("兼容模式");
            DrawLightLook(lwStatus);
        }else if(LightEnabled)ImGui.TextWrapped(lightMessage.Length>0?lightMessage:"正在连接光照控制器…");
        if(ImGui.Button("管理光照组件")){page=2;lwExpand=true;Refresh();}
    }
}
