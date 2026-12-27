namespace FramePerfect;

// Without a frame boundary the NVIDIA driver can apply the same cap at
// every D3D11 Present, including each of Dalamud's secondary viewports.
internal sealed class DriverFrameLimit
{
    private long nextCheck;
    private int busyFrames;
    internal bool Active {get;private set;}

    internal bool NeedsStatus(bool eligible,long now)
    {
        if(eligible)return now>=nextCheck;
        Active=false;
        nextCheck=0;
        busyFrames=0;
        return false;
    }

    internal void Observe(Reflex.SleepStatus status,long now)
    {
        bool capped=status is {Result:0,LowLatency:false,SleepIntervalUs:>0};
        // UseGameSleep also reflects our own calls. On handover it can stay
        // set for several Presents. Watch that short transition frame by
        // frame, then back off if another caller is still servicing the cap.
        if(capped&&status.UseGameSleep&&!Active){
            if(busyFrames<20)busyFrames++;
            else nextCheck=now+250;
            return;
        }
        busyFrames=0;
        Active=capped;
        nextCheck=now+2000;
    }

    internal void Failed(long now)
    {
        Active=false;
        nextCheck=now+3000;
    }
}
