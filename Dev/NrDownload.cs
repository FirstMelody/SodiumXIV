using Dalamud.Bindings.ImGui;

namespace FramePerfect;

public sealed partial class Plugin
{
    private bool offerNr,wantNr,acceptNr,expandNr;
    private volatile bool nrInstalling;
    private volatile string nrProgress="";
    private CancellationTokenSource? nrCancel;
    private string NrRoot=>Path.Combine(qualityDir,"SodiumNR");
    private bool HasExternalNr=>NrModule("renodx-dlss5.addon64")!=0||NrModule("nvngx_dlssnr.dll")!=0;
    private static string NrDescription(NrInstaller.Variant variant)=>variant==NrInstaller.Variant.Native
        ?"DLSS NR · 原版 310.8.0（约 160 MiB）":"DLSS NR · FP16 兼容版（约 266 MiB）";

    private void DrawNrWarning(){
        ImGui.TextWrapped("ShortFuse 的 FP16 版经过第三方修改，没有数字签名。校验文件一致性不能保证安全或稳定。");
        ImGui.Checkbox("我接受风险，使用未签名 FP16 版##nrUnsigned",ref acceptNr);
    }
    private void StartNrInstall(FrameGeneration gen){
        if(nrInstalling||standalone!=null||HasExternalNr)return;
        var variant=NrInstaller.Select(gen.AdapterName);
        bool consent=acceptNr;
        acceptNr=false;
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
                    file=>DllUpdater.VerifySignature(file),ct);
                nrProgress="DLSS NR 已安装，请在超分页开启。";
            }catch(OperationCanceledException){nrProgress="NR 下载已取消或超时，可重新安装。";}
            catch(Exception e){nrProgress="NR 安装失败 · "+e.Message;}
            finally{nrInstalling=false;}
        });
    }
    private void DrawNrDownload(FrameGeneration gen){
        if(nrInstalling){
            ImGui.TextWrapped(nrProgress);
            if(ImGui.Button("取消下载##nr"))nrCancel?.Cancel();
            return;
        }
        if(standalone!=null||NrInstaller.Installed(NrRoot)){
            ImGui.TextWrapped(standalone!=null?"SodiumNR · 已安装":standaloneError!=""?standaloneError:HasExternalNr?"外部 NR 已加载":srWait!=""?srWait:"等待 DLSS 超分模块");
            return;
        }
        if(HasExternalNr){ImGui.TextWrapped("检测到已加载的 NR 组件，请先停用并重启游戏。");return;}
        var variant=NrInstaller.Select(gen.AdapterName);
        if(variant==NrInstaller.Variant.Unknown){ImGui.TextWrapped("无法为当前显卡确定 NR 版本。");return;}
        ImGui.TextWrapped(NrDescription(variant));
        if(variant==NrInstaller.Variant.Fp16)DrawNrWarning();
        ImGui.BeginDisabled(variant==NrInstaller.Variant.Fp16&&!acceptNr);
        if(Primary("下载并安装 DLSS NR",15))StartNrInstall(gen);
        ImGui.EndDisabled();
        if(nrProgress.Length!=0)ImGui.TextWrapped(nrProgress);
    }
}
