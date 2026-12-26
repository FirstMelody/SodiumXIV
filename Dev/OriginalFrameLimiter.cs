using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FramePerfect;

// One deadline per original frame, checked after driver pacing. Never wait in a DXGI callback or the FG worker.
internal sealed class OriginalFrameLimiter : IDisposable
{
    private SafeWaitHandle? timer;
    private long next;
    private long previousPeriod;
    private volatile float ratio;
    internal float SubmissionRatio=>ratio;
    private long waited,totalWaited;
    internal long TotalWaited=>Interlocked.Read(ref totalWaited);
    private int spareWindows;
    private volatile int probe;
    private long nextProbe;
    // The target/factor cap can hide a faster scene indefinitely. Only open
    // one step of headroom after sustained, measured idle time at the limiter.
    internal void ProbeCapacity(bool adaptive,int level,int target,int busy,long now){
        long idle=Interlocked.Exchange(ref waited,0);
        if(!adaptive||level<=2||busy>0||Current<=0||Math.Abs(Current*level-target)>target*.04f){
            spareWindows=probe=0;
            return;
        }
        if(probe!=0){probe=0;return;}
        if(idle<Stopwatch.Frequency/4){spareWindows=0;return;}
        if(++spareWindows>=3&&now>=nextProbe){
            probe=level-1;
            nextProbe=now+15000;
            spareWindows=0;
        }
    }
    internal volatile float Current;
    internal volatile bool Background;
    internal const int MinBackground=5,MaxBackground=120;
    // Older serialized output presets have no background value.
    internal static int ClampBackground(int value)=>value==0?30:Math.Clamp(value,MinBackground,MaxBackground);
    internal static float WindowCap(Configuration settings,bool foreground,bool hidePending,float foregroundCap)=>
        foreground?foregroundCap:settings.LimitBackground&&!hidePending?ClampBackground(settings.BackgroundLimit):0;

    [DllImport("kernel32.dll", ExactSpelling=true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes,nint name,uint flags,uint access);
    [DllImport("kernel32.dll")]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer,ref long due,int period,nint callback,nint arg,bool resume);
    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeWaitHandle timer,uint timeout);

    internal void ResetSample(bool keepRatio=false){
        if(!keepRatio)ratio=0;
        probe=spareWindows=0;nextProbe=0;Interlocked.Exchange(ref waited,0);
    }

    // Measure the multiplier of accepted frames. A missed input is not a lower FG
    // multiplier. Raising the source cap under backpressure makes the queue less stable.
    internal void ObserveWindow(long accepted,long submitted,int skipped)
    {
        // Keep the last estimate for partial busy windows, never for a stalled output.
        if(skipped>0 && accepted is >0 and <10 && submitted>0)return;
        if(accepted<10 || submitted<=accepted){ResetSample();return;}
        float measured=Math.Clamp((float)submitted/accepted,1.6f,4f);
        if(Math.Abs(measured-MathF.Round(measured))<.03f)measured=MathF.Round(measured);
        float before=ratio;
        if(skipped>0)measured=Math.Max(measured,before>0?before:2f);
        ratio=before==0 ? measured : before+(measured-before)*.35f;
    }

    internal float Resolve(Configuration settings,bool generating,int target)
    {
        var cap=settings.LimitOriginal?Math.Clamp(settings.OriginalLimit,30,360):0;
        float factor=ratio;
        if(!generating||factor==0||(!settings.AdaptiveOutput&&!settings.FollowRefresh))return cap;
        if(settings.PreferStreamline&&settings.PreferFlip&&settings.FgMultiplier>2)
            factor=Math.Min(factor,Math.Clamp(settings.FgMultiplier,2,4));
        int test=probe;
        if(test>0)factor=Math.Min(factor,test);
        float adaptive=Math.Clamp(target,24,480)/factor;
        return cap==0?adaptive:Math.Min(adaptive,cap);
    }

    internal static long Retarget(long deadline,long previousPeriod,long period,long now) =>
        deadline==0 ? now : Math.Min(now+period,deadline-previousPeriod+period);

    internal void Pace(float fps)=>PaceUntil(fps,null);

    // A 5 FPS deadline can be 200 ms away. Check for foreground return
    // during long background waits without running a second timing loop.
    internal void PaceUntil(float fps,Func<bool>? resumed)
    {
        Background=resumed!=null&&fps>0;
        long now=Stopwatch.GetTimestamp();
        // Anchor the first protected frame to the last uncapped frame start.
        // Retarget subtracts time already spent rendering or in driver waits.
        if(fps<=0){next=now;previousPeriod=0;Current=0;return;}
        Current=fps;
        long period=(long)(Stopwatch.Frequency/(double)fps);
        // Retarget the existing deadline instead of granting a free frame every
        // time the adaptive estimate changes. Preserve the small drift correction.
        next=Retarget(next,previousPeriod,period,now);
        previousPeriod=period;
        long remaining=next-now;
        if(remaining>0)
        {
            timer??=CreateWaitableTimerExW(0,0,2,0x100002); // high resolution, synchronize + modify
            long due=-Math.Max(1,remaining*10_000_000/Stopwatch.Frequency);
            bool scheduled=!timer.IsInvalid&&SetWaitableTimer(timer,ref due,0,0,0,false);
            while(remaining>0){
                uint ms=(uint)((remaining*1000+Stopwatch.Frequency-1)/Stopwatch.Frequency);
                uint timeout=scheduled?ms+2:ms;
                if(resumed!=null)timeout=Math.Min(timeout,16u);
                if(scheduled){
                    uint result=WaitForSingleObject(timer,timeout);
                    if(result==0)break;
                    if(result!=258)scheduled=false; // WAIT_TIMEOUT is normal during a background wait.
                }else Thread.Sleep((int)timeout);
                if(resumed?.Invoke()==true){
                    next=Stopwatch.GetTimestamp();previousPeriod=0;Current=0;Background=false;
                    return;
                }
                remaining=next-Stopwatch.GetTimestamp();
            }
            long end=Stopwatch.GetTimestamp();
            if(!Background){
                Interlocked.Add(ref waited,end-now);
                Interlocked.Add(ref totalWaited,end-now);
            }
            now=end;
        }
        // Preserve average cadence for small timer errors. Never catch up after a long frame.
        next=Math.Max(next,now-period/16)+period;
    }
    public void Dispose()=>timer?.Dispose();
}

internal sealed unsafe partial class FrameGeneration
{
    internal readonly OriginalFrameLimiter Limiter=new();
    internal void LimitOriginalFrame(Configuration settings)
    {
        bool pacing=Combined&&!Paused&&(showing||pressure.Resuming);
        float fps=Limiter.Resolve(settings,InWorld&&(pacing||Enabled),OutputSettings.ResolveTarget(settings,OutputSettings.CachedRefreshTarget()));
        if(settings.BalanceFsrQueue&&pacing&&!PlainFrames)
            fps=frameBudget.Limit(Environment.TickCount64,pressure.Limit(fps));
        if(fps<=0&&!settings.LimitBackground){Limiter.Pace(0);return;}
        // Paused also covers a queue drain. Consult the game HWND directly
        // and let OutputTick hide a newly unfocused popup before throttling.
        bool foreground=GameForeground();
        fps=OriginalFrameLimiter.WindowCap(settings,foreground,session!=0&&!Paused,fps);
        Limiter.PaceUntil(fps,!foreground&&fps>0?GameForeground:null);
    }
}
