using System.IO.MemoryMappedFiles;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiNotification;

namespace FramePerfect;

public sealed partial class Plugin
{
    private LightwardenSetup lwSetup;
    private volatile LightwardenSetup.Status? lwStatus;
    private volatile string lwError="",lwProgress="",lwResult="";
    private volatile bool lwRunning,lwLoaded;
    private bool controllerChecked;
    private volatile string controllerUpdate="";
    private volatile bool controllerNotice;
    private LightwardenSetup.Host? lwConfirm;
    private bool lwExpand;
    private volatile LightwardenSetup.Management? lwManagement;
    private string? lwAction;
    private LightwardenSetup.Status? lwUpgrade;
    private string? lwVersion;
    private readonly LightFrameProbe lightFrames=new();
    private bool lwCanGenerate;
    private void CheckLightFrames(){
        if(shuttingDown!=0)return;
        try{
            if(Interlocked.Exchange(ref lightCheckPlugins,0)!=0){
                ReadLightwardenPlugin();
                lightPoll=0;
            }
            if(fg==null)return;
            bool active=false;
            if(lwLoaded&&lwCanGenerate)
                active=lightFrames.Poll(Environment.TickCount64,static ()=>LightProbe.IsSingleProcess("ffxiv_dx11.exe",Environment.ProcessId))&&
                    NrModule("Lightwarden.addon64")!=0;
            if(fg.SetLightFrames(active,quality))
                WarnLightFrames("检测到 Lightwarden 补帧，已关闭 SodiumXIV 补帧。关闭前者后可重新开启。");
        }catch(Exception ex){Write("Lightwarden 补帧检测 · "+ex.Message);}
    }
    private void WarnLightFrames(string message){
        Write(message);
        try{
            Notifications.AddNotification(new Notification{
                Title="SodiumXIV · 补帧",Content=message,Type=NotificationType.Warning,
                InitialDuration=TimeSpan.FromSeconds(10)
            });
        }catch(Exception ex){Write("补帧通知失败 · "+ex.Message);}
    }
    private void ReadLightwardenPlugin(){
        var installed=pi.InstalledPlugins.Where(p=>p.InternalName=="Lightwarden").OrderByDescending(p=>p.IsLoaded).FirstOrDefault();
        lwVersion=installed?.Version?.ToString();
        lwCanGenerate=installed?.Version?.Major>=2;
        lwLoaded=installed?.IsLoaded==true;
        if(!lwLoaded||!lwCanGenerate)lightFrames.Detach();
    }
    private string lwLive="",lwConflict="";
    private bool KeepLight=>lwStatus?.Newer==true||lwVersion!=null&&RuntimeCatalog.Newer(lwVersion,lwSetup.Version);
    private string LwBlock=>!KeepLight&&RuntimeCatalog.Older(lwVersion,lwSetup.Version)
        ?$"卫月端 Lightwarden {lwVersion} · 请更新至 {lwSetup.Version} 或卸载独立插件":lwStatus?.Block??"";
    private static string LiveOwnership(){
        try{
            using var map=MemoryMappedFile.OpenExisting(@"Local\Lightwarden.Atmos.v1",MemoryMappedFileRights.Read);
            using var v=map.CreateViewAccessor(0,768,MemoryMappedFileAccess.Read);
            // Lightwarden Atmos v1 camera readback, published under a sequence counter.
            if(v.ReadUInt32(0)!=0x5441574C||v.ReadUInt32(4)!=1||v.ReadUInt32(516)!=1)return "";
            var seq=v.ReadUInt32(640);
            if((seq&1)!=0)return "";
            Thread.MemoryBarrier();
            uint dlss=v.ReadUInt32(740),hdr=v.ReadUInt32(756),fsr=v.ReadUInt32(764);
            Thread.MemoryBarrier();
            if(seq!=v.ReadUInt32(640))return "";
            if((dlss&1)!=0||(fsr&(1u<<16))!=0)return "Lightwarden 已接管超分，请选「游戏默认」并重启游戏";
            if((hdr&2)!=0)return "Lightwarden 使用 10 位输出，可在补帧页核对";
        }catch(IOException){}catch(UnauthorizedAccessException){}catch(ArgumentException){}
        return "";
    }
    private long lwNext;
    private string LwReport()=>$"Lightwarden · 内置总开关 {LightEnabled} · 面板 {fullPanel!=null} · 兼容控制 {lightLink!=null} · {lwStatus} · 渲染组件 {(lwStatus?.LocalVersion is {Length:>0} local?local:"版本未知")} · 支持 {lwSetup.Version} · {lightMessage} {lightDetails} · 卫月端 {lwVersion??"未检测到"} · {LwBlock} {lwStatus?.Invalid} {lwStatus?.AddonHint} {lwStatus?.Warning} {lwError} {lwLive} {lwConflict} {lwResult} · ReShade 帧中特效底图刷新 {fg?.MidframeCopies??0} {lightBudget}";

