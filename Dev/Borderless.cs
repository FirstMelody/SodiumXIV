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
        RequestScaleStep=false;
        if(isolatingDlss)return;
        ApplyPending();
        CheckFlipProgress();
        if(Combined||Flip||session!=0){ComboTick();return;}
        if(Enabled){
            bool background=!GameForeground();
            if(background!=Paused)lock(gate){
                Paused=background;
                Limiter.ResetSample();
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
