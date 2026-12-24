using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;

namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration
{
    // A distinct object per request keeps an old SelectMode or Present callback
    // from confirming a newer request, even when both use the same swap chain.
    internal sealed class DlssRebuild(long issuedAt,bool needsSelection)
    {
        internal readonly long IssuedAt=issuedAt;
        internal readonly bool NeedsSelection=needsSelection;
        internal volatile bool AwaitingRange;
        internal OutputMode? Deferred;
        internal bool Late;
        internal long Deadline=issuedAt+10000;
        private long lastCheck=issuedAt;
        internal bool CanConfirm(long now,bool visible){
            // Minimized games and loading screens may stop both callbacks.
            if(!visible||now-lastCheck>2000){
                Deadline=now+10000;
                Frames?.Presented(0,false,now);
            }
            lastCheck=now;
            return visible;
        }
        internal readonly record struct Selection(nint Manager,uint Width,uint Height,uint DisplayW,uint DisplayH,int Quality);
        internal sealed class Sequence(Selection selection=default) {
            internal readonly Selection Mode=selection;
            private int samples;
            internal string Summary(){lock(this)return $"采样 {samples} · 连续 {count}/3";}
            private nint source;
            private int count;
            private long last;
            internal void Presented(nint chain,bool ready,long now){
                lock(this){
                    samples++;
                    if(!ready||chain==0||chain!=source||now-last>2000)count=0;
                    source=chain;
                    if(!ready||chain==0)return;
                    last=now;
                    if(count<3)count++;
                }
            }
            internal bool Stable(long now){lock(this)return count>=3&&now-last<=2000;}
        }
        internal volatile Sequence? Frames=needsSelection?null:new();
        internal void RangeResolved(uint displayW,uint displayH,uint w,uint h){
            lock(this){
                if(!AwaitingRange||Frames is not {} seq||seq.Mode.DisplayW!=displayW||
                   seq.Mode.DisplayH!=displayH||seq.Mode.Width!=w||seq.Mode.Height!=h)return;
                // A SelectMode from a routine frame is not proof that the RTM
                // consumed the new DLSS range. Count only subsequent Presents.
                Frames=new(seq.Mode);
                AwaitingRange=false;
            }
        }
        private int selections,sequences;
        internal void Selected(bool success,nint manager,uint w,uint h,uint displayW,uint displayH,int quality){
            if(!NeedsSelection)return;
            lock(this){
                selections++;
                if(!success||manager==0||w==0||h==0||displayW==0||displayH==0){Frames=null;return;}
                // The game can query the same mode between every two Presents.
                // Only a new effective selection starts a fresh sequence. A failed
                // selection, new request or changed target never inherits frames.
                var mode=new Selection(manager,w,h,displayW,displayH,quality);
                if(Frames?.Mode==mode)return;
                sequences++;
                Frames=new(mode);
            }
        }
        internal string Summary(){
            lock(this)return $"选档 {selections} 次 · 新序列 {sequences} 次 · {Frames?.Summary()??"无有效档位"}";
        }
    }
    internal volatile DlssRebuild? Rebuild;
    internal bool RouteRebuildRequested;
    internal bool OutputStillOwned=>session!=0||engine!=0||retiringWorker!=null||Volatile.Read(ref layerScopes)!=0;
    private volatile bool isolatingDlss;
    private long drainDeadline;
    private int layerScopes;

    // Framework thread only. Keep the pending mode in the ordinary output queue
    // so that a manual change during retirement always wins over automatic resume.
    internal bool PrepareDlssRebuild(){
        if(!isolatingDlss||Rebuild!=null)drainDeadline=Environment.TickCount64+HostWaitLimitMs;
        if(Rebuild is { Late:true } previousRequest)pendingMode??=previousRequest.Deferred;
        if(stalledMode is {} stalled)pendingMode??=stalled;
        stalledMode=null;
        stalledRebuild=false;
        isolatingDlss=true;
        Rebuild=null;
        if(!Monitor.TryEnter(gate))return false;
        try{
            if(disposed||inside||Volatile.Read(ref layerScopes)!=0)return false;
            if(session!=0||engine!=0||ActiveMode!=OutputMode.Native){
                var previous=ActiveMode;
                if(pendingMode==null&&previous!=OutputMode.Native){
                    bool trial=Enabled?trialEnd!=0:trialRequested;
                    pendingMode=trial?OutputMode.Native:previous;
                    pendingTrial=false;
                }
                if(Enabled)Set(false);
                CloseCombined();
                Flip=false;
                Stop();
                confirmedGeneration=false;
                resetInput=true;
                OutputNote($"DLSS 重建前暂停 {previous}，等待输出线程退出");
                return false;
            }
            return !Retiring();
        }finally{Monitor.Exit(gate);}
    }
    // Cancel the edit on a stuck worker. Never clear the wait handle here:
    // a subsequent manual request must still observe the original worker.
    internal bool CancelStalledRebuild(long now){
        if(!isolatingDlss||Rebuild!=null||now<drainDeadline)return false;
        // An unconfirmed edit is rejected as usual. Return to what ran before it.
        OutputMode? mode=pendingTrial?null:PendingSettings==null?pendingMode:beforeSettings;
        bool blocked=flipBlocked,resume=stallResumes<MaxStallResumes;
        FailDlssRebuild(resume?"已取消 DLSS 重建，就绪后自动重试":
            "旧输出或游戏设备仍未就绪，已取消 DLSS 重建，请稍后重试");
        stalledRebuild=resume;
        stalledMode=resume?mode:null;
        stalledBlock=blocked;
        return true;
    }
    // The old worker can exit long after the edit was cancelled. Remember the
    // lost output, so a clean exit restores it together with the DLSS change.
    private const int MaxStallResumes=3;
    private OutputMode? stalledMode;
    private bool stalledRebuild,stalledBlock;
    private int stallResumes;
    internal bool ResumeStalledRebuild(bool deviceReady){
        if(!stalledRebuild||!deviceReady||isolatingDlss||Rebuild!=null||retiringWorker!=null||
           Volatile.Read(ref layerScopes)!=0)return false;
        stalledRebuild=false;
        stallResumes++;
        if(!stalledBlock)flipBlocked=false;
        return true;
    }
    // The newest manual choice wins. The DLSS change itself is still applied.
    private void ForgetStalledOutput(){
        stalledMode=null;
        stalledBlock=true;
        stallResumes=0;
    }
    private void FailDlssRebuild(string reason){
        pendingMode=null;
        pendingTrial=false;
        resizeAfter=0;
        flipBlocked=true;
        autoFlipDone=true;
        FinishFlipCheck(true);
        Rebuild=null;
        isolatingDlss=false;
        // Retiring still owns the handle. Keep its generic warning from
        // replacing the more specific cancellation on the next output tick.
        if(retiringWorker!=null)retirementWarned=true;
        OutputFailure(reason);
    }
    private void OutputFailure(string reason){
        DlssError="";
        OutputNote(reason);
    }
    private void OutputNote(string reason){
        FlipStatus=Status=reason;
        ComboNote(reason);
    }
    internal void DlssRebuildIssued(long now,bool needsSelection){
        if(!isolatingDlss)return;
        Rebuild=new(now,needsSelection);
        OutputNote($"渲染目标重建 · 旧输出已退出，等待新画面 · SelectMode={needsSelection}");
    }
    internal void ObserveRebuild(long now,bool pending,bool leftDlss,bool presentHook){
        if(pending||Rebuild==null)return;
        var dev=Device.Instance();
        var chain=dev==null?null:dev->SwapChain;
        bool foreground=chain!=null&&GameForeground()&&now>=Volatile.Read(ref AreaReadyAt);
        ObserveRebuildState(now,leftDlss,foreground,presentHook,
            chain==null?0:(nint)chain->DXGISwapChain,dev!=null&&dev->RequestResolutionChange==0);
    }
    internal void ObserveRebuildState(long now,bool leftDlss,bool foreground,bool presentHook,nint source,bool deviceReady){
        if(Rebuild is not {} request)return;
        if(leftDlss&&request.NeedsSelection){
            // A late SelectMode from the previous channel must no longer affect us.
            Rebuild=request=new DlssRebuild(now,false){Late=request.Late,Deferred=request.Deferred};
        }
        if(!request.CanConfirm(now,foreground))return;
        // If the game Present hook was unavailable at startup, confirm three
        // consecutive framework samples on the same ready swap chain instead.
        if(!presentHook||!deviceReady||source==0)
            request.Frames?.Presented(source,deviceReady,now);
        FinishDlssRebuild(now,false);
    }
    internal void FinishDlssRebuild(long now,bool pending){
        if(pending||Rebuild is not {} request)return;
        bool ready=!request.AwaitingRange&&request.Frames?.Stable(now)==true&&now-request.IssuedAt>=450;
        if(!ready){
            if(request.Late||now<request.Deadline)return;
            // Stop blocking the settings UI. Do not restart on a timer or
            // permanently blacklist Flip just because the scene was not ready.
            request.Late=true;
            if(!pendingTrial&&PendingSettings==null)request.Deferred=pendingMode;
            pendingMode=null;
            pendingTrial=false;
            resizeAfter=0;
            FinishFlipCheck(true);
            isolatingDlss=false;
            OutputNote($"渲染目标重建后未等到{(request.Frames==null?"成功选档":request.AwaitingRange?"渲染范围更新":"连续画面")}，暂用原窗口，等待画面恢复 · {request.Summary()}");
            return;
        }
        if(request.Late)pendingMode??=request.Deferred;
        if(pendingMode is {} mode&&WantsFlip(mode))resizeAfter=now;
        OutputNote($"渲染目标重建 · 画面已稳定，恢复 {SelectedMode} · {request.Summary()}");
        Rebuild=null;
        isolatingDlss=false;
        stallResumes=0;
    }
    internal void PresentAfterRebuild(DlssRebuild.Sequence frames,nint swapChain){
        var dev=Device.Instance();
        var chain=dev==null?null:dev->SwapChain;
        bool ready=chain!=null&&(nint)chain==swapChain&&dev->RequestResolutionChange==0;
        frames.Presented(ready?(nint)chain->DXGISwapChain:0,ready,Environment.TickCount64);
    }
}