    private void ScanLightwarden(){
        try{
            lwResult=lwSetup.LastResult();
            var status=lwSetup.Inspect();
            lwManagement=lwSetup.ManagementState(status);
            lwStatus=status;
            lwError="";
        }
        catch(Exception ex){lwStatus=null;lwError=ex.Message;}
    }

    // Updating or reloading the plugin does not replace a loaded add-on.
    private void ShowControllerNotice(){
        if(!controllerNotice)return;
        controllerNotice=false;
        Notifications.AddNotification(new Notification{
            Title="SodiumXIV",Content=controllerUpdate,
            Type=NotificationType.Warning,InitialDuration=TimeSpan.FromSeconds(15)
        });
    }

    private void ScheduleControllerUpdate(){
        if(controllerChecked||lwRunning||shuttingDown!=0||lwResult=="等待退出"||
           lwStatus is not {CanUpdateController:true}||KeepLight||LwBlock!=""||lwAction!=null||lwConfirm!=null)return;
        controllerChecked=true;
        var setup=lwSetup;
        lwRunning=true;
        _=Task.Run(()=>{
            try{
                if(setup.StageController(QueueReShadeSetup)){
                    controllerUpdate="光照控制组件待更新，请重启游戏";
                    Write(controllerUpdate);
                    controllerNotice=true;
                }
            }catch(Exception e){
                controllerUpdate="控制组件自动更新失败";
                Write(controllerUpdate+" · "+e.Message);
            }finally{lwRunning=false;}
        });
    }

    // Read-only status, sampled while viewing diagnostics. The upstream mapping
    // is session-wide, so it must never drive routing or change game settings.
    private string LightwardenLive(){
        lwConflict="";
        bool own=lwStatus?.Mode==LightwardenSetup.Host.SodiumLight;
        if(lwStatus?.NeedsHost==true)return "未检测到特效宿主 · 可补装 SodiumLight";
        if(own&&NrModule("Lightwarden.addon64")==0)return "SodiumLight 渲染组件未加载";
        if(!lwLoaded&&lwSetup.BuiltIn){
            if(lightLink!=null){lwConflict=LiveOwnership();return "内置光照";}
            if(NrModule("Lightwarden.addon64")==0)return "等待原版渲染组件加载";
            return NrModule(LightwardenSetup.Controller)==0?"未加载内置控制组件":"内置控制已就绪";
        }
        if(!lwLoaded)return NrModule("Lightwarden.addon64")==0?"卫月插件未加载":"渲染组件已加载，请在卫月中启用 Lightwarden";
        if(NrModule("Lightwarden.addon64")==0)return "卫月插件已加载，渲染组件未加载，请检查 ReShade 并重启游戏";
        try{
            using var file=MemoryMappedFile.OpenExisting(@"Local\FFXIVDofBridge.v1",MemoryMappedFileRights.Read);
            using var view=file.CreateViewAccessor(0,4096,MemoryMappedFileAccess.Read);
            const int settings=256;
            if(view.ReadUInt32(0)!=0x42464F44||view.ReadUInt32(4)!=3||
               view.ReadUInt32(settings)!=0x4853574C||view.ReadUInt32(settings+4)!=65)
                return "已加载，状态协议不匹配";
            var now=Environment.TickCount64;
            if(now-view.ReadInt64(48) is <0 or >1500||now-view.ReadInt64(40) is <0 or >1500)
                return "已加载，正在等待新画面";
            lwConflict=LiveOwnership();
            uint state=view.ReadUInt32(settings+3748);
            var target=view.ReadUInt32(settings+3756);
            return (state&255) switch{
                1=>$"UI 前特效 · {target&65535}×{target>>16}"+((state&1024)!=0?" · 位于伽马校正前":""),
                2=>"本帧无游戏 UI，特效在帧尾执行",
                3=>"REST 冲突，请停用后重启",
                4=>"尚未找到游戏窗口的特效宿主",
                5 or 6=>"UI 绘制目标或上下文不匹配",
                7=>"特效在补帧输出链运行，请检查重复加载的特效宿主",
                8=>"请将游戏伽马设为 50 并关闭滤色器",
                _=>"尚未检测到 UI 前特效，请在 /lightwarden 中开启"
            };
        }catch(Exception){return "已加载，状态暂不可用";}
    }

