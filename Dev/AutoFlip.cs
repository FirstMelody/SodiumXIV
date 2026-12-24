using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;

namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration
{
    private readonly string flipDirectory=dir;
    private FileStream? flipCheck;
    private bool autoFlipDone,verifyManualFlip,recoveringFlip;
    private long nextFlipProbe,eligibleSince,workingSince;
    private bool flipBlocked;
    private long retryWindow;
    private int recoveryAttempts;
    private bool CanRecoverFlip(Configuration c,long now){
        if(!autoFlipDone||!c.PreferFlip||Changing||ExclusiveOutput||flipBlocked||
           ActiveMode!=OutputMode.Native||session!=0||engine!=0||retiringWorker!=null||
           flipCheck!=null||!Runtimes.Fsr.Installed)return false;
        if(now-retryWindow>=60000){retryWindow=now;recoveryAttempts=0;}
        return recoveryAttempts<3;
    }
    private nint eligibleSource;
    // A lost window or a failed capture says nothing about the FG backend.
    // Retry the engine that was running once before settling for plain Flip.
    // Unsupported hardware, runtimes and performance stops never set this.
    private const int GenerationRetryMs=600000;
    private OutputMode? generationResume;
    private long nextGenerationRetry;
    private void KeepGeneration(){
        if(Combined&&!trialRequested&&!Changing&&PendingSettings==null)generationResume=ActiveMode;
    }
    private OutputMode RecoveryMode(long now)=>
        generationResume is {} mode&&now>=nextGenerationRetry&&!budget.Blocked&&Runtimes.Missing(mode)==null
            ?mode:OutputMode.Flip;
    // The host stays unusable after a failed release. Other engines may still recover.
    private void ForgetStreamline(){
        if(generationResume is {} last&&OutputSettings.IsStreamline(last))generationResume=null;
        if(stalledMode is {} stalled&&OutputSettings.IsStreamline(stalled))stalledMode=null;
    }
    private void RecoveryStarted(OutputMode mode,long now){
        recoveryAttempts++;
        generationResume=null;
        if(Generates(mode))nextGenerationRetry=now+GenerationRetryMs;
    }

    private static bool WantsFlip(OutputMode mode)=>
        mode is OutputMode.Flip or OutputMode.FsrFlip or OutputMode.IntelFlip or OutputMode.DlssFlip or OutputMode.CudaFlip;

    // The marker survives a hang before the frame watchdog can run. Never
    // remove another client's marker while its startup check is in progress.
    private bool StaleFlipCheck(bool clear){
        foreach(string file in Directory.EnumerateFiles(flipDirectory,"auto-flip-*.pending")){
            try{
                using var probe=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Delete);
                if(!clear)return true;
                File.Delete(file);
            }catch(FileNotFoundException){}
            catch(IOException e) when((e.HResult&0xffff)==32){} // another live client
        }
        return false;
    }
    private bool BeginFlipCheck(bool manual){
        try{
            if(StaleFlipCheck(false)!=manual)return false;
            string path=Path.Combine(flipDirectory,$"auto-flip-{Environment.ProcessId}-{Guid.NewGuid():N}.pending");
            flipCheck=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
            recoveringFlip=manual;
            workingSince=0;
            return true;
        }catch(IOException){return false;}
        catch(UnauthorizedAccessException){return false;}
    }
    private void FinishFlipCheck(bool success,bool verified=false){
        if(flipCheck==null)return;
        var path=flipCheck.Name;
        flipCheck.Dispose();flipCheck=null;
        if(!success)return;
        try{
            File.Delete(path);
            if(verified&&recoveringFlip)StaleFlipCheck(true);
        }
        catch(Exception ex){log($"无法清除 Flip 启动标记 · {ex.Message}");}
    }
    private void CheckFlipProgress(){
        if(Changing)return;
        if(verifyManualFlip){
            verifyManualFlip=false;
            if(WantsFlip(ActiveMode))BeginFlipCheck(true);
        }
        if(flipCheck==null)return;
        if(!WantsFlip(ActiveMode)){
            // We returned to the framework cleanly. Only an interrupted
            // startup should leave a marker that blocks the next process.
            FinishFlipCheck(true);
            eligibleSource=0;
            if(flipBlocked)return;
            nextFlipProbe=Environment.TickCount64+1500;
            log("Flip 启动中断，等待窗口和输出线程就绪后重试");
            return;
        }
        long now=Environment.TickCount64;
        bool working=showing;
        if(Paused){workingSince=0;return;}
        if(!working){workingSince=0;return;}
        if(workingSince==0)workingSince=now;
        if(now-workingSince>=3000)FinishFlipCheck(true,true);
    }

    private bool CanAutoFlip(Configuration config)=>!autoFlipDone&&config.PreferFlip&&!Changing&&ActiveMode==OutputMode.Native;
    internal void AutoFlip(Configuration config,bool exclusive){
        if(ExclusiveOutput||isolatingDlss||Rebuild!=null)return;
        if(!autoFlipDone&&!config.UseAutomaticOutput&&!config.PreferFlip){
            if(config.PreferGeneration&&!Runtimes.Fsr.Installed)return;
            autoFlipDone=true;
            if(config.PreferGeneration)RequestMode(OutputMode.Fsr);
            return;
        }
        if(flipBlocked||Changing||ActiveMode!=OutputMode.Native||!config.PreferFlip)return;
        long now=Environment.TickCount64;
        if(now<nextFlipProbe)return;
        nextFlipProbe=now+250;
        bool recovering=autoFlipDone;
        if(!(recovering ? CanRecoverFlip(config,now) : CanAutoFlip(config)))return;
        var desired=recovering?RecoveryMode(now):
            config.UseAutomaticOutput?OutputMode.Flip:RouteEngine(OutputSettings.SavedMode(config));
        if(Runtimes.Missing(desired)!=null){
            if(!Runtimes.Fsr.Installed)return;
            desired=OutputMode.Flip;
        }
        if(exclusive||!GameForeground()||(!AdapterReady&&!xeUnavailable)){
            eligibleSource=0;return;
        }
        var dev=Device.Instance();
        nint source=dev==null||dev->SwapChain==null?0:(nint)dev->SwapChain->DXGISwapChain;
        if(source==0){eligibleSource=0;return;}
        try{
            EnsureFlipBridge();
            if(flipEligible(source)!=0){eligibleSource=0;return;}
            if(eligibleSource!=source){eligibleSource=source;eligibleSince=now;return;}
            if(now-eligibleSince<750)return;
            bool waitForXe=!recovering&&config.UseAutomaticOutput&&AllowsAutoFg(config)&&!Rtx&&!xeUnavailable;
            if(waitForXe&&!XeActive&&now-eligibleSince<4000)return;
            if(!BeginFlipCheck(false)){
                flipBlocked=autoFlipDone=true;
                LastRequest=OutputMode.Flip;
                FlipNote("自动开启已暂停，请检查上次启动或配置目录权限，在详细诊断中重试 Flip。");
                return;
            }
            bool generate=TakeAutoRequest(waitForXe,XeActive,true);
            autoFlipDone=true;
            CancelAutomaticFg();
            if(recovering)RecoveryStarted(desired,now);
            LastRequest=generate?OutputMode.FsrFlip:desired;
            eligibleSource=0;
            if(OutputSettings.IsStreamline(LastRequest))CheckDlss(LastRequest);
            pendingMode=LastRequest;
            pendingTrial=false;
            log($"前台窗口检查通过 · 自动开启 {LastRequest}");
        }catch(Exception ex){
            flipBlocked=autoFlipDone=true;
            FinishFlipCheck(false);
            LastRequest=OutputMode.Flip;
            FlipNote($"自动开启失败，保留原生输出 · {ex.Message}");
        }
    }
}
