using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FramePerfect;

// One wait per framework update. Never wait in a DXGI callback or the FG worker.
internal sealed class OriginalFrameLimiter : IDisposable
{
    private SafeWaitHandle? timer;
    private long next;
    private float previous;
    private volatile float ratio;
    internal volatile float Current;

    [DllImport("kernel32.dll", ExactSpelling=true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes,nint name,uint flags,uint access);
    [DllImport("kernel32.dll")]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer,ref long due,int period,nint callback,nint arg,bool resume);
    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeWaitHandle timer,uint timeout);

    internal void ResetSample() => ratio=0;

    // Use whole sampling windows. Ignore startup, and stop targeting if FG stalls.
    // Limit compensation to 25% so backpressure cannot double the requested load.
    internal void Observe(long originals,long submitted)
    {
        if(originals<10 || submitted<=originals){ ResetSample(); return; }
        var measured=Math.Clamp((float)submitted/originals,1.6f,2f);
        if(measured>1.97f)measured=2;
        var before=ratio;
        ratio=before==0 ? measured : before+(measured-before)*.35f;
    }

    internal float Resolve(Configuration settings,bool generating)
    {
        var cap=settings.LimitOriginal?Math.Clamp(settings.OriginalLimit,30,360):0;
        float factor=ratio;
        if(!generating||!settings.AdaptiveOutput||factor==0)return cap;
        float adaptive=Math.Clamp(settings.OutputTarget,60,480)/factor;
        return cap==0?adaptive:Math.Min(adaptive,cap);
    }

    internal void Pace(float fps)
    {
        if(fps<=0){next=0;Current=0;return;}
        Current=fps;
        long period=(long)(Stopwatch.Frequency/(double)fps);
        long now=Stopwatch.GetTimestamp();
        if(next==0 || Math.Abs(previous-fps)>.5f)next=now;
        previous=fps;
        long remaining=next-now;
        if(remaining>0)
        {
            timer??=CreateWaitableTimerExW(0,0,2,0x100002); // high resolution, synchronize + modify
            long due=-Math.Max(1,remaining*10_000_000/Stopwatch.Frequency);
            if(timer.IsInvalid || !SetWaitableTimer(timer,ref due,0,0,0,false) ||
               WaitForSingleObject(timer,40)==uint.MaxValue)
                Thread.Sleep((int)Math.Clamp((-due+9999)/10000,1,34));
            now=Stopwatch.GetTimestamp();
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
        float fps=Limiter.Resolve(settings,(Combined&&showing)||Enabled);
        if(fps>0)
        {
            GetWindowThreadProcessId(GetForegroundWindow(),out uint pid);
            if(pid!=Environment.ProcessId)fps=0;
        }
        Limiter.Pace(fps);
    }
}