    private static void QueueReShadeSetup(string game,string backup,string action)=>QueueReShadeSetup(game,backup,action,null);
    private static void QueueReShadeSetup(string game,string backup,string action,string? newHash){
        using var resource=typeof(Plugin).Assembly.GetManifestResourceStream("SodiumReShadeSetup.exe")
            ??throw new IOException("找不到 ReShade 配置助手");
        Directory.CreateDirectory(backup);
        var exe=Path.Combine(backup,"SodiumReShadeSetup.exe");
        using(var file=new FileStream(exe,FileMode.CreateNew,FileAccess.Write,FileShare.None))resource.CopyTo(file);
        using var current=System.Diagnostics.Process.GetCurrentProcess();
        var start=new System.Diagnostics.ProcessStartInfo(exe){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,WorkingDirectory=backup,
            ArgumentList={current.Id.ToString(),current.StartTime.ToUniversalTime().Ticks.ToString(),game,backup}
        };
        if(action!="configure")start.ArgumentList.Add(action);
        if(newHash!=null)start.ArgumentList.Add(newHash);
        using var helper=System.Diagnostics.Process.Start(start)??throw new IOException("无法启动配置助手");
        var ready=helper.StandardOutput.ReadLineAsync();
        if(!ready.Wait(TimeSpan.FromSeconds(10))||ready.Result!="ready"){
            if(!helper.HasExited)helper.Kill();
            throw new IOException("配置助手未就绪，请检查配置备份目录");
        }
    }

    private void StartLightwarden(){
        if(lwRunning||shuttingDown!=0)return;
        ReadLightwardenPlugin();
        if(KeepLight||catalogCheck!=null||LwBlock!=""||lwConfirm is not {} approved||lwStatus?.Mode!=approved)return;
        var known=lwVersion!=null;
        var token=reportCancel.Token;
        lwConfirm=null;
        lwProgress="正在检查安装目录…";
        lwRunning=true;
        _=Task.Run(async ()=>{
            try{
                using var http=DllUpdater.CreateClient();
                http.DefaultRequestHeaders.Accept.Clear();
                await lwSetup.Install(http,known,()=>lwLoaded,s=>lwProgress=s,
                    (game,backup)=>QueueReShadeSetup(game,backup,approved==LightwardenSetup.Host.ReShade?"configure":"sodium"),token,approved);
                lwProgress=lwSetup.BuiltIn?"":"已就绪，请完整退出并重启游戏。";
            }catch(OperationCanceledException){lwProgress="下载取消或超时，请重试。";}
            catch(Exception e){lwProgress="未完成 · "+e.Message;}
            finally{scanRequested=true;lwRunning=false;}
        });
    }

    private void DrawAddonRepair(){
        if(lwStatus is not {AddonHint.Length:>0} status||LwBlock!="")return;
        if(lwResult=="等待退出"){ImGui.TextColored(Warn,"退出游戏后修复 · 请重启游戏");return;}
        ImGui.TextWrapped(status.AddonHint);
        if(lwRunning||!status.CanRepairAddons)return;
        if(ImGui.Button("一键修复附加组件")){
            lwRunning=true;
            lwProgress="";
            lwConfirm=null;
            _=Task.Run(()=>{
                try{
                    lwSetup.Manage("addons",QueueReShadeSetup);
                    lwResult="等待退出";
                }catch(Exception ex){lwProgress="未完成 · "+ex.Message;}
                finally{scanRequested=true;lwRunning=false;}
            });
        }
        ImGui.SameLine();
        ImGui.TextDisabled("需重启游戏");
    }

