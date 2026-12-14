using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration
{
    private Hook<ImmediateContext.Delegates.DoSetTargetCommand>? targetHook;
    private delegate* unmanaged<nint,void*,int> saveScene,saveOffscreen;
    private delegate* unmanaged<nint,void*,int,int> finishHud;
    internal volatile bool AcrylicLoaded;
    private readonly CallbackLifetime targetCallbacks=new();
    private bool afterEval,sceneBound,gotHud;
    private int hudFrames;
    private HudProbe hudProbe;
    private readonly HudWindow hudWindow=new();
    private long nextHudLog;
    internal volatile string HudReport="";
    private void ReportHud(bool intel,long now)
    {
        string summary=hudWindow.Finish();
        HudReport=SeparateHud&&summary.Length>0
            ? $"{summary} · {(UseXe?"XeSS":"游戏")}（{(currentChannel==2?"DLSS":currentChannel==1?"FSR":"未知")} 通道） · {(intel?"XeFG 默认插值":"FSR FG")}"
            : "";
        if(HudReport.Length>0&&now>=nextHudLog){
            nextHudLog=now+30000;
            log("HUD · "+HudReport);
        }
    }
    private volatile bool protectHud=true;
    internal bool SeparateHud{
        get=>DlssActive|| (Combined&&!IntelActive?FsrUi!=3:protectHud);
        set=>protectHud=value;
    }
    internal void InitHud()
    {
        try{
            var address=(nint)ImmediateContext.MemberFunctionPointers.DoSetTargetCommand;
            if(address==0)return;
            targetHook=Plugin.GameInterop.HookFromAddress<ImmediateContext.Delegates.DoSetTargetCommand>(address,OnTarget);
            targetHook.Enable();
            log("HUD · 已接入渲染目标切换");
        }catch(Exception e){log("HUD · "+e.Message);}
    }
    private void OnTarget(ImmediateContext* ctx,RenderCommandSetTarget* cmd)
    {
        using var lease=targetCallbacks.Enter();
        if(UseXe && cmd!=null && cmd->RenderTargetCount==1){
            try{TrackScene(cmd);}catch(Exception e){XeError(e.Message);}
        }
        if(afterEval && cmd!=null && cmd->RenderTargetCount!=1)
            hudProbe.Target(false,false,false);
        if(afterEval && cmd!=null && cmd->RenderTargetCount==1){
            try{
                var dev=Device.Instance();
                var sc=dev==null?null:dev->SwapChain;
                bool back=sc!=null && sc->BackBuffer!=null && cmd->RenderTargets[0].Value==sc->BackBuffer;
                hudProbe.Target(true,back,cmd->DepthBuffer!=null);
                var target=cmd->RenderTargets[0].Value;
                if(sc!=null&&sc->BackBuffer!=null&&target!=null&&
                    hudProbe.Scene.Match((nint)target,back,
                        target->ActualWidth==sc->BackBuffer->ActualWidth&&target->ActualHeight==sc->BackBuffer->ActualHeight,
                        cmd->DepthBuffer!=null,cmd->DepthBuffer==sc->DepthStencil)){
                    lock(gate){
                        if(InWorld&&!disposed&&(Enabled||Combined)&&engine!=0&&saveOffscreen!=null){
                            hudProbe.Result=saveOffscreen(engine,target->D3D11Texture2D);
                            if(hudProbe.Result==1){
                                gotHud=hudProbe.Offscreen=true;
                                afterEval=false;
                            }
                        }
                    }
                }
                if(back){
                    // After DLSS the first color-only pass writes the final scene.
                    // The next depth-bound pass starts the UI / nameplate draws.
                    if(cmd->DepthBuffer==null)sceneBound=true;
                    else if(sceneBound){
                        afterEval=false;
                        lock(gate){
                            if(InWorld && !disposed && (Enabled||Combined) && engine!=0 && saveScene!=null)
                                hudProbe.Result=saveScene(engine,sc->DXGISwapChain);
                            else hudProbe.Result=-6;
                            gotHud=hudProbe.Result==1;
                        }
                    }
                }
            }catch{afterEval=false;hudProbe.Result=-7;}
        }
        targetHook!.Original(ctx,cmd);
    }
}
