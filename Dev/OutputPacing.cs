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
    internal uint Width(uint target)=>target<640?0:Level switch{1=>target*2/3,2=>target/2,_=>0};
    internal void Exhausted(long now){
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
    internal bool TryEarly(long now)=>now>=retryAt;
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
    private long probeMs,retryMs;
    private long pausedAt;
    internal volatile bool Resuming;
    internal float Cap {get;private set;}
    internal readonly GpuReserve Gpu=new();
    internal void Reset(){Cap=0;pausedAt=probeMs=retryMs=0;Resuming=false;spare=stable=overloaded=0;Gpu.Reset();}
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
            if(busy<3){overloaded=0;return;}
        }
        // At very low throughput hold the existing pacing floor while the
        // recovery policy checks for a sustained stall. Never cap to 6 FPS.
        if(completed<12 && busy<3){Reset();return;}
        if(busy>=3 && busy*10L>=completed+busy){
            spare=stable=0;
            // Half the inputs can already be lost during the first second
            // back. Only fast-track a severe shortfall on that first window.
            if(++overloaded<2&&!(resumed&&busy*4L>=completed+busy))return;
            float target=Math.Clamp(completed*980f/ms,24,360);
            Cap=Cap==0?target:Math.Min(Cap,target);
            overloaded=0;
            return;
        }
        overloaded=0;
        if(Cap==0)return;
        if(busy>0){spare=stable=0;return;}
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
            probeMs=3000;
            float step=Math.Min(12,Cap*(gpu<=65 ? .20f : .10f));
            Cap=Cap+step>=360?0:Cap+step;
            return;
        }
        if(++stable>=4){
            spare=stable=0;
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
    internal void Hold(){hot=cool=0;if(Cap==0)baseline=0;}
    internal void Reset(){Cap=baseline=0;hot=cool=0;}
    internal void Observe(bool enabled,long completed,long ms,int gpu,float serviceMs){
        if(!enabled||ms is <800 or >1600||completed<12||!float.IsFinite(serviceMs)||serviceMs<=0){
            Reset();return;
        }
        float fps=completed*1000f/ms;
        float occupied=serviceMs*fps/1000;
        if(Cap==0){
            bool saturated=gpu>=96 ? occupied>=.85f : gpu<0 && occupied>=1.03f;
            if(!saturated||fps<28){hot=0;baseline=0;return;}
            baseline=hot==0?fps:(baseline+fps)*.5f;
            if(++hot>=(gpu<0?4:2)){
                Cap=Math.Clamp(baseline*.94f,27,360);
                hot=0;
            }
            return;
        }
        // Never compound a reduction by measuring our own capped rate.
        // A much slower scene needs a fresh baseline, not a stale ceiling.
        if(fps<Cap*.85f){Reset();return;}
        // A paced producer drains the queue even when the GPU is still busy.
        // A short reuse wait alone must not release the cap that caused it.
        bool spare=gpu<0?occupied<.65f:gpu<85;
        if(!spare){cool=0;return;}
        bool idle=gpu is >=0 and <75 && occupied<.65f;
        int required=gpu<0?6:idle?2:3;
        if(++cool<required)return;
        cool=0;
        if(idle||Cap>=baseline*.97f)Reset();
        else Cap=baseline*.98f;
    }
}

// The native watchdog detects no progress. A compositor can also advance at
// a trickle while almost every source frame is rejected by the worker.
internal enum CongestionAction { None, Drain, Rebuild, Original }
internal sealed class OutputCongestion
{
    int consecutive,attempts;
    long eligibleAt,lastAttempt,previous;
    internal void Start(long now){
        consecutive=0;
        previous=0;
        eligibleAt=Math.Max(now+2500,lastAttempt+7000);
    }
    internal CongestionAction Observe(long now,long ms,bool eligible,long inputs,long completed,long outputs,
        int busy,int missed,double? presentMs,double workerMs,bool stopPending=false){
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
        bool delayed=presentMs>=55 || workerMs>=(presentMs.HasValue?150:100);
        bool stalled=eligible && now>=eligibleAt && ms is >=800 and <=1600 &&
            completed>=0 && outputs>=0 && busy<=missed && missed<=inputs &&
            busy*5L>=inputs*2 && busy*5L>=missed*4L && delayed && (outputDeficit||sourceDeficit);
        if(!stalled){consecutive=0;return CongestionAction.None;}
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