    private void DrawManagement(){
        if(lwManagement is not {} m)return;
        var status=lwStatus;
        bool upgrade=!KeepLight&&status?.Upgrade!=null&&LwBlock==""&&lwError=="";
        bool versionChange=status?.VersionUpgrade==true;
        if(m.Registered)ImGui.TextDisabled($"托管 {m.Created} · 复用 {m.Borrowed}"+
            (m.Restorable>0?$" · 可还原 {m.Restorable}":"")+(m.Paused?" · RenoDX 已停用":""));
        if(m.Drift!="")ImGui.TextColored(Warn,m.Drift);
        if(lwRunning)return;
        if(lwResult=="等待退出"){ImGui.TextColored(Warn,"等待退出 · 请重启游戏");return;}
        if(controllerUpdate!="")ImGui.TextColored(Warn,controllerUpdate);
        if(!KeepLight&&status is {Invalid.Length:>0} st)
            ImGui.TextColored(Warn,st.Invalid=="ReShade.fxh"?"ReShade.fxh 与默认不同":
                "校验不符 · "+Path.GetFileName(st.Invalid));
        if(lwResult is "Lightwarden 升级完成" or "Lightwarden 组件已更新"&&status?.Installed==true)ImGui.TextDisabled(lwResult);
        if(lwResult.StartsWith("已解除管理")||lwResult.StartsWith("RenoDX"))ImGui.TextDisabled(lwResult);
        void Button(string key,string text){
            if(ImGui.Button(text))lwAction=key;
        }
        if(upgrade&&ImGui.Button(versionChange?"备份并升级 Lightwarden":status!.HostUpgrade?"备份并更新特效宿主":"备份并修复光照组件")){
            lwUpgrade=status;
            lwAction="upgrade";
        }
        if(!KeepLight&&!upgrade&&(m.HasReShade||m.Reno||status is {Files:>0}))Button("adopt",m.Registered?"登记新增组件":"接管已有组件");
        if(!KeepLight&&m.HasReShade&&status is {Mode:LightwardenSetup.Host.ReShade,Configured:false,Block:"",AddonHint:"",Invalid:""})
            Button("configure","配置 ReShade");
        if(!KeepLight&&m.Repairable!="")Button("repair","备份并修复资源");
        if(!KeepLight&&m.Legacy)Button("legacy","迁移旧版 SodiumLight");
        if(m.Paused&&lwStatus is {Files:0})Button("resume","恢复 RenoDX");
        else if(m.Reno)Button("pause","停用 RenoDX");
        if(m.Registered)Button("remove",m.Restorable>0?"卸载并还原旧版":m.Created>0?"卸载并解除管理":"解除管理");
        if(lwAction is not {} action)return;
        if(KeepLight&&action is ("adopt" or "upgrade" or "repair" or "legacy" or "configure")){lwAction=null;return;}
        var approved=lwUpgrade;
        if(action=="upgrade"){
            if(!upgrade||approved?.Upgrade is not {} plan||status?.Upgrade is not {} current||
                (!ReferenceEquals(current,plan)&&current.Plan!=plan.Plan)||
                status.Mode!=approved.Mode||approved.AddonHint!=status.AddonHint){
                lwAction=null;
                lwProgress="组件已变化，请重新确认";
                return;
            }
            void ShowFiles(string label,string[] files){
                if(files.Length==0)return;
                if(files.Length<=3)ImGui.TextWrapped(label+" · "+string.Join("、",files.Select(Path.GetFileName)));
                else if(ImGui.TreeNode($"{label} · {files.Length} 个文件")){
                    foreach(var file in files)ImGui.TextUnformatted(Path.GetFileName(file));
                    ImGui.TreePop();
                }
            }
            ShowFiles("备份并替换",plan.Replacements);
            if(approved.Mode==LightwardenSetup.Host.OfferSodiumLight)ImGui.TextColored(Warn,"将安装 SodiumLight · 新增 dxgi.dll");
            ShowFiles("补齐",plan.Additions);
            if(approved.AddonHint!="")ImGui.TextWrapped(approved.AddonHint);
        }
        ImGui.TextColored(Warn,action switch{
            "upgrade"=>versionChange?"退出后升级至 "+lwSetup.Version+"（需重启）":status!.HostUpgrade?"退出后更新特效宿主（需重启）":"退出后修复上述文件（需重启）",
            "repair"=>"备份并替换 "+Path.GetFileName(m.Repairable),
            "configure"=>"退出后配置 ReShade",
            "adopt"=>"登记现有组件，保留原文件",
            "legacy"=>"纳入卸载管理",
            "pause"=>"退出后停用 RenoDX",
            "resume"=>"退出后恢复 RenoDX",
            "remove" when m.Restorable>0=>"退出后还原旧版"+(m.Paused?" · 恢复 RenoDX":""),
            _=>m.Paused?"退出后卸载并恢复 RenoDX":"退出后卸载，保留自有文件"
        });
        if(ImGui.Button("确认##manageLight")){
            lwAction=null;
            lwConfirm=null;
            lwRunning=true;
            lwProgress="";
            var cancellation=reportCancel.Token;
            _=Task.Run(async ()=>{
                try{
                    if(action=="upgrade"){
                        using var http=DllUpdater.CreateClient();
                        http.DefaultRequestHeaders.Accept.Clear();
                        await lwSetup.StageUpgrade(approved!,http,s=>lwProgress=s,QueueReShadeSetup,cancellation);
                        lwProgress="";
                        lwResult="等待退出";
                        return;
                    }
                    if(action=="repair"){
                        using var http=DllUpdater.CreateClient();
                        http.DefaultRequestHeaders.Accept.Clear();
                        await lwSetup.RepairAsset(m.Repairable,http,cancellation);
                        lwProgress="已修复 · 请重启游戏";
                        return;
                    }
                    lwSetup.Manage(action,QueueReShadeSetup);
                    if(action is "adopt" or "legacy")lwProgress="已登记";
                    else lwResult="等待退出";
                }catch(Exception ex){lwProgress="未完成 · "+ex.Message;}
                finally{scanRequested=true;lwRunning=false;}
            });
        }
        ImGui.SameLine();
        if(ImGui.Button("取消##manageLight"))lwAction=null;
    }

