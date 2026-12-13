using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration
{
    private nint output,outputSource;
    private delegate* unmanaged<nint*,void*,nuint*,int> drawFlip;
    private delegate* unmanaged<nint,void> closeFlip,hideFlip;
    private ImDrawCallback? callback;
    private long deadline,lastOutput,interval;
    private int count;
    private bool inOutput;
    internal volatile bool Flip;
    internal nuint OutputAddress {get;private set;}
    internal volatile string FlipStatus="跟随游戏原生输出";
    [DllImport("user32.dll")]private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(nint window,out uint id);
    private void FlipNote(string value){FlipStatus=value;log("无边框 Flip · "+value);}
    internal void ToggleOutput(bool enable,bool test=false)
    {
        if(enable && (Enabled||engine!=0||Combined||session!=0)){
            FlipNote("请先停止当前输出，再从补帧与 Flip 页同时启用。");return;
        }
        deadline=test?Environment.TickCount64+15000:0;
        Paused=false;
        Flip=enable;
        lastOutput=interval=Environment.TickCount64;
        count=0;
        FlipNote(enable?"等待前台无边框画面":"已关闭");
    }
    private void CloseOutput()
    {
        if(output!=0){closeFlip(output);output=0;}
        outputSource=0;OutputAddress=0;
    }
    private static bool GameForeground(){
        var device=Device.Instance();
        return device!=null && (nint)device->hWnd!=0 && GetForegroundWindow()==(nint)device->hWnd;
    }
    internal void OutputTick()
    {
        ApplyPending();
        if(Combined||session!=0){ComboTick();return;}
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
        if(!Flip&&output==0)return;
        lock(gate){
            if(disposed||inOutput)return;
            long now=Environment.TickCount64;
            if(Flip && (Enabled||engine!=0)){
                Flip=false;FlipNote("插帧已启用，恢复原生输出");
            }
            if(deadline!=0 && now>=deadline){
                Flip=false;deadline=0;FlipNote("限时测试结束");
            }
            if(Flip&&!GameForeground()){
                if(!Paused){
                    Paused=true;
                    if(output!=0)hideFlip(output);
                    FlipNote("后台暂停");
                }
                return;
            }
            if(Paused){
                Paused=false;
                lastOutput=interval=now;
                count=0;
            }
            if(Flip && now-lastOutput>2000){
                Flip=false;FlipNote("没有收到有效画面，已回退");
            }
            if(!Flip)CloseOutput();
        }
    }
    internal void QueueOutput()
    {
        if(Combined){QueueCombined();return;}
        if(Paused||!Flip||inOutput||disposed||Enabled||inside||engine!=0)return;
        try{
            callback??=OnRendered;
            ImGui.GetForegroundDrawList(ImGui.GetMainViewport()).AddCallback(callback,null);
        }catch(Exception e){Flip=false;FlipNote(e.Message);}
    }
    private void OnRendered(ImDrawList* list,ImDrawCmd* command)
    {
        if(Paused||!Flip||inOutput||disposed||Enabled||inside||engine!=0)return;
        lock(gate)try{
            if(disposed||Paused||inOutput||!Flip||Enabled||inside||engine!=0)return;
            inOutput=true;
            var dev=Device.Instance();
            if(dev==null||dev->SwapChain==null)return;
            var sc=dev->SwapChain->DXGISwapChain;
            if(sc==null)return;
            if(outputSource!=0 && outputSource!=(nint)sc)CloseOutput();
            if(module==0)Load();
            outputSource=(nint)sc;
            nuint address=0;
            int hr;
            fixed(nint* state=&output) hr=drawFlip(state,sc,&address);
            if(hr<0){
                Flip=false;CloseOutput();FlipNote($"已回退 · DXGI 0x{hr:X8}");return;
            }
            if(hr!=0)return;
            lastOutput=Environment.TickCount64;
            if(OutputAddress==0){
                interval=lastOutput;count=0;
                FlipNote($"已开始提交 · 0x{address:X16}");
            }
            OutputAddress=address;
            count++;
            if(lastOutput-interval>=1000){
                FlipStatus=$"无边框 Flip Discard · {count*1000.0/(lastOutput-interval):F1} 次提交/秒 · 请采样确认独立翻转";
                if(deadline!=0)log(FlipStatus);
                interval=lastOutput;count=0;
            }
        }catch(Exception e){Flip=false;FlipNote(e.Message);}
        finally{inOutput=false;}
    }
}
