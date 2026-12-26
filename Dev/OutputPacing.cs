using System.Numerics;

namespace FramePerfect;

// One DXGI local-memory sample per second, scoped to the render adapter.
// Levels are ceilings on inference width, never writes to the saved profile.
internal sealed class VideoBudget
{
    int warm,hot,over,cool,safe,lowReserve;
    long last,blockedUntil;
    internal int Level {get;private set;}
    internal bool Blocked {get;private set;}
    internal bool AvoidRebuild=>Blocked||hot>0||warm>=3;
    private long resumeSample;
    private int resumeCount;
    // Releasing the proxy itself can clear Blocked while another client
    // still holds most of the adapter budget. Require fresh foreground
    // readings with room for the output resources and SDK working set.
    internal bool ReadyToResume(long now,ulong usage,ulong capacity,uint width,uint height,bool eligible){
        if(!eligible||AvoidRebuild||width==0||height==0||capacity==0||usage==0||
           usage>=capacity*.80||capacity-usage<Math.Max(1280UL<<20,256UL*width*height)){
            ResetResume();
            return false;
        }
        if(resumeCount!=0&&now-resumeSample is <900 or >2500)resumeCount=0;
        resumeSample=now;
        return ++resumeCount>=5;
    }
    internal void ResetResume(){resumeCount=0;resumeSample=0;}
    // Lighting can run alone. Its earlier thresholds must never trip
    // Streamline retirement or change the NR resolution.
    internal int LightLevel {get;private set;}
    private int lightWarm,lightCool;
    private long lightSample;
    internal void ObserveLighting(long now,ulong usage,ulong budget,bool streamline=false){
        if(now-lightSample>2500)lightWarm=lightCool=0;
        if(budget==0||usage==0){
            lightWarm=lightCool=0;
            if(now-lightSample>15000)LightLevel=0;
            return;
        }
        lightSample=now;
        double ratio=(double)usage/budget;
        var free=budget-Math.Min(usage,budget);
        lightWarm=ratio>=.88&&free<=(1024UL<<20)?lightWarm+1:0;
        if(ratio>=.97||(streamline&&ratio>=.94&&free<=(450UL<<20)))LightLevel=2;
        else if(lightWarm>=2)LightLevel=Math.Max(LightLevel,1);
        // Freeing maps does not immediately prove that they will fit again.
        lightCool=LightLevel>0&&ratio<.80?lightCool+1:0;
        if(lightCool>=20){LightLevel--;lightCool=0;}
    }

    internal uint Width(uint target)=>target<640?0:Level switch{1=>target*2/3,2=>target/2,_=>0};
    internal void Exhausted(long now){
        ResetResume();
        Level=2;
        Blocked=true;
        blockedUntil=now+10000;
        cool=safe=0;
    }
    internal void Observe(long now,ulong usage,ulong budget,bool streamline=false){
        if(last!=0&&now-last>2500)warm=hot=over=cool=safe=lowReserve=0;
        if(budget==0){
            warm=hot=over=cool=safe=lowReserve=0;
            if(now-last>15000&&now>=blockedUntil){Blocked=false;Level=0;}
            return;
        }
        last=now;
        double ratio=(double)usage/budget;
        warm=ratio>=.92?warm+1:0;
        hot=ratio>=.97?hot+1:0;
        over=usage>=budget?over+1:0;
        // Streamline can reject even the Off call once the local budget is
        // exhausted. Allow isolated spikes but keep room to retire its chain.
        var free=budget-Math.Min(usage,budget);
        lowReserve=streamline&&ratio>=.94&&free<=(320UL<<20)?lowReserve+1:0;
        safe=ratio<.90?safe+1:0;
        cool=ratio<.84?cool+1:0;
        if(over>0||hot>=2)Level=2;
        else if(warm>=3&&Level==0)Level=1;
        if(!Blocked&&(over>=5||lowReserve>=3||(streamline&&over>=2)))Exhausted(now);
        if(Blocked&&now>=blockedUntil&&safe>=5)Blocked=false;
        if(!Blocked&&cool>=20&&Level>0){Level--;cool=0;}
    }
}

