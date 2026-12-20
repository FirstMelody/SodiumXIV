using System.Runtime.InteropServices;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;
using TerraFX.Interop.DirectX;

namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration
{
    private const string EasuPath="shader/sm5/compute/fsr1easu.shcd";
    private delegate void DispatchCompute(nint context,uint x,uint y,uint z);
    private Hook<DispatchCompute>? easuHook;
    private readonly CallbackLifetime easuCallbacks=new();
    private delegate* unmanaged<nint*,nint,nint,uint,uint,uint,void*,void*,void*,uint,uint,int> captureEasu;
    private delegate* unmanaged<nint,nint*,char*,void*,void*,void*,uint,uint,int,int,float,int> applyEasu;
    private delegate* unmanaged<nint*,int,void> resetEasu;
    private ResourceHandle* easuResource;
    private nint easuShader,easuFrame,easuContext,easuAddress;
    private int easuResult;
    // Lock order: gate -> easuGate. Dispatch never takes the output lock.
    private readonly object easuGate=new();
    private long nextEasuProbe;
    private int easuMisses;
    private volatile bool easuDisabled;
    private bool easuReported;
    private int easuDispatches,easuGrids;
    private void BindEasu(){
        captureEasu=null;applyEasu=null;resetEasu=null;
        if(!NativeLibrary.TryGetExport(xeModule,"captureEasuV1",out var capture)||
           !NativeLibrary.TryGetExport(xeModule,"applyEasuV1",out var apply)||
           !NativeLibrary.TryGetExport(xeModule,"resetEasuV1",out var reset))return;
        captureEasu=(delegate* unmanaged<nint*,nint,nint,uint,uint,uint,void*,void*,void*,uint,uint,int>)capture;
        applyEasu=(delegate* unmanaged<nint,nint*,char*,void*,void*,void*,uint,uint,int,int,float,int>)apply;
        resetEasu=(delegate* unmanaged<nint*,int,void>)reset;
    }
    private void ResetEasu(bool release){
        lock(easuGate){
            if(easuFrame!=0&&(release||easuResult==1))
                fixed(nint* frame=&easuFrame)resetEasu(frame,release?1:0);
            easuResult=easuDispatches=easuGrids=0;
        }
    }
    private void ReleaseEasu(){
        Volatile.Write(ref easuContext,0);
        ResetEasu(true);
        easuShader=0;easuReported=false;nextEasuProbe=0;easuMisses=0;
        if(easuResource!=null){
            var resource=easuResource;easuResource=null;
            resource->DecRef();
        }
    }
    private void StopEasu(){
        Volatile.Write(ref easuContext,0);
        try{
            if(easuHook?.IsEnabled==true)easuHook.Disable();
        }catch(Exception e){log($"XeSS · 停用 EASU 观察失败 · {e.Message}");}
        if(easuResource!=null||easuFrame!=0||easuMisses!=0)lock(gate)ReleaseEasu();
    }
    private static bool WantsEasu(bool want,byte channel)=>want&&channel==1;
    private static int EasuRetryDelay(int misses)=>misses switch{
        1=>500,2=>1000,3=>2000,4=>4000,_=>0
    };
    private static bool EasuGrid(uint x,uint y,uint z,uint width,uint height)=>
        z==1&&width>0&&height>0&&x==(width+15)/16&&y==(height+15)/16;

    // Called on the framework thread only. GetSync holds the game's existing
    // shader resource across frames, including when the plugin loads late.
    // A separately created shader from identical bytecode has another identity.
    private void UpdateEasu(Device* dev,long now){
        try{
            if(dev==null||disposed||!UseXe||easuDisabled||captureEasu==null||targetHook?.IsEnabled!=true){
                StopEasu();
                return;
            }
            if(now<nextEasuProbe)return;
            nextEasuProbe=now+2000;
            if(easuResource==null){
                if(ResourceHandle.MemberFunctionPointers.GetSync==null||ResourceHandle.MemberFunctionPointers.DecRef==null)
                    throw new InvalidOperationException("客户端资源接口不可用");
                easuResource=ResourceHandle.GetSync(EasuPath);
                if(easuResource==null){
                    int delay=EasuRetryDelay(++easuMisses);
                    if(delay==0)throw new InvalidOperationException("多次未找到 Fsr1Easu.shcd，可重新检测输入");
                    nextEasuProbe=now+delay;
                    return;
                }
                easuMisses=0;
                if(!string.Equals(easuResource->FileName.ToString(),EasuPath,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("着色器资源路径不符");
            }
            var shader=(ComputeShader*)((ShaderCodeResourceHandle*)easuResource)->Shader;
            nint identity=shader==null?0:(nint)shader->DirectXObject;
            var context=(ID3D11DeviceContext*)dev->D3D11DeviceContext;
            if(identity==0||context==null){
                Volatile.Write(ref easuContext,0);
                if(easuHook?.IsEnabled==true)easuHook.Disable();
                lock(gate)ResetEasu(true);
                return;
            }
            var address=(nint)((ID3D11DeviceContext.Vtbl<ID3D11DeviceContext>*)context->lpVtbl)->Dispatch;
            if(address==0)throw new InvalidOperationException("未找到 Dispatch");
            if(easuHook==null){
                easuHook=Plugin.GameInterop.HookFromAddress<DispatchCompute>(address,OnEasuDispatch);
                easuAddress=address;
            }else if(easuAddress!=address)throw new InvalidOperationException("计算上下文已更换");
            if(!easuHook.IsEnabled)easuHook.Enable();
            if(easuShader==identity&&Volatile.Read(ref easuContext)==(nint)context)return;
            lock(gate){
                if(disposed||!UseXe||easuDisabled)return;
                Volatile.Write(ref easuContext,0);
                ResetEasu(true);
                easuShader=identity;
                Volatile.Write(ref easuContext,(nint)context);
            }
            log("XeSS · 已识别 Fsr1Easu.shcd，等待放大前输入");
        }catch(Exception e){
            easuDisabled=true;
            StopEasu();
            log($"XeSS · EASU 观察不可用，继续空间追踪 · {e.Message}");
        }
    }
    private void OnEasuDispatch(nint context,uint x,uint y,uint z){
        using var lease=easuCallbacks.Enter();
        if(!lease.Entered){easuHook!.OriginalDisposeSafe(context,x,y,z);return;}
        if(context==Volatile.Read(ref easuContext)&&UseXe&&z==1){
            try{
                easuDispatches++;
                var dev=Device.Instance();
                if(dev!=null&&dev->RequestResolutionChange==0&&EasuGrid(x,y,z,dev->Width,dev->Height)){
                    lock(easuGate){
                        if(!disposed&&UseXe&&context==Volatile.Read(ref easuContext)&&!processed&&easuShader!=0)
                            CaptureEasu(dev,context,x,y,z);
                    }
                }
            }catch(Exception e){
                Volatile.Write(ref easuContext,0);
                easuDisabled=true;easuResult=0;
                log($"XeSS · EASU 取帧异常，继续空间追踪 · {e.Message}");
            }
        }
        easuHook!.Original(context,x,y,z);
    }
    private void CaptureEasu(Device* dev,nint context,uint x,uint y,uint z){
        easuGrids++;
        var sc=dev->SwapChain;
        var cfg=GraphicsConfig.Instance();
        var rt=RenderTargetManager.Instance();
        if(sc==null||sc->BackBuffer==null||cfg==null||cfg->GraphicsRezoUpscaleType!=1||
           rt==null||rt->DepthStencil==null||rt->Velocity==null||
           !SpatialSize(rt,dev,cfg->GraphicsRezoScale,out uint w,out uint h,out bool paired)||
           !paired||w>=dev->Width||h>=dev->Height)return;
        fixed(nint* frame=&easuFrame){
            int rc=captureEasu(frame,context,easuShader,x,y,z,sc->BackBuffer->D3D11Texture2D,
                rt->DepthStencil->D3D11Texture2D,rt->Velocity->D3D11Texture2D,w,h);
            if(rc!=0)easuResult=rc;
            if(rc==-8){
                // Do not retry a failed full-size allocation on every frame.
                easuDisabled=true;
                Volatile.Write(ref easuContext,0);
                log("XeSS · EASU 快照分配失败，继续空间追踪");
            }
        }
    }
}
