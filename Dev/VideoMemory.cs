using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.DirectX;

namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration
{
    private readonly VideoBudget budget=new();
    private IDXGIAdapter3* budgetAdapter;
    private long budgetLuid,nextBudget;
    private int budgetFault;
    private OutputMode? memoryResume;
    internal bool WaitingForMemory=>memoryResume.HasValue;
    private bool memoryRetried;
    private long memoryAdapter;
    private void CancelMemoryResume(){
        memoryResume=null;
        memoryRetried=false;
        budget.ResetResume();
    }
    private uint budgetWidth;
    private StandaloneBridge? limitedBridge;
    internal uint BudgetWidth=>budgetWidth;
    internal bool BudgetHostMissing {get;private set;}
    internal int LightingMemory=>budget.LightLevel;
    internal (int Used,int Budget) RecentMemory(long now)=>
        now-lastMemoryRead<=2000?memorySample:(-1,-1);
    private (int Used,int Budget) memorySample=(-1,-1);
    private long lastMemoryRead;
    internal bool BudgetBlocked=>budget.Blocked;
    internal bool MemoryPressure=>budget.Level>0||budget.AvoidRebuild;
    internal string BudgetStatus {get;private set;}="";
    internal string OutputResources(){
        if(!Monitor.TryEnter(gate))return "输出资源 · 忙";
        try{
            string output=$"输出资源 · 活动会话 {session!=0||standalone!=0} · 等待退出 {retiringWorker!=null}";
            if(!disposed && hostBusy!=null && module!=0 && nvTiming!=null){
                ulong* state=stackalloc ulong[2];
                nvTiming(0,state);
                output+=$" · Streamline 释放阶段 {state[0]}/5 · 结果 0x{state[1]:X}";
            }
            return output;
        }finally{Monitor.Exit(gate);}
    }
    private void ReleaseBudgetAdapter(){
        if(budgetAdapter!=null)budgetAdapter->Release();
        budgetAdapter=null;
    }
    private DXGI_QUERY_VIDEO_MEMORY_INFO ReadBudget(){
        if(!AdapterReady||AdapterLuid==0)return default;
        if(budgetAdapter==null||budgetLuid!=AdapterLuid){
            ReleaseBudgetAdapter();
            IDXGIFactory4* factory=null;
            var id=IID.IID_IDXGIFactory4;
            if(CreateDXGIFactory1(&id,(void**)&factory)<0||factory==null)return default;
            try{
                var luid=new LUID{LowPart=(uint)AdapterLuid,HighPart=(int)(AdapterLuid>>32)};
                IDXGIAdapter3* adapter=null;
                id=IID.IID_IDXGIAdapter3;
                if(factory->EnumAdapterByLuid(luid,&id,(void**)&adapter)<0||adapter==null)return default;
                budgetAdapter=adapter;
                budgetLuid=AdapterLuid;
            }finally{factory->Release();}
        }
        DXGI_QUERY_VIDEO_MEMORY_INFO info;
        if(budgetAdapter->QueryVideoMemoryInfo(0,(DXGI_MEMORY_SEGMENT_GROUP)0,&info)>=0)return info;
        ReleaseBudgetAdapter();
        return default;
    }

    // Run at framework boundaries, never inside a DLSS callback or GPU wait.
    internal void CheckBudget(StandaloneBridge? bridge,uint target,bool allowNrRelief,uint modelUs,bool lighting){
        long now=Environment.TickCount64;
        if(now<nextBudget&&Volatile.Read(ref budgetFault)==0)return;
        if(!Monitor.TryEnter(gate))return;
        try{
            if(!disposed)UpdateBudget(now,bridge,target,allowNrRelief,modelUs,lighting);
        }finally{Monitor.Exit(gate);}
    }
    private void UpdateBudget(long now,StandaloneBridge? bridge,uint target,bool allowNrRelief,uint modelUs,bool lighting){
        bool fault=Interlocked.Exchange(ref budgetFault,0)!=0;
        nextBudget=now+1000;
        bool idle=!fault&&memoryResume==null&&bridge==null&&NrPresent==null&&limitedBridge==null&&!Combined&&!Enabled&&!Changing&&
           !budget.Blocked&&budget.Level==0&&!DlssActive&&!IntelActive;
        if(idle&&!lighting&&budget.LightLevel==0)return;
        int before=budget.Level;
        bool blocked=budget.Blocked;
        var info=ReadBudget();
        lastMemoryRead=now;
        memorySample=info.Budget>0?((int)(info.CurrentUsage>>20),(int)(info.Budget>>20)):(-1,-1);
        int previousLight=budget.LightLevel;
        budget.ObserveLighting(now,info.CurrentUsage,info.Budget,DlssActive);
        if(lighting&&previousLight!=budget.LightLevel)
            log($"光照显存保护 · {previousLight} → {budget.LightLevel} · {info.CurrentUsage>>20}/{info.Budget>>20} MiB");
        if(idle)return;
        budget.Observe(now,info.CurrentUsage,info.Budget,DlssActive);
        if(fault)budget.Exhausted(now);
        uint width=frameBudget.InferenceWidth(bridge==null?0:budget.Width(target),target,
            bridge!=null&&allowNrRelief&&Combined&&InWorld,modelUs);
        if(bridge!=limitedBridge||budgetWidth!=width){
            if(bridge!=limitedBridge&&budgetWidth!=0)limitedBridge?.SetBudgetWidth(0);
            limitedBridge=bridge;
            budgetWidth=bridge!=null&&bridge.SetBudgetWidth(width)?width:0;
        }
        BudgetHostMissing=width!=0&&budgetWidth==0;
        BudgetStatus=$"显存 {info.CurrentUsage>>20}/{info.Budget>>20} MiB · NR 宽度上限 {budgetWidth} · 暂停补帧 {budget.Blocked}";
        if(before!=budget.Level||blocked!=budget.Blocked||fault)log(BudgetStatus);
        if(budget.Blocked&&(Combined||Enabled||DlssActive||IntelActive||fault))StopForMemory();
        else if(memoryResume is {} mode){
            if(flipBlocked||AdapterLuid!=memoryAdapter||Generates(ActiveMode)){
                CancelMemoryResume();
                return;
            }
            bool eligible=InWorld&&!Paused&&!ExclusiveOutput&&!Changing&&Rebuild==null&&
                PendingSettings==null&&retiringWorker==null&&flipCheck==null&&now>=AreaReadyAt&&
                (ActiveMode==OutputMode.Native||showing)&&GameForeground();
            if(!budget.ReadyToResume(now,info.CurrentUsage,info.Budget,DisplayWidth,DisplayHeight,eligible))return;
            RequestMode(mode);
            memoryRetried=true;
            log($"显存余量已稳定，尝试恢复 {mode}");
        }
    }

    private void StopForMemory(){
        bool plainFlip=ActiveMode==OutputMode.Flip;
        // Preserve only a working session. A failed start, trial or pending
        // edit must not turn into an unsolicited automatic start later.
        memoryResume=!memoryRetried&&!Changing&&PendingSettings==null&&!ExclusiveOutput&&
            !flipBlocked&&Rebuild==null&&
            (Combined&&!trialRequested&&confirmedGeneration||Enabled&&trialEnd==0&&total>0)
            ?ActiveMode:null;
        memoryAdapter=AdapterLuid;
        budget.ResetResume();
        CancelAutomaticFg();
        if(pendingMode is {} wanted&&Generates(wanted)){
            pendingMode=null;
            pendingTrial=false;
            resizeAfter=0;
        }
        // Switching this chain to plain frames retains DLSS-G resources.
        // Retire it instead, allowing normal Flip recovery on a clean chain.
        if(session!=0||Combined)CloseCombined();
        if(Enabled)Set(false);
        LastRequest=OutputMode.Native;
        if(plainFlip){
            // Even the fallback chain failed. Don't retry it every minute.
            Flip=false;
            flipBlocked=true;
            FlipNote("显存余量不足，已暂停 Flip，释放显存后可手动重试");
        }else ComboNote("显存余量不足，已暂停补帧");
    }
}
