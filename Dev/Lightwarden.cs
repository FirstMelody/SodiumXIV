using System.IO.MemoryMappedFiles;
using Dalamud.Bindings.ImGui;

namespace FramePerfect;

public sealed partial class Plugin
{
    private readonly LightwardenSetup lwSetup;
    private volatile LightwardenSetup.Status? lwStatus;
    private volatile string lwError="",lwProgress="",lwResult="";
    private volatile bool lwRunning,lwLoaded;
    private LightwardenSetup.Host? lwConfirm;
    private bool lwExpand;
    private string? lwVersion;
    private void ReadLightwardenPlugin(){
        var installed=pi.InstalledPlugins.FirstOrDefault(p=>p.InternalName=="Lightwarden");
        lwVersion=installed?.Version?.ToString();
        lwLoaded=installed?.IsLoaded==true;
    }
    private string lwLive="",lwConflict="";
    private string LwBlock=>lwVersion!=null&&!lwVersion.Equals(LightwardenSetup.Version)&&lwVersion!=LightwardenSetup.Version+".0"
        ?$"已安装卫月端 {lwVersion}，请使用同版本渲染包。不会替换现有插件。":lwStatus?.Block??"";
    private static string LiveOwnership(){
        try{
            using var map=MemoryMappedFile.OpenExisting(@"Local\Lightwarden.Atmos.v1",MemoryMappedFileRights.Read);
            using var v=map.CreateViewAccessor(0,768,MemoryMappedFileAccess.Read);
            // Lightwarden 1.208.4 Atmos v1 camera readback, published under a sequence counter.
            if(v.ReadUInt32(0)!=0x5441574C||v.ReadUInt32(4)!=1||v.ReadUInt32(516)!=1)return "";
            var seq=v.ReadUInt32(640);
            if((seq&1)!=0)return "";
            Thread.MemoryBarrier();
            uint dlss=v.ReadUInt32(740),hdr=v.ReadUInt32(756),fsr=v.ReadUInt32(764);
            Thread.MemoryBarrier();
            if(seq!=v.ReadUInt32(640))return "";
            if((hdr&2)!=0)return "Lightwarden 正在接管 10 位输出。请关闭其 HDR 输出并重启后再使用 Flip。";
            if((dlss&1)!=0||(fsr&(1u<<16))!=0)return "检测到 Lightwarden 超分接管。请选游戏默认并重启，避免重复调整超分。";
        }catch(IOException){}catch(UnauthorizedAccessException){}catch(ArgumentException){}
        return "";
    }
    private long lwNext;
    private string LwReport()=>$"Lightwarden · {lwStatus} · {lightMessage} · 卫月端 {lwVersion??"未检测到"} · {LwBlock} {lwStatus?.Warning} {lwError} {lwLive} {lwConflict} {lwResult} · ReShade 帧中特效底图刷新 {fg?.MidframeCopies??0}";

    private void ScanLightwarden(){
        try{lwStatus=lwSetup.Inspect();lwResult=lwSetup.LastResult();lwError="";}
        catch(Exception ex){lwStatus=null;lwError=ex.Message;}
    }

