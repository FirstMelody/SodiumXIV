using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration
{
    private Hook<ImmediateContext.Delegates.DoSetTargetCommand>? targetHook;
    private delegate* unmanaged<nint,void*,int> saveScene;
    private readonly CallbackLifetime targetCallbacks=new();
    private bool afterEval,sceneBound,gotHud;
    private int hudFrames;
    internal volatile bool SeparateHud=true;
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
        if(afterEval && cmd!=null && cmd->RenderTargetCount==1){
            try{
                var dev=Device.Instance();
                var sc=dev==null?null:dev->SwapChain;
                if(sc!=null && sc->BackBuffer!=null && cmd->RenderTargets[0].Value==sc->BackBuffer){
                    // After DLSS the first color-only pass writes the final scene.
                    // The next depth-bound pass starts the UI / nameplate draws.
                    if(cmd->DepthBuffer==null)sceneBound=true;
                    else if(sceneBound){
                        afterEval=false;
                        lock(gate){
                            if(InWorld && !disposed && (Enabled||Combined) && engine!=0 && saveScene!=null)
                                gotHud=saveScene(engine,sc->DXGISwapChain)==1;
                        }
                    }
                }
            }catch{afterEval=false;}
        }
        targetHook!.Original(ctx,cmd);
    }
}