// The cached Streamline option is an acknowledgement, not a measurement.
// A run of actual x2 presents is distinct from a mix of x1 and x3.
internal struct CudaMultiplierRecovery
{
    private int windows,previous;
    private bool tried;
    internal int Observed=>windows>=3?previous:0;
    internal void Hold(){windows=previous=0;}
    internal bool Observe(int requested,int applied,int limit,bool eligible,bool safe,long ms,
                          long completed,ulong attempts,ulong mix){
        int actual=0;
        if(eligible&&requested is 3 or 4&&applied==requested&&limit>=requested&&
           ms is >=800 and <=1600&&completed>=10&&Math.Abs((long)attempts-completed)<=1){
            for(int n=2;n<requested;n++){
                long hits=(long)((mix>>(16*(n-1)))&0xffff);
                if(hits<=completed+1&&hits*100>=completed*97){actual=n;break;}
            }
        }
        if(actual==0){Hold();return false;}
        windows=previous==actual?Math.Min(4,windows+1):1;
        previous=actual;
        if(tried||windows<4||!safe)return false;
        tried=true;
        return true;
    }
}

internal struct CameraContinuity
{
    private Vector3 forward, position;
    private bool valid;

    internal bool Observe(in Matrix4x4 view)
    {
        // Rigid row-vector view matrix. Invert translation without a full inverse.
        var direction=new Vector3(view.M13,view.M23,view.M33);
        var eye=Vector3.TransformNormal(-view.Translation,Matrix4x4.Transpose(view));
        bool cut=valid&&(Vector3.Dot(direction,forward)<.5f||Vector3.DistanceSquared(position,eye)>400f);
        forward=direction;position=eye;valid=true;
        return cut;
    }
}

// A missed early token still falls back on the output worker for that frame.
// After repeated misses, stay there instead of oscillating on every other frame.
internal sealed class ReflexPlacement
{
    private long retryAt;
    private int misses;
    internal bool TryEarly(long now,bool workerOnly=false)
    {
        if(!workerOnly)return now>=retryAt;
        Reset();
        return false;
    }
    internal void Reset(){retryAt=0;misses=0;}
    internal void Report(bool success,long now)
    {
        if(success){Reset();return;}
        if(++misses>=3){
            retryAt=now+250;
            misses=0;
        }
    }
}

