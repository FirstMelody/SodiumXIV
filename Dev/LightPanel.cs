using System.Diagnostics;
using System.Security.Cryptography;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;

namespace FramePerfect;

public sealed partial class Plugin
{
    private LightLook? lightLook;
    private LightLink? lightLink;
    private string lightPath="",lightMessage="",lightDetails="",lightSaveError="";
    private string lightClipboardMessage="";
    private Dictionary<string,float>? lightClipboardUndo;
    private bool lightChanged=true,lightVerified,lightUnloaded;
    private int lightCheckPlugins=1,lightSlot;
    private bool LightEnabled=>lightLook?.MasterEnabled==true;
    private long lightSaveAt,lightPoll,lightStatusAt,lightWindow;
    private Task<(bool Single,bool Valid,long Window)>? lightProbe;

    private void InitLightLook(string dir){
        if(!lwSetup.BuiltIn)return;
        lightPath=Path.Combine(dir,"LightLook.json");
        try{lightLook=LightLook.Load(lightPath);}
        catch(Exception e){lightSaveError="未读取内置光照配置，原文件已保留 · "+e.Message;}
    }
    private void SetLightEnabled(bool enabled){
        if(lightLook==null||LightEnabled==enabled)return;
        lightLook.MasterEnabled=enabled;
        EditLook();
        SaveLightLook();
        lightPoll=0;
        panelFailure="";
        Write($"Lightwarden · 内置总开关 {(enabled?"开启":"关闭")}");
    }
    private void EditLook(){
        lightLook!.Managed=true;
        lightSaveAt=Environment.TickCount64+450;
        lightChanged=true;
        if(lightLink==null)lightPoll=0;
    }
    private void SaveLightLook(){
        if(lightSaveAt==0)return;
        lightSaveAt=0;
        try{lightLook?.Save(lightPath);lightSaveError="";}
        catch(Exception e){lightSaveError="光照配置未保存 · "+e.Message;}
    }
    private void DisposeLightLook(){
        ReleaseLightingPanel();
        lightLink?.Dispose();
        lightLink=null;
        SaveLightLook();
    }
    private void StopLightLink(string message){
        ReleaseLightingPanel();
        lightLink?.Dispose();
        lightLink=null;
        lightDetails="";
        lightMessage=message;
    }

    private static (bool Single,bool Valid,long Window) ProbeLighting(string? expected,long currentWindow){
        int selfId=Environment.ProcessId;
        if(!LightProbe.IsSingleProcess("ffxiv_dx11.exe",selfId))return (false,false,0);
        var window=LightProbe.ResolveWindow(currentWindow,selfId);
        if(expected!=null){
            var path=Path.Combine(AppContextGameDir(),"Lightwarden.addon64");
            using var file=File.OpenRead(path);
            if(Convert.ToHexString(SHA256.HashData(file))!=expected)return (true,false,0);
        }
        return (true,true,window);
    }


