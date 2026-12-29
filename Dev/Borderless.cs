using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration
{
    private delegate* unmanaged<nint,int> flipEligible;
    internal volatile bool Flip;
    internal volatile string FlipStatus="跟随游戏原生输出";
    [DllImport("user32.dll")]private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")]private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window,out uint pid);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll",ExactSpelling=true)] private static extern bool PostMessageW(nint window,uint message,nuint wParam,nint lParam);

    // With a short HungAppTimeout Windows can ghost a still-ticking background
    // game when its message queue is quiet. Never disable OS hang detection.
    private readonly int backgroundPulseMs=ReadBackgroundPulse();
    private long nextBackgroundPulse;
    private static int BackgroundPulseInterval(string? value)=>
        int.TryParse(value,out int ms)&&ms is >0 and <5000?Math.Clamp(ms/4,100,500):0;
    private static int ReadBackgroundPulse(){
        try{
            return BackgroundPulseInterval(Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Control Panel\Desktop","HungAppTimeout",null)?.ToString());
        }catch(Exception){return 0;}
    }
    private void PulseBackgroundWindow(){
        if(backgroundPulseMs==0)return;
        long now=Environment.TickCount64;
        if(now<nextBackgroundPulse)return;
        nextBackgroundPulse=now+backgroundPulseMs;
        var device=Device.Instance();
        var window=device==null?0:(nint)device->hWnd;
        if(window==0||window==GetForegroundWindow()||IsIconic(window)||!IsWindowVisible(window))return;
        // Only post from a running frame on the window's own thread. No timer
        // or worker can keep posting if the game actually stalls or unloads.
        if(GetWindowThreadProcessId(window,out var pid)==GetCurrentThreadId()&&pid==Environment.ProcessId)
            PostMessageW(window,0 /* WM_NULL */,0,0);
    }

    private void FlipNote(string value){FlipStatus=value;log("Flip · "+value);}
    internal void ToggleOutput(bool enable,bool test=false)
    {
        if(enable && (Enabled||engine!=0||Combined||session!=0)){
            FlipNote("请在补帧页应用新的输出设置。");return;
        }
        trialRequested=test;
        combinedDeadline=0;
        requestedAt=Environment.TickCount64;
        showing=false;
        reportPlain=enable;
        Limiter.ResetSample();
        Paused=false;
        Flip=enable;
        FlipNote(enable?"等待前台窗口画面":"已关闭");
    }
    internal static bool GameForeground(){
        var device=Device.Instance();
        var window=device==null?0:(nint)device->hWnd;
        return window!=0&&GetForegroundWindow()==window&&!IsIconic(window)&&IsWindowVisible(window);
    }
    internal void OutputTick()
    {
        PulseBackgroundWindow();
        RequestScaleStep=false;
        if(isolatingDlss)return;
        ApplyPending();
        CheckFlipProgress();
        if(Combined||Flip||session!=0){ComboTick();return;}
        if(Enabled){
            bool background=!GameForeground();
            if(background!=Paused)lock(gate){
                Paused=background;
                // Standalone FSR stays at x2 across focus changes. Discard
                // stale scene history, not the measured foreground cap.
                resetInput=true;
                Limiter.ResetSample(keepRatio:true);
                sample=0;misses=0;Rate="";
                afterEval=sceneBound=gotHud=false;
            }
            return;
        }
    }
    internal void QueueOutput()
    {
        if(Combined||SessionFlip)QueueCombined();
    }
}