    private void DrawLightwarden(){
        if(lwExpand)ImGui.SetNextItemOpen(true);
        var label=KeepLight?$"Lightwarden · 本地新版 {(RuntimeCatalog.Newer(lwVersion,lwSetup.Version)?lwVersion:lwStatus?.LocalVersion)}":
            lwStatus?.NeedsHost==true?"Lightwarden · 缺少特效宿主":
            lwStatus?.VersionUpgrade==true?$"Lightwarden · {lwStatus.LocalVersion} → {lwSetup.Version}":
            lwStatus is {Upgrade:not null,HostUpgrade:true}?$"Lightwarden · {lwSetup.Version} · 特效宿主可更新":
            lwStatus?.Upgrade!=null?$"Lightwarden · {lwSetup.Version} · 文件待修复":
            LightInstalled?$"Lightwarden · 已安装 {lwStatus?.LocalVersion}":$"光照组件 · Lightwarden {lwSetup.Version} / ReShade / RenoDX";
        if(!ImGui.CollapsingHeader(label+"###lwSetup")){lwAction=null;lwConfirm=null;return;}
        if(lwExpand){lwExpand=false;ImGui.SetScrollHereY(0);}
        if(Environment.TickCount64>=lwNext){
            lwNext=Environment.TickCount64+1000;
            lwLive=LightwardenLive();
        }
        var status=lwStatus;
        if(catalogCheck!=null){ImGui.TextDisabled("正在检查光照版本…");return;}
        DrawManagement();
        if(KeepLight){
            lwConfirm=null;
            if(lwSetup.BuiltIn&&!lwLoaded){
                ImGui.TextWrapped(lwSetup.Unusable(status,lwVersion));
                if(!RuntimeCatalog.Newer(lwVersion,lwSetup.Version))
                    ImGui.TextDisabled("退出游戏后删除 Lightwarden.addon64 · 重启后修复");
            }
            if(ImGui.Button("重新检测##lw")){lwSetup.ForgetHashes();Refresh();}
            return;
        }
        if(lwAction!=null||lwResult=="等待退出")return;
        DrawAddonRepair();
        if(lwSetup.BuiltIn){
            if(!lwRunning&&status is {CanAddControls:true}&&(status.Configured||lwResult=="等待退出")&&LwBlock==""&&lwError==""){
                if(Primary("补装控制组件",19)){
                    lwProgress="正在补齐内置控制组件…";
                    lwRunning=true;
                    _=Task.Run(()=>{
                        try{
                            lwSetup.AddControls();
                            lwProgress="";
                        }catch(Exception e){lwProgress="未完成 · "+e.Message;}
                        finally{scanRequested=true;lwRunning=false;}
                    });
                }
            }
            if(LightInstalled && Primary("打开 Lightwarden",10))OpenLighting();
        }
        else ImGui.TextWrapped($"卫月端 {lwVersion??"未检测到"} · {lwLive}");
        if(status?.Warning.Length>0)ImGui.TextWrapped(status.Warning);
        if(LwBlock!="")ImGui.TextWrapped(LwBlock);
        if(lwConflict!="")ImGui.TextWrapped(lwConflict);
        if(lwError!="")ImGui.TextWrapped(lwError);
        var dedicated=status?.Mode is LightwardenSetup.Host.SodiumLight or LightwardenSetup.Host.OfferSodiumLight;
        if(!lwRunning){
            if(ImGui.Button("重新检测##lw")){lwSetup.ForgetHashes();Refresh();lwNext=0;}
            ImGui.SameLine();
            if(ImGui.Button("复制官方仓库地址"))ImGui.SetClipboardText(LightwardenSetup.Repo);
            if(lwVersion!=null&&(LwBlock!=""||!(lwSetup.BuiltIn&&lightLook!=null&&lwLoaded))){
                ImGui.SameLine();
                if(ImGui.Button("卫月插件管理"))pi.OpenPluginInstallerTo(searchText:"Lightwarden");
            }
            if(outputDraft==null&&fg is {} output&&(!quality.ProtectHud||quality.UiDetection!=0||OutputSettings.SavedFsrUi(quality)!=0)){
                if(ImGui.Button("启用 UI 分离与自动识别")){
                    output.SeparateHud=quality.ProtectHud=true;
                    output.UiDetect=quality.UiDetection=0;
                    output.FsrUi=quality.FsrUi=0;
                    quality.Save();
                }
            }
            if(status is {Invalid:"",Upgrade:null}&&(!status.CanRepairAddons||status.Warning!="")&&
                (!status.OldController||!status.Complete)&&LwBlock==""&&lwError==""&&(!lwLoaded||status.Warning=="")&&lwResult!="等待退出"){
                bool offer=status.Mode==LightwardenSetup.Host.OfferSodiumLight;
                if(lwConfirm!=status.Mode){
                    if(Primary(status.NeedsHost?"补装 SodiumLight":lwSetup.BuiltIn?(offer?"安装内置光照和 SodiumLight":"安装或修复光照"):offer?"安装 SodiumLight 和原版 Lightwarden":$"安装或修复兼容配置 · {lwSetup.Version}",20))lwConfirm=status.Mode;
                }else{
                    ImGui.TextDisabled(offer?"新增 dxgi.dll · 需重启游戏":dedicated?"需重启游戏":"退出游戏后配置 ReShade");
                    if(Primary(status.NeedsHost?"确认补装":"确认下载并配置"))StartLightwarden();
                    ImGui.SameLine();
                    if(ImGui.Button("取消##lw"))lwConfirm=null;
                }
            }
        }
        if(lwProgress.Length!=0)ImGui.TextWrapped(lwProgress);
        if(lwResult.Contains("失败")||lwResult.Contains("未完成"))ImGui.TextWrapped(lwResult);
        if(LwBlock==""&&lwSetup.BuiltIn&&status is {AddonHint:""}&&(LightInstalled||lwResult=="等待退出")){
            var hint=status.Guidance(lwResult=="等待退出",NrModule("Lightwarden.addon64")==0||NrModule(LightwardenSetup.Controller)==0);
            if(hint!="")ImGui.TextWrapped(lwResult=="等待退出"?"等待重启游戏":hint);
        }
        if(ImGui.Button("打开配置备份")){
            try{
                if(Directory.Exists(lwSetup.Backups))System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(lwSetup.Backups){UseShellExecute=true});
                else lwProgress="暂无可备份的配置";
            }catch(Exception ex){lwProgress=ex.Message;}
        }
    }
}