    private unsafe void UpdateLightLook(){
        if(lightLook==null||shuttingDown!=0)return;
        try{
            var now=Environment.TickCount64;
            if(lightSaveAt!=0&&now>=lightSaveAt)SaveLightLook();
            if(Interlocked.Exchange(ref lightCheckPlugins,0)!=0){
                ReadLightwardenPlugin();
                lightPoll=0;
            }
            if(lwStatus==null||!LightInstalled||lwLoaded||(!FullPanelAvailable&&!LightEnabled&&!lightLook.Managed)){
                var blocked=LightBlocked;
                if(blocked!=""&&blocked!=lightMessage)Write("Lightwarden · "+blocked);
                StopLightLink(lwLoaded?"原版卫月插件正在控制，内置调节已暂停":blocked!=""?blocked:"内置调节已关闭");
                return;
            }
            if(LwBlock!=""){StopLightLink(LwBlock);return;}
            if(master!=null&&(!FullPanelAvailable||externalPanel!=SharedHost))ReleaseLightingPanel();
            if(!LightEnabled&&fullPanel!=null&&pendingPreset?.Desired.Light?.Enabled!=true)
                ReleaseLightingPanel(keepControl:true);
            tickPanelPreset?.Invoke(visible&&page==PresetPage);
            if(lightProbe is {IsCompleted:true} check){
                lightProbe=null;
                var (single,valid,window)=check.GetAwaiter().GetResult();
                if(!single){StopLightLink("多开时已暂停内置光照");return;}
                if(!valid){StopLightLink("渲染组件校验值已变化，内置控制已暂停");return;}
                if(window==0){StopLightLink("等待游戏窗口");return;}
                lightVerified=true;
                if(lightWindow!=window)StopLightLink("重新匹配游戏窗口");
                lightWindow=window;
                if(FullPanelAvailable){
                    lightLink?.Dispose();
                    lightLink=null;
                    AttachLightingPanel();
                }else if(lightLink==null&&!lwLoaded){
                    lightLink=LightLink.Open(window);
                    lightChanged=true;lightStatusAt=0;
                }
            }
            if(panelPrepare is {IsCompleted:true}&&fullPanel==null&&panelFailure==""&&LightEnabled&&FullPanelAvailable)
                AttachLightingPanel();
            if(now>=lightPoll){
                bool connected=lightWindow!=0&&(master!=null||lightLink!=null);
                lightPoll=now+LightProbe.PollIntervalMs(lightVerified,connected);
                ReadLightwardenPlugin();
                if(lwLoaded){StopLightLink("原版卫月插件已接管");return;}
                lightUnloaded=NrModule("Lightwarden.addon64")==0||NrModule(LightwardenSetup.Controller)==0;
                if(lightUnloaded){
                    lightVerified=false;
                    StopLightLink("光照组件尚未加载");
                    return;
                }
                if(lightProbe==null&&panelFailure==""){
                    var verify=lightVerified?null:lwStatus.RendererHash;
                    var hwnd=lightWindow;
                    lightProbe=Task.Run(()=>ProbeLighting(verify,hwnd));
                }
            }
            if(master!=null){UpdateMaster();return;}
            if(lightLink==null)return;
            if(!LightEnabled){
                lightLink.Suspend(lightLook,lightChanged);
                lightChanged=false;
                return;
            }
            var manager=FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CameraManager.Instance();
            var scene=manager==null?null:manager->CurrentCamera;
            var camera=scene==null?null:scene->RenderCamera;
            var mode=ClientState.IsGPosing?2:Condition[ConditionFlag.WatchingCutscene]||
                Condition[ConditionFlag.OccupiedInCutSceneEvent]||Condition[ConditionFlag.WatchingCutscene78]?1:0;
            lightLink.Tick(lightLook,lightChanged,camera==null?0:camera->FoV,camera==null?0:camera->AspectRatio,
                camera==null?0:camera->NearPlane,mode);
            lightChanged=false;
            if(now>=lightStatusAt){
                lightStatusAt=now+1000;
                var stage=lightLink.Post&255;
                int matched=lightLink.Matched;
                bool alive=lightLink.SceneAlive;
                var post=stage switch{1=>"UI 前",2=>"帧尾",3=>"REST 冲突",7=>"输出链冲突",_=>"等待 UI 识别"};
                lightDetails=$"后期参数 {matched}/{LightLook.Effects} · 场景连接 {alive} · {post}";
                lightMessage=matched==0?"未检测到特效，请检查路径和预设":
                    stage is 3 or 7?post:!alive?"等待场景连接":"内置光照运行中";
            }
        }catch(Exception e){
            StopLightLink(e is FileNotFoundException?"等待渲染组件建立通信":e.Message);
            lightPoll=Environment.TickCount64+2500;
        }
    }