    // Read-only status, sampled while viewing diagnostics. The upstream mapping
    // is session-wide, so it must never drive routing or change game settings.
    private string LightwardenLive(){
        lwConflict="";
        bool own=lwStatus?.Mode==LightwardenSetup.Host.SodiumLight;
        if(own&&NrModule("Lightwarden.addon64")==0)return "未加载渲染组件，请重启游戏并检查 SodiumLight.log";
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
                8=>"伽马或滤色器阻止 UI 前特效，请将游戏伽马设为 50 并关闭滤色器",
                _=>"尚未检测到 UI 前特效，请在 /lightwarden 中开启"
            };
        }catch(Exception){return "已加载，状态暂不可用";}
    }

    private static void QueueReShadeSetup(string game,string backup){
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
        if(LwBlock!=""||lwConfirm is not {} approved||lwStatus?.Mode!=approved)return;
        var known=lwVersion!=null;
        var token=reportCancel.Token;
        lwConfirm=null;
        lwProgress="正在检查安装目录…";
        lwRunning=true;
        _=Task.Run(async ()=>{
            try{
                using var http=DllUpdater.CreateClient();
                http.DefaultRequestHeaders.Accept.Clear();
                await lwSetup.Install(http,known,()=>lwLoaded,s=>lwProgress=s,QueueReShadeSetup,token,approved);
                if(lwSetup.BuiltIn)Interlocked.Exchange(ref lightInstalled,1);
                lwProgress=lwSetup.BuiltIn?"":approved!=LightwardenSetup.Host.ReShade
                    ?"请重启游戏，在卫月中启用 Lightwarden，输入 /lightwarden 加载官方预设。"
                    :"原版文件已就绪。请完整退出游戏，等待配置合并后再启动，在卫月中启用 Lightwarden，首次输入 /lightwarden 加载官方预设。";
            }catch(OperationCanceledException){lwProgress="下载取消或超时，请重试。";}
            catch(Exception e){lwProgress="未完成 · "+e.Message;}
            finally{scanRequested=true;lwRunning=false;}
        });
    }

    private void DrawLightwarden(){
        if(lwExpand)ImGui.SetNextItemOpen(true);
        if(!ImGui.CollapsingHeader(LightInstalled?"Lightwarden · 已安装 1.208.4###lwSetup":"可选组件 · 安装 Lightwarden###lwSetup")){lwConfirm=null;return;}
        if(lwExpand){lwExpand=false;ImGui.SetScrollHereY(0);}
        if(Environment.TickCount64>=lwNext){
            lwNext=Environment.TickCount64+1000;
            lwLive=LightwardenLive();
        }
        var status=lwStatus;
        if(lwSetup.BuiltIn){
            if(!lwRunning&&status is {CanAddControls:true}&&(status.Configured||lwResult=="等待退出")&&LwBlock==""&&lwError==""){
                if(Primary("补齐内置控制组件并在下次启动启用",19)){
                    lwProgress="正在补齐内置控制组件…";
                    lwRunning=true;
                    _=Task.Run(()=>{
                        try{
                            lwSetup.AddControls();
                            Interlocked.Exchange(ref lightInstalled,1);
                            lwProgress="";
                        }catch(Exception e){lwProgress="未完成 · "+e.Message;}
                        finally{scanRequested=true;lwRunning=false;}
                    });
                }
            }
            if(LightInstalled && Primary("打开光照与后期",10))OpenLighting();
        }
        else ImGui.TextWrapped($"卫月端 {lwVersion??"未检测到"} · {lwLive}");
        if(status!=null)ImGui.TextWrapped(status.ToString());
        if(fg is {SeparateHud:true} gen&&(gen.Combined||gen.Enabled))
            ImGui.TextWrapped($"ReShade 帧中特效底图刷新 {gen.MidframeCopies} 次 · {gen.UiStatusText}");
        if(status?.Warning.Length>0)ImGui.TextWrapped(status.Warning+"。若需自动配置，请先停用卫月端。");
        if(LwBlock!="")ImGui.TextWrapped(LwBlock);
        if(lwConflict!="")ImGui.TextWrapped(lwConflict);
        if(lwError!="")ImGui.TextWrapped(lwError);
        var dedicated=status?.Mode is LightwardenSetup.Host.SodiumLight or LightwardenSetup.Host.OfferSodiumLight;
        ImGui.TextWrapped(dedicated
            ?"SodiumLight 实验版沿用 ReShade 的 DX11 和特效引擎，只加载 Lightwarden 和内置控制组件，不提供 ReShade 菜单。卫月请选择 reshade_overlay。超分和补帧由 SodiumXIV 管理，使用 SDR。"
            :"使用支持完整附加组件的 ReShade。卫月的 ReShade 处理选 reshade_overlay，保持 Generic Depth 开启。超分与补帧由 SodiumXIV 管理，使用 SDR。");
        if(status?.Mode==LightwardenSetup.Host.SodiumLight)
            ImGui.TextWrapped("要停用，请退出游戏，确认游戏目录 dxgi.dll 产品名为 SodiumLight，再将其移出游戏目录。");
        if(!lwRunning){
            if(ImGui.Button("重新检测##lw")){Refresh();lwNext=0;}
            ImGui.SameLine();
            if(ImGui.Button("复制官方仓库地址"))ImGui.SetClipboardText(LightwardenSetup.Repo);
            if(lwVersion!=null&&!(lwSetup.BuiltIn&&lightLook!=null&&lwLoaded)){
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
            if(status!=null&&LwBlock==""&&lwError==""&&(!lwLoaded||status.Warning=="")&&lwResult!="等待退出"){
                bool offer=status.Mode==LightwardenSetup.Host.OfferSodiumLight;
                if(lwConfirm!=status.Mode){
                    if(Primary(lwSetup.BuiltIn?(offer?"安装内置光照和 SodiumLight":"安装或修复内置光照组件"):offer?"安装 SodiumLight 和原版 Lightwarden":$"安装或修复兼容配置 · {LightwardenSetup.Version}",20))lwConfirm=status.Mode;
                }else{
                    if(lwSetup.BuiltIn)ImGui.TextWrapped("安装作者的原版渲染组件、着色器和 SodiumLightControl.addon64。无需安装 Lightwarden 卫月插件，保留已有插件和配置。重启游戏后生效。");
                    else ImGui.TextWrapped("从作者 GitHub 下载原版光照组件和特效。缺少卫月端时安装原版插件，缺少 ReShade.fxh 时从官方补齐。保留现有二进制文件，不安装额外 FSR 库。");
                    if(offer)ImGui.TextWrapped("将新增 dxgi.dll、SodiumLightApi.dll、配置和许可文件。下次启动时若检测到外部宿主，SodiumLight 只转发 DXGI。请勿在游戏运行中切换宿主。");
                    if(!dedicated)ImGui.TextWrapped("退出游戏后由一次性助手备份并配置 ReShade 搜索路径、反向深度和效果加载。");
                    if(!lwSetup.BuiltIn)ImGui.TextWrapped("已有的 Lightwarden 配置会关闭超分接管与 HDR，开启 UI 前特效并保留透明度。需要重启游戏。");
                    if(Primary("确认下载并配置"))StartLightwarden();
                    ImGui.SameLine();
                    if(ImGui.Button("取消##lw"))lwConfirm=null;
                }
            }
        }
        if(lwProgress.Length!=0)ImGui.TextWrapped(lwProgress);
        if(lwResult.Length>0&&lwResult!="等待退出")ImGui.TextWrapped("上次 ReShade 配置 · "+lwResult);
        if(LwBlock==""&&lwSetup.BuiltIn&&status!=null&&(LightInstalled||lwResult=="等待退出")){
            var hint=status.Guidance(lwResult=="等待退出",NrModule("Lightwarden.addon64")==0||NrModule(LightwardenSetup.Controller)==0);
            if(hint!="")ImGui.TextWrapped(hint);
        }
        if(ImGui.Button("打开配置备份")){
            try{
                if(Directory.Exists(lwSetup.Backups))System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(lwSetup.Backups){UseShellExecute=true});
                else lwProgress="还没有需要备份的配置。";
            }catch(Exception ex){lwProgress=ex.Message;}
        }
        ImGui.TextWrapped("建议开启游戏实时反射、GTAO 和景深，阴影柔化选弱或强。不要同时启用 REST、KeepUI 或 BetterShadows。");
    }
}
