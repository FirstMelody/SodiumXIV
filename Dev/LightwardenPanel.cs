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
        if(master!=null){
            master.Write(56,0);
            master.Dispose();
            master=null;
            lastMaster=0;
        }
        panelDraw=null;
        fullPanel=null;
        panelVisible=false;
        instance?.Dispose();
    }
    private void UpdateMaster(){
        if(master==null||panelEnabled==null)return;
        int state=panelEnabled()?1:2;
        if(lastMaster!=state){master.Write(56,state);lastMaster=state;}
    }

    // The full controller owns game hooks and its own preset. Do not use it
    // against an external ReShade instance or beside the original controller.
    private bool DedicatedPanel=>HavePanel&&lwStatus is {Mode:LightwardenSetup.Host.SodiumLight,Live.Route:1};
    private void AttachLightingPanel(){
        if(fullPanel!=null||panelFailure!=""||lwLoaded||!DedicatedPanel)return;
        try{
            var host=typeof(Plugin).Assembly;
            if(panelAssembly==null){
                using var stream=host.GetManifestResourceStream(PanelResource)!;
                panelAssembly=AssemblyLoadContext.GetLoadContext(host)!.LoadFromStream(stream);
            }
            var create=panelAssembly.GetType("Lightwarden.Plugin",true)!.GetMethod("CreatePanel",BindingFlags.Static|BindingFlags.Public)!;
            using var map=MemoryMappedFile.OpenExisting(@"Local\SodiumXIV.Light."+Environment.ProcessId,MemoryMappedFileRights.ReadWrite);
            master=map.CreateViewAccessor(0,64);
            if(master.ReadUInt32(0)!=0x584C5753||master.ReadInt32(52)!=1)
                throw new InvalidDataException("请更新 SodiumLight 控制组件并重启游戏");
            master.Write(32,lightWindow);
            object?[] args=[pi,(Action)OpenLighting,null,null,(Func<(float,int)>)LightPerformanceSample];
            fullPanel=(IDisposable)create.Invoke(null,args)!;
            panelDraw=(Action<bool>)args[2]!;
            panelEnabled=(Func<bool>)args[3]!;
            UpdateMaster();
            Write("Lightwarden · 已接入独立中文控制面板 1.208.4");
        }catch(Exception e){
            ReleaseLightingPanel();
            panelFailure="光照控制器未启动 · "+e.GetBaseException().Message;
            Write("Lightwarden · "+e);
        }
    }
    private void DrawLightingTab(){
        if(lwLoaded){DrawLightLook(lwStatus);return;}
        if(panelDraw!=null){
            panelDrawn=panelVisible=true;
            panelDraw(true);
            return;
        }
        if(panelFailure!="")ImGui.TextWrapped(panelFailure);
        else if(!DedicatedPanel){
            if(lwStatus?.Mode==LightwardenSetup.Host.ReShade)
                ImGui.TextWrapped("正在使用外部 ReShade。此处仅显示兼容控制，完整面板需使用 SodiumLight。");
            DrawLightLook(lwStatus);
        }else ImGui.TextWrapped(lightMessage.Length>0?lightMessage:"正在连接光照控制器…");
        if(ImGui.Button("管理光照组件")){page=2;lwExpand=true;Refresh();}
    }
}