// Constrain unified output when the output queue repeatedly rejects input.
// Recover gradually, without multiplying the measured rate by the FG multiplier.
internal sealed class QueuePressure
{
    private int overloaded, stable, spare;
    private uint lossWindows;
    private long probeMs,retryMs;
    // The last ceiling below a raise, and how long to wait before raising
    // again once that raise brought the losses back.
    private float raisedFrom;
    // Losses that ignore the ceiling have another cause. Stop at 85% of the
    // rate where they started instead of walking down to the 24 FPS floor.
    private float mildFloor;
    private long hold,backoff,calm;
    private long pausedAt;
    internal volatile bool Resuming;
    internal float Cap {get;private set;}
    internal readonly GpuReserve Gpu=new();
    internal void Reset(){
        Cap=0;pausedAt=probeMs=retryMs=0;hold=backoff=calm=0;raisedFrom=mildFloor=0;
        Resuming=false;spare=stable=overloaded=0;lossWindows=0;Gpu.Reset();
    }
    private void Penalize(){
        backoff=backoff==0?8000:Math.Min(60000,backoff*2);
        hold=backoff;
        calm=0;
        raisedFrom=0;
        lossWindows=0;
    }
    // Keep the learned ceilings, never the consecutive pressure/relief votes.
    // A drain, change of area or long absence needs a new baseline.
    internal bool ChangeFocus(bool background,long now,bool eligible,long areaReadyAt){
        if(!eligible||now<areaReadyAt||(!background&&
            (pausedAt==0||pausedAt<areaReadyAt||now-pausedAt>60000))){
            Reset();
            return false;
        }
        pausedAt=background?now:0;
        Resuming=!background;
        Hold();
        return true;
    }
    private void Hold(){
        spare=stable=overloaded=0;
        lossWindows=0;
        probeMs=0;
        Gpu.Hold();
    }
    internal float Limit(float fps){
        if(Cap>0)fps=fps==0?Cap:Math.Min(fps,Cap);
        float gpu=Gpu.Cap;
        return gpu==0?fps:fps==0?gpu:Math.Min(fps,gpu);
    }
    // Partial windows on both sides of a fallback don't measure FG capacity.
    internal static bool UiWindow(int previous,int current,bool triggered){
        static bool Guard(int status)=>status is 13 or 14 or 16 or 17 or 18 or 20 or 21 or 22;
        return triggered||Guard(previous)||Guard(current);
    }
    internal void Observe(bool eligible,long completed,int busy,long ms,bool guarded=false,
        int gpu=-1,float serviceMs=0,int missed=0)
    {
        bool resumed=Resuming;
        Resuming=false;
        if(!eligible||ms is <800 or >1600||completed<=0){Reset();return;}
        // Back off accelerated probes after one brings the queue under pressure again.
        if(retryMs>0)retryMs=Math.Max(0,retryMs-ms);
        if(probeMs>0&&busy>0){retryMs=8000;probeMs=0;}
        probeMs=Math.Max(0,probeMs-ms);
        // Still tighten for actual queue pressure. Never treat passthrough
        // as evidence that the worker can sustain a higher input rate.
        if(guarded){
            Gpu.Hold();
            spare=stable=0;
            lossWindows=0;
            if(busy<3){overloaded=0;return;}
        }
        // At very low throughput hold the existing pacing floor while the
        // recovery policy checks for a sustained stall. Never cap to 6 FPS.
        if(completed<12 && busy<3){Reset();return;}
        bool severe=busy>=3 && busy*10L>=completed+busy;
        if(severe){
            spare=stable=0;
            // Half the inputs can already be lost during the first second
            // back. Only fast-track a severe shortfall on that first window.
            if(++overloaded>=2||resumed&&busy*4L>=completed+busy){
                float target=Math.Clamp(completed*980f/ms,24,360);
                Cap=Cap==0?target:Math.Min(Cap,target);
                overloaded=0;
                lossWindows=0;
                mildFloor=0;
                if(raisedFrom>0)Penalize();
                return;
            }
        }else overloaded=0;
        if(Cap==0)return;
        hold=Math.Max(0,hold-ms);
        // #16: a short throttle can leave a clean second between bursts.
        // Three lossy windows in six warrant a step down, but that throttled
        // completion rate is not a new estimate of sustained capacity.
        bool loss=!guarded&&busy>=2&&busy*40L>=completed+busy;
        lossWindows=((lossWindows<<1)|(loss?1u:0u))&63;
        if(loss){
            spare=stable=0;
            calm=0;
            if(BitOperations.PopCount(lossWindows)<3)return;
            bool continuous=(lossWindows&7)==7&&!severe;
            // Give an intermittent drop time to take effect. Three successive
            // deficits still use the sustained-loss path without this delay.
            if(!continuous&&hold>0)return;
            lossWindows=0;
            if(mildFloor==0)mildFloor=Math.Max(24,continuous?completed*850f/ms:Cap*.85f);
            float target=Math.Max(raisedFrom,continuous?completed*980f/ms:Cap*.96f);
            target=Math.Max(mildFloor,Math.Min(Cap*.98f,target));
            if(target>=Cap)return;
            Cap=target;
            Penalize();
            return;
        }
        if(busy>0){spare=stable=0;return;}
        if(hold==0&&(calm+=ms)>=30000){backoff=0;raisedFrom=mildFloor=0;}
        float fps=completed*1000f/ms;
        if(gpu>=96&&serviceMs*Cap>=850&&fps>=Cap*.85f){spare=stable=0;return;}
        // A drained queue at the 24 FPS floor used to take ~96 seconds to
        // recover to 60. Require two clean, cap-bound windows with both GPU
        // and worker headroom. Never estimate capacity from generated frames.
        bool room=!resumed&&missed==0&&retryMs==0&&gpu is >=0 and <=80&&serviceMs>0&&
            serviceMs*Cap<600&&fps>=Cap*.90f&&fps<=Cap*1.10f;
        spare=room?spare+1:0;
        if(spare>=2){
            spare=stable=0;
            lossWindows=0;
            probeMs=3000;
            float step=Math.Min(12,Cap*(gpu<=65 ? .20f : .10f));
            raisedFrom=Cap;
            Cap=Cap+step>=360?0:Cap+step;
            return;
        }
        if(hold>0&&fps>=Cap*.85f){stable=0;return;}
        if(++stable>=4){
            spare=stable=0;
            lossWindows=0;
            raisedFrom=Cap;
            Cap=fps<Cap*.85f||Cap>=345?0:Cap*1.04f;
        }
    }
}

