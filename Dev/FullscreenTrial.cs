using System.Runtime.InteropServices;
using Dalamud.Plugin.Services;
namespace FramePerfect;

// Exclusive mode is a one-shot request. Focus changes must never trigger a mode set.
internal sealed class FullscreenTrial(IGameConfig config, Presentation capture, Action<string> log)
{
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    private long requested, poll, settle;
    private int requestedHz;
    private bool exitPending;
    internal bool Owned { get; private set; }
    internal string Status {get; private set;}="跟随游戏显示模式，切回前台时不会自动切换全屏。";
    private void Note(string text) { Status=text; log("DXGI "+text); }
    internal void Request()
    {
        if(Owned)exitPending=true;
        else requested=Environment.TickCount64;
    }
    internal void Adopt(bool manual)
    {
        if(!SwapChainStatus.Fullscreen())return;
        Owned=true;
        exitPending=!manual;
        if(manual)Note("热重载沿用手动全屏输出");
    }
    internal void Restore()
    {
        if(!Owned)return;
        settle=0;
        if(SwapChainStatus.Fullscreen())Note(SwapChainStatus.SetFull(false));
        Owned=SwapChainStatus.Fullscreen();
        Note(Owned?"未能恢复，请重试":"已恢复无边框");
    }
    internal void Tick()
    {
        if(!Owned && requested==0)return;
        long now=Environment.TickCount64;
        try
        {
            if(exitPending){exitPending=false;Restore();return;}
            if(Owned)
            {
                if(now<poll)return;
                poll=now+500;
                if(!SwapChainStatus.Fullscreen()){
                    Owned=false;settle=0;
                    Note("已退出独占全屏，切回前台时保持游戏显示模式。");
                }else if(settle!=0 && now>=settle){
                    settle=0;
                    if(Math.Abs(SwapChainStatus.Hz()-requestedHz)>1)Restore();
                    else Note("手动全屏已开启，退出后不会自动重启。");
                }
                return;
            }
            var age=now-requested;
            requested=0;
            GetWindowThreadProcessId(GetForegroundWindow(),out var pid);
            if(pid!=Environment.ProcessId || age>1000 || capture.Busy){
                Note("请求已取消，请在游戏前台且采样结束后手动开启。");return;
            }
            if(!config.System.TryGetUInt("ScreenMode",out var mode) || mode!=2 ||
                SwapChainStatus.Fullscreen() || (requestedHz=SwapChainStatus.Hz())<24){
                Note("需要无边框全屏并能识别当前显示器刷新率。");return;
            }
            Note(SwapChainStatus.SetFull(true,requestedHz));
            Owned=SwapChainStatus.Fullscreen();
            if(Owned)settle=now+1800;
        }
        catch(Exception ex){requested=0;Note("切换失败 "+ex.Message);}
    }
}