    private void DrawLightLook(LightwardenSetup.Status? status){
        if(lwLoaded){
            ImGui.TextDisabled("原版 Lightwarden 已接管");
            if(ImGui.Button("在卫月中查看 Lightwarden"))pi.OpenPluginInstallerTo(searchText:"Lightwarden");
            return;
        }
        if(lightLook is not {} look)return;
        var pending=lwResult=="等待退出";
        var hint=lwRunning?lwProgress:lwError!=""?lwError:LwBlock!=""?LwBlock:
            status?.Guidance(pending,lightUnloaded)??"正在检测光照组件…";
        if(status is not {AddonHint.Length:>0}||LwBlock!=""){
            if(hint!="")ImGui.TextWrapped(hint);
            else if(LightEnabled)ImGui.TextWrapped(lightMessage);
        }
        if(!LightEnabled)return;
        if(lightLink==null)ImGui.TextDisabled("暂未生效");

        if(ImGui.Button("自然##lw")){look.Style(0);EditLook();}
        ImGui.SameLine();
        if(ImGui.Button("轻量##lw")){look.Style(1);EditLook();}
        ImGui.SameLine();
        if(ImGui.Button("人像##lw")){look.Style(2);EditLook();}
        ImGui.SameLine();
        if(ImGui.Button("导出配置##lwBasic")){
            try{ImGui.SetClipboardText(look.Export());lightClipboardMessage="已复制简版光照配置";}
            catch(Exception){lightClipboardMessage="导出失败";}
        }
        ImGui.SameLine();
        if(ImGui.Button("导入配置##lwBasic")){
            try{
                var old=look.Current;
                look.Import(ImGui.GetClipboardText()??"");
                lightClipboardUndo=old;
                EditLook();
                lightClipboardMessage="已导入简版光照配置";
            }catch(Exception){lightClipboardMessage="简版光照配置无效";}
        }
        if(lightClipboardUndo!=null){
            ImGui.SameLine();
            if(ImGui.Button("撤销导入##lwBasic")){
                look.Apply(lightClipboardUndo);
                lightClipboardUndo=null;
                lightClipboardMessage="";
                EditLook();
            }
        }
        if(lightClipboardMessage!="")ImGui.TextDisabled(lightClipboardMessage);
        ImGui.SetNextItemWidth(8*Em);
        if(ImGui.BeginCombo("##lwSlots",$"预设槽 {lightSlot+1}")){
            for(int i=0;i<3;i++)if(ImGui.Selectable($"预设槽 {i+1}"+(look.Slots[i]==null?"（空）":""),i==lightSlot))lightSlot=i;
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        if(ImGui.Button("保存当前预设##lw")){look.Slots[lightSlot]=new(look.Current);EditLook();}
        if(look.Slots[lightSlot] is {} saved){
            ImGui.SameLine();
            if(ImGui.Button("读取预设##lw")){look.Apply(saved);EditLook();}
        }
        foreach(var group in LightGroups){
            if(!ImGui.TreeNode(group.Key+"##lw"))continue;
            foreach(var key in group){
                ImGui.PushID(key.Key);
                var v=look.Current[key.Key];
                bool edit=false;
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(Subtle,key.Label);
                ImGui.SameLine(11.8f*Em);
                if(key.Kind=='T'){
                    bool on=v!=0;
                    edit=Switch(on?"已开":"已关",ref on,"##toggle");
                    v=on?1:0;
                }else if(key.Options is {} choices){
                    ImGui.SetNextItemWidth(Math.Max(4*Em,Space-Em));
                    if(ImGui.BeginCombo("##list",choices[(int)v])){
                        for(int i=0;i<choices.Length;i++)if(ImGui.Selectable(choices[i],i==(int)v)){v=i;edit=true;}
                        ImGui.EndCombo();
                    }
                }else edit=ValueSlider("##value",ref v,key.Min,key.Max,v.ToString("0.###"));
                if(edit){look.Set(key,v);EditLook();}
                ImGui.PopID();
            }
            ImGui.TreePop();
        }
        Section("渲染组件与兼容性");
    }
    private static readonly IGrouping<string,LightSetting>[] LightGroups=LightLook.All.GroupBy(x=>x.Group).ToArray();
}