// Input reuse latency includes scheduling and synchronization. Corroborate it
// with GPU engine usage, or require stronger sustained evidence without PDH.
internal sealed class GpuReserve
{
    internal volatile float Cap;
    private int hot,cool;
    private float baseline;
    // Releasing a cap that is still needed saturates the GPU again seconds
    // later. After that, hold longer each time and only open it in steps.
    private long hold,backoff,open=long.MaxValue/2;
    private bool raised;
    internal void Hold(){hot=cool=0;if(Cap==0)baseline=0;}
    internal void Reset(){Release();hold=backoff=0;open=long.MaxValue/2;}
    private void Release(){Cap=baseline=0;hot=cool=0;raised=false;open=0;}
    private void Penalize(){
        backoff=backoff==0?8000:Math.Min(60000,backoff*2);
        hold=backoff;
    }
    internal void Observe(bool enabled,long completed,long ms,int gpu,float serviceMs){
        if(!enabled||ms is <800 or >1600||completed<12||!float.IsFinite(serviceMs)||serviceMs<=0){
            Reset();return;
        }
        float fps=completed*1000f/ms;
        float occupied=serviceMs*fps/1000;
        bool saturated=gpu>=96 ? occupied>=.85f : gpu<0 && occupied>=1.03f;
        int confirm=gpu<0?4:2;
        hold=Math.Max(0,hold-ms);
        if(Cap==0){
            if(open<long.MaxValue/2&&(open+=ms)>=60000)backoff=0;
            if(!saturated||fps<28){hot=0;baseline=0;return;}
            baseline=hot==0?fps:(baseline+fps)*.5f;
            if(++hot>=confirm){
                if(open<15000)Penalize();
                Cap=Math.Clamp(baseline*.94f,27,360);
                hot=0;
            }
            return;
        }
        // Only a ceiling we raised ourselves may be tightened again. Never
        // compound a reduction by measuring our own capped rate.
        if(raised&&saturated){
            cool=0;
            if(++hot<confirm)return;
            Penalize();
            baseline=fps;
            Cap=Math.Clamp(fps*.94f,27,360);
            raised=false;hot=0;
            return;
        }
        hot=0;
        // A much slower scene needs a fresh baseline, not a stale ceiling.
        if(fps<Cap*.85f){Release();return;}
        // A paced producer drains the queue even when the GPU is still busy.
        // A short reuse wait alone must not release the cap that caused it.
        bool spare=gpu<0?occupied<.65f:gpu<85;
        bool idle=gpu is >=0 and <75 && occupied<.65f;
        // Far below what a needed cap leaves behind: the scene itself changed.
        bool light=idle&&gpu<=55;
        if(!spare||hold>0&&!light){cool=0;return;}
        int required=gpu<0?6:idle?2:3;
        if(++cool<required)return;
        cool=0;
        bool binding=fps>=Cap*.92f;
        bool lighter=backoff==0&&(gpu<0?Cap>=baseline*.97f:light);
        if(!binding||lighter||Cap>=baseline*1.2f||Cap>=345){Release();return;}
        if(!idle&&Cap<baseline*.97f){Cap=baseline*.98f;return;}
        Cap=Math.Min(360,Math.Max(baseline,Cap)*1.08f);
        raised=true;
    }
}

// One producer under the output gate. The limiter and the lighting panel
// only read published ceilings. No waits, GPU queries or allocations per frame.
internal sealed class FrameBudget
{
    private int attempts,rejected,hot,cool,backoff,slowSource,criticalSource;
    internal bool SourceStarved=>slowSource>=2;
    private long start,until,probeAt,resumedAt,nextScale;
    private volatile float burst;
    internal float MinBurstCap {get;private set;}
    internal volatile int Level;
    internal volatile bool Bypass;
    private bool sampling,previousBurst;
    private bool nrLimited;
    internal bool ScaleRequested {get;private set;}

    // The game's unlocked controller walks the current range in 9/18-line
    // steps. Never change bounds, override its pending work or request a rebuild.
    internal static ushort ScaleHint(uint output,uint render,ushort applied,ushort pending,ushort min,ushort max){
        if(output<720||render!=applied||pending!=applied||min<360||min>=applied||applied>max||max>output)
            return 0;
        int steps=Math.Min((applied-min)/18,applied/180);
        return steps>0?(ushort)(applied-steps*18):(ushort)0;
    }

