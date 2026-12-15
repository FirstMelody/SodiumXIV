using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;

namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration
{
    private readonly string flipDirectory=dir;
    private FileStream? flipCheck;
    private bool autoFlipDone,verifyManualFlip,recoveringFlip;
    private long nextFlipProbe,eligibleSince,workingSince;
    private nint eligibleSource;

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
            FinishFlipCheck(false);
            log("Flip 启动未完成，暂停自动开启。手动启用成功后恢复。");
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
        if(ExclusiveOutput)return;
        if(!autoFlipDone&&!config.UseAutomaticOutput&&!config.PreferFlip){
            if(config.PreferGeneration&&!Runtimes.Fsr.Installed)return;
            autoFlipDone=true;
            if(config.PreferGeneration&&!CaptureConflict)RequestMode(OutputMode.Fsr);
            return;
        }
        if(!CanAutoFlip(config))return;
        var desired=config.UseAutomaticOutput||CaptureConflict?OutputMode.Flip:RouteEngine(OutputSettings.SavedMode(config));
        if(Runtimes.Missing(desired)!=null)return;
        long now=Environment.TickCount64;
        if(now<nextFlipProbe)return;
        nextFlipProbe=now+250;
        if(exclusive||!GameForeground()||(!AdapterReady&&!xeUnavailable)){
            eligibleSource=0;return;
        }
        var dev=Device.Instance();
        nint source=dev==null||dev->SwapChain==null?0:(nint)dev->SwapChain->DXGISwapChain;
        if(source==0){eligibleSource=0;return;}
        try{
            if(module==0)Load();
            if(flipEligible(source)!=0){eligibleSource=0;return;}
            if(eligibleSource!=source){eligibleSource=source;eligibleSince=now;return;}
            if(now-eligibleSince<750)return;
            bool waitForXe=config.UseAutomaticOutput&&AllowsAutoFg(config)&&!Rtx&&!xeUnavailable&&!CaptureConflict;
            if(waitForXe&&!XeActive&&now-eligibleSince<4000)return;
            if(!BeginFlipCheck(false)){
                autoFlipDone=true;
                LastRequest=OutputMode.Flip;
                FlipNote("自动开启已暂停，请检查上次启动或配置目录权限。可手动启用 Flip。");
                return;
            }
            bool generate=TakeAutoRequest(waitForXe,XeActive,true);
            autoFlipDone=true;
            CancelAutomaticFg();
            LastRequest=config.UseAutomaticOutput
                ? (generate?OutputMode.FsrFlip:OutputMode.Flip)
                : (CaptureConflict?OutputMode.Flip:RouteEngine(OutputSettings.SavedMode(config)));
            if(OutputSettings.IsStreamline(LastRequest))CheckDlss(LastRequest);
            pendingMode=LastRequest;
            pendingTrial=false;
            log($"前台窗口检查通过 · 自动开启 {LastRequest}");
        }catch(Exception ex){
            autoFlipDone=true;
            FinishFlipCheck(false);
            LastRequest=OutputMode.Flip;
            FlipNote($"自动开启失败，保留原生输出 · {ex.Message}");
        }
    }
}
