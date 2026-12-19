using Dalamud.Bindings.ImGui;

namespace FramePerfect;

public sealed partial class Plugin
{
    private bool offerNr,wantNr,acceptNr,expandNr;
    private volatile bool nrInstalling;
    private volatile string nrProgress="";
    private CancellationTokenSource? nrCancel;
    private Task<NrInstaller.Inspection>? nrScan;
    private NrInstaller.Files? nrFiles;
    private long nextNrScan;
    private bool confirmNrRepair;
    private volatile bool refreshNr;
    private string NrRoot=>Path.Combine(qualityDir,"SodiumNR");
    private bool HasExternalNr=>NrModule("renodx-dlss5.addon64")!=0||NrModule("nvngx_dlssnr.dll")!=0;
    private static string NrDescription(NrInstaller.Variant variant)=>variant==NrInstaller.Variant.Native
        ?"DLSS NR · 原版 310.8.0（约 160 MiB）":"DLSS NR · FP16 兼容版（约 266 MiB）";

    private void DrawNrWarning(){
        ImGui.TextWrapped("ShortFuse 的 FP16 版经过第三方修改，没有数字签名。校验文件一致性不能保证安全或稳定。");
        ImGui.Checkbox("我接受风险，使用未签名 FP16 版##nrUnsigned",ref acceptNr);
    }
    private NrInstaller.Inspection CheckNrFiles(){
        long now=Environment.TickCount64;
        if(!nrInstalling&&(refreshNr||now>=nextNrScan)){
            nextNrScan=now+1000;
            string root=NrRoot;
            try{
                var files=NrInstaller.Files.Read(root);
                if(nrFiles!=files||refreshNr){
                    nrFiles=files;
                    refreshNr=confirmNrRepair=false;
                    bool dev=pi.IsDev;
                    nrScan=files.Empty?null:Task.Run(()=>NrInstaller.Inspect(root,dev));
                }
            }catch(Exception e){
                nrFiles=null;
                nrScan=Task.FromResult(new NrInstaller.Inspection(NrInstaller.State.Error,e.Message));
            }
        }
        return nrScan==null?new(NrInstaller.State.Missing,"未安装"):
            nrScan.IsCompletedSuccessfully?nrScan.Result:new(NrInstaller.State.Checking,"正在校验 NR 文件…");
    }
    private bool NrLoaded=>standalone!=null||HasExternalNr||NrModule("SodiumNR.dll")!=0;
    private void StartNrInstall(FrameGeneration gen,bool repair=false){
        if(nrInstalling||NrLoaded||repair&&!confirmNrRepair)return;
        var variant=NrInstaller.Select(gen.AdapterName);
        bool consent=acceptNr;
        acceptNr=confirmNrRepair=false;
        standaloneError="";
        var root=NrRoot;
        var game=AppContextGameDir();
        nrCancel?.Dispose();
        nrCancel=new CancellationTokenSource(TimeSpan.FromMinutes(20));
        var ct=nrCancel.Token;
        nrProgress="正在准备下载…";
        expandNr=true;
        nrInstalling=true;
        _=Task.Run(async ()=>{
            try{
                using var http=new HttpClient();
                http.DefaultRequestHeaders.UserAgent.ParseAdd("SodiumXIV-Dalamud-plugin");
                await NrInstaller.Install(http,root,game,variant,consent,s=>nrProgress=s,
                    file=>DllUpdater.VerifySignature(file),ct,repair);
                nrProgress=repair?"修复完成。如有替换，原文件保存在 SodiumNR 下的 backup-* 目录。":"DLSS NR 已安装，请在超分页开启。";
            }catch(OperationCanceledException){nrProgress="NR 下载已取消或超时，可重新安装。";}
            catch(Exception e){nrProgress="NR 安装失败 · "+e.Message;}
            finally{refreshNr=true;nrInstalling=false;}
        });
    }
    private void DrawNrDownload(FrameGeneration gen){
        if(nrInstalling){
            ImGui.TextWrapped(nrProgress);
            if(ImGui.Button("取消下载##nr"))nrCancel?.Cancel();
            return;
        }
        var check=CheckNrFiles();
        if(check.State==NrInstaller.State.Checking){ImGui.TextUnformatted(check.Message);return;}
        if(check.State!=NrInstaller.State.Missing){
            ImGui.TextWrapped(check.Loadable?$"{NrDescription(check.ModelType)} · {check.Message}":check.Message);
            if(ImGui.SmallButton("重新校验##nr"))refreshNr=true;
        }
        if(check.Loadable){
            if(standalone==null)ImGui.TextWrapped(standaloneError!=""?standaloneError:HasExternalNr?"外部 NR 已加载":srWait!=""?srWait:"等待 DLSS 超分模块");
            if(nrProgress!="")ImGui.TextWrapped(nrProgress);
            return;
        }
        if(check.State==NrInstaller.State.Error)return;
        if(NrLoaded){ImGui.TextWrapped("检测到已加载的 NR 组件，请先停用并重启游戏。");return;}
        var variant=NrInstaller.Select(gen.AdapterName);
        if(variant==NrInstaller.Variant.Unknown){ImGui.TextWrapped("无法为当前显卡确定 NR 版本。");return;}
        ImGui.TextWrapped(NrDescription(variant));
        bool repair=check.State==NrInstaller.State.Repair;
        if(repair){
            ImGui.TextWrapped("仅补齐缺失文件或替换与发布版不同的文件，保留 INI 和校准数据。");
            ImGui.Checkbox("备份后替换异常或自定义文件##repairNr",ref confirmNrRepair);
        }
        if(variant==NrInstaller.Variant.Fp16)DrawNrWarning();
        ImGui.BeginDisabled((variant==NrInstaller.Variant.Fp16&&!acceptNr)||(repair&&!confirmNrRepair));
        if(Primary(repair?"备份并修复 DLSS NR":"下载并安装 DLSS NR",15))StartNrInstall(gen,repair);
        ImGui.EndDisabled();
        if(nrProgress.Length!=0)ImGui.TextWrapped(nrProgress);
    }
}