    internal uint InferenceWidth(uint memoryLimit,uint target,bool allowed,uint modelUs){
        if(!allowed||Level<2||target<640)nrLimited=false;
        else if(modelUs>=4000)nrLimited=true;
        // Once reduced, cheaper inference is not evidence of spare capacity.
        if(!nrLimited)return memoryLimit;
        uint cap=target*2/3;
        return memoryLimit==0?cap:Math.Min(memoryLimit,cap);
    }

    internal void Hold(){
        hot=cool=attempts=rejected=slowSource=criticalSource=0;
        start=0;
        sampling=previousBurst=false;
        ScaleRequested=false;
        burst=MinBurstCap=0;
    }
    internal void Reset(){
        Hold();
        Bypass=false;
        nrLimited=false;
        Level=backoff=0;
        probeAt=resumedAt=0;
    }
    internal void Record(long now,bool busy,float queueCap=0){
        if(!sampling)return;
        long elapsed=now-start;
        if(start==0||elapsed>400){
            attempts=rejected=0;
            previousBurst=false;
            start=now;
            return;
        }
        attempts++;
        if(busy)rejected++;
        if(elapsed<200)return;
        // A single late frame is already handled by the bridge's history reset.
        // Two or more real rejections can warrant brief producer backpressure.
        bool congested=rejected>=2&&rejected*6>=attempts&&attempts-rejected>=4;
        if(congested){
            // The first 200 ms of a transient stall used to turn an established
            // 81 FPS ceiling into 27 FPS for 600 ms. Give the queue one sample
            // to drain before using the full reduction for sustained pressure.
            bool first=queueCap>0&&!previousBurst;
            float target=Math.Max(24,900f*(attempts-rejected)/elapsed);
            burst=first?Math.Max(queueCap*.9f,target):target;
            if(MinBurstCap==0||burst<MinBurstCap)MinBurstCap=burst;
            Volatile.Write(ref until,now+(first?250:600));
        }
        previousBurst=congested;
        start=now;
        attempts=rejected=0;
    }
    internal float Limit(long now,float fps){
        if(now>=Volatile.Read(ref until))return fps;
        float cap=burst;
        return cap<=0?fps:fps<=0?cap:Math.Min(fps,cap);
    }

    internal void Observe(long now,long ms,bool eligible,long inputs,long real,long outputs,
        int busy,int missed,int gpu,double reuseMs,bool canBypass=true,bool adaptiveAboveFloor=false,
        double? producerWaitMs=null){
        MinBurstCap=0;
        if(Bypass)return;
        if(!eligible||ms is <800 or >1600||inputs<=0||real<=0||outputs<=real){
            Hold();
            return;
        }
        // While adaptive MFG still has a cheaper multiplier, give the worker
        // the first 200 ms response. Do not cut production at the same time.
        if(adaptiveAboveFloor){Hold();return;}
        sampling=true;
        // Reuse is measured at the worker fence. A high board load on its
        // own, a CPU stall or a missing HUD pair cannot authorize a bypass.
        bool deficit=gpu is >=95 and <=100&&busy>=3&&busy<=missed&&missed<=inputs&&
            busy*5L>=inputs&&busy*5L>=missed*4L&&real*5<=inputs*4&&real*1000<ms*40&&
            outputs*2<=inputs*3&&reuseMs*inputs>=ms*.9;
        hot=deficit?Math.Min(7,hot+1):0;
        // The producer can starve the worker without filling its queue.
        // Other bridges only report reuse latency, so require higher load.
        bool waiting=producerWaitMs is double wait
            ? wait>=ms*.45&&gpu>=(SourceStarved?85:90)&&gpu<=100
            : reuseMs*real>=ms*.8&&gpu is >=96 and <=100;
        bool slow=waiting&&inputs*1000<ms*24&&real*1000<ms*24&&
            missed==busy&&busy*3<=inputs&&reuseMs*real>=ms*.6;
        slowSource=slow?Math.Min(7,slowSource+1):0;
        criticalSource=slow&&inputs*1000<ms*15&&real*1000<ms*15?Math.Min(7,criticalSource+1):0;
        int stress=Math.Max(hot,slowSource);
        if(stress>=2)Level=Math.Max(Level,1);
        if(stress>=4)Level=2;
        ScaleRequested=stress==5&&now>=nextScale;
        if(ScaleRequested)nextScale=now+30000;
        if((hot>=7||criticalSource>=7)&&canBypass){
            backoff=resumedAt!=0&&now-resumedAt<30000?Math.Min(4,backoff+1):0;
            probeAt=now+(5000L<<backoff);
            Bypass=true;
            Hold();
            return;
        }
        bool spare=!slow&&missed<=inputs/50&&outputs*10>=inputs*17&&
            (gpu is >=0 and <88||real*1000>=ms*55&&gpu<95||real*1000>=ms*75);
        cool=spare&&Level>0?cool+1:0;
        if(cool>=10){Level--;cool=0;}
    }

