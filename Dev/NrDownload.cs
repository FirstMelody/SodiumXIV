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
    private bool confirmNrRepair,keepLegacyNr;
    private volatile bool refreshNr;
    private string NrRoot=>Path.Combine(qualityDir,"SodiumNR");
    private bool HasExternalNr=>NrModule("renodx-dlss5.addon64")!=0||NrModule("nvngx_dlssnr.dll")!=0;
    private string NrDescription(NrInstaller.Variant variant){
        var pack=catalog.Nr;
        var model=variant==NrInstaller.Variant.Native?pack.Native:pack.Fp16;
        int bytes=variant==NrInstaller.Variant.Native?pack.NativeArchive.Size:model.Size;
        return $"DLSS NR · {(variant==NrInstaller.Variant.Native?"NVIDIA 原版":"FP16 兼容版")} {model.Version}（约 {bytes/1048576.0:F0} MiB）";
    }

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
                    refreshNr=confirmNrRepair=keepLegacyNr=false;
                    bool dev=pi.IsDev;
                    var pack=catalog.Nr;
                    bool migrate=!NrLoaded;
                    nrScan=files.Empty?null:Task.Run(()=>NrInstaller.Inspect(root,dev,pack,migrate));
                }
            }catch(Exception e){
                nrFiles=null;
                nrScan=Task.FromResult(new NrInstaller.Inspection(NrInstaller.State.Error,e.Message));
            }
        }
        if(keepLegacyNr&&nrScan is {IsCompletedSuccessfully:true}&&nrScan.Result.State==NrInstaller.State.NativeUpgrade)
            return nrScan.Result with {State=NrInstaller.State.Ready,Message="本次继续使用原版 310.8.0"};
        return nrScan==null?new(NrInstaller.State.Missing,"未安装"):
            nrScan.IsCompletedSuccessfully?nrScan.Result:new(NrInstaller.State.Checking,"正在校验 NR 文件…");
    }
    private bool NrLoaded=>standalone!=null||HasExternalNr||NrModule("SodiumNR.dll")!=0;
    private void StartNrInstall(FrameGeneration gen,bool repair=false){
        if(nrInstalling||NrLoaded||repair&&!confirmNrRepair)return;
        var variant=NrInstaller.Select(gen.AdapterName);
        var pack=catalog.Nr;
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
                if(!await NrInstaller.Install(http,root,game,variant,consent,s=>nrProgress=s,
                    file=>DllUpdater.VerifySignature(file),ct,repair,pack)){nrProgress="";return;}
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
            ImGui.TextWrapped(check.Loadable&&!keepLegacyNr?$"{NrDescription(check.ModelType)} · {check.Message}":check.Message);
            if(ImGui.SmallButton("重新校验##nr"))refreshNr=true;
        }
        if(check.Loadable){
            if(standalone==null)ImGui.TextWrapped(standaloneError!=""?standaloneError:HasExternalNr?"外部 NR 已加载":srWait!=""?srWait:"等待 DLSS 超分模块");
            if(nrProgress!="")ImGui.TextWrapped(nrProgress);
            return;
        }
        if(check.State is NrInstaller.State.Error or NrInstaller.State.Newer)return;
        if(!catalogChecked)CheckCatalog();
        if(catalogCheck!=null){ImGui.TextDisabled("正在检查 NR 版本…");return;}
        if(NrLoaded){ImGui.TextWrapped("检测到已加载的 NR 组件，请先停用并重启游戏。");return;}
        var variant=NrInstaller.Select(gen.AdapterName);
        if(variant==NrInstaller.Variant.Unknown){ImGui.TextWrapped("无法为当前显卡确定 NR 版本。");return;}
        ImGui.TextWrapped(NrDescription(variant));
        bool upgrade=check.State==NrInstaller.State.Update||check.State==NrInstaller.State.NativeUpgrade&&variant==NrInstaller.Variant.Native;
        bool repair=check.State is NrInstaller.State.Repair or NrInstaller.State.NativeUpgrade or NrInstaller.State.Update;
        if(check.State==NrInstaller.State.NativeUpgrade&&upgrade&&ImGui.SmallButton("本次继续使用 310.8.0##keepNr")){keepLegacyNr=true;return;}
        if(repair){
            ImGui.TextWrapped("仅补齐缺失文件或替换与发布版不同的文件，保留 INI 和校准数据。");
            ImGui.Checkbox(upgrade?"备份并升级 NR 组件##repairNr":"备份后替换异常或自定义文件##repairNr",ref confirmNrRepair);
        }
        if(variant==NrInstaller.Variant.Fp16)DrawNrWarning();
        ImGui.BeginDisabled((variant==NrInstaller.Variant.Fp16&&!acceptNr)||(repair&&!confirmNrRepair));
        if(Primary(upgrade?"备份并升级 DLSS NR":repair?"备份并修复 DLSS NR":"下载并安装 DLSS NR",15))StartNrInstall(gen,repair);
        ImGui.EndDisabled();
        if(nrProgress.Length!=0)ImGui.TextWrapped(nrProgress);
    }
}