    internal void ObservePlain(long now,long ms,bool eligible,long outputs,int missed,int gpu){
        if(!Bypass)return;
        // A capped game may never reach 60. Uncapped rendering can saturate
        // the GPU even after the expensive scene has ended.
        bool spare=eligible&&ms is >=800 and <=1600&&missed<=outputs/25&&
            (outputs*1000>=ms*48||(gpu is >=0 and <90&&outputs*1000>=ms*26));
        cool=spare&&now>=probeAt?cool+1:0;
        if(cool<3)return;
        Hold();
        resumedAt=now;
        Bypass=false;
    }
}

// The native watchdog detects no progress. A compositor can also advance at
// a trickle while almost every source frame is rejected by the worker.
internal enum CongestionAction { None, Drain, Rebuild, Original }
internal sealed class OutputCongestion
{
    int consecutive,attempts;
    internal bool SuspectCuda {get;private set;}
    internal void NewSession()=>SuspectCuda=false;
    long eligibleAt,lastAttempt,previous;
    internal void Start(long now){
        consecutive=0;
        previous=0;
        eligibleAt=Math.Max(now+2500,lastAttempt+7000);
    }
    internal CongestionAction Observe(long now,long ms,bool eligible,long inputs,long completed,long outputs,
        int busy,int missed,double? presentMs,double workerMs,bool stopPending=false,int cudaMultiplier=0,int gpu=-1){
        if(previous!=0&&now-previous is <800 or >1600)consecutive=0;
        previous=now;
        // A x2..x4 stream can submit as many frames as the game offers even
        // when the worker loses half the originals. realCount advances once
        // per completed input on every backend, independently of FG output.
        bool outputDeficit=inputs*1000>=10*ms && busy>=5 && outputs*100<=inputs*85;
        bool sourceDeficit=inputs*1000>=6*ms && busy>=3 &&
            completed*1000<24*ms && completed*100<=inputs*65;
        // NV Present can finish quickly while waiting for input reuse takes
        // most of the frame. A missing timing sample is not a fast Present.
        // A retained CUDA proxy can report four presents for each original
        // after accepting x2. Require actual queue losses as well. Neither a
        // low source rate nor the SDK counter alone proves a stalled queue.
        bool cuda=cudaMultiplier is >=2 and <=4;
        bool excess=outputs>completed*cudaMultiplier+Math.Max(3,completed/2);
        bool stuckCuda=cuda&&sourceDeficit&&completed>0&&presentMs is >=0 and <20&&
            workerMs>=70&&(excess||gpu is >=0 and <75&&workerMs>=80&&completed*1000<18*ms);
        bool delayed=stuckCuda||presentMs>=55||workerMs>=(presentMs.HasValue?150:100);
        bool stalled=eligible && now>=eligibleAt && ms is >=800 and <=1600 &&
            completed>=0 && outputs>=0 && busy<=missed && missed<=inputs &&
            busy*5L>=inputs*2 && busy*5L>=missed*4L && delayed && (outputDeficit||sourceDeficit);
        if(!stalled){consecutive=0;return CongestionAction.None;}
        if(cuda&&consecutive>=1)SuspectCuda=true;
        // Alternating above/below the manual stop threshold must not clear
        // persistent pressure. Defer action until the pending stop resolves.
        if(++consecutive<3 || stopPending)return CongestionAction.None;
        consecutive=0;
        if(now-lastAttempt>60000)attempts=0;
        lastAttempt=now;
        eligibleAt=now+7000;
        return ++attempts switch {1=>CongestionAction.Drain,2=>CongestionAction.Rebuild,_=>CongestionAction.Original};
    }
    internal void Rebuilt(long now){
        attempts=Math.Max(attempts,2);
        lastAttempt=now;
    }
}
