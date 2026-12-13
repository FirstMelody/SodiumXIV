using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using TerraFX.Interop.DirectX;
namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration
{
    private const string IntelHash="251659DD84A3E84DE67C886A4186E01F3ECA49B00641906FE38BB6B807E5D5B7";
    private delegate* unmanaged<void*,DXGI_ADAPTER_DESC*,int> adapterInfo;
    private delegate* unmanaged<nint*,char*,void*,void*,void*,void*,uint,uint,float,float,float,float,int,int> applyXe;
    private delegate* unmanaged<nint*,char*,void*,void*,void*,uint,uint,int,int> spatial;
    private delegate* unmanaged<nint,void> closeXe;
    private nint xeModule,xeSession,adapterSource;
    private string xePath="";
    private Task<string>? verifiedRuntime;
    private bool routedDlss,attemptedRoute;
    private nint graphicsOwner;
    private volatile bool xeUnavailable,hasAdapter;
    // Rebuilding the swap chain or retrying XeSS must never re-arm a cancelled session.
    private int autoConsumed,retryPending;
    private long nextAdapterProbe;
    private byte currentChannel;
    internal bool NeedsXeAttention=>xeUnavailable || (UseXe&&!XeActive);
    internal bool AdapterReady=>hasAdapter;
    internal string AutoLabel=>!hasAdapter?"自动  ·  检测中":
        ChooseXe(false,Rtx,currentChannel)?"自动  ·  XeSS":currentChannel==2?"自动  ·  DLSS":"自动  ·  等待输入";

    internal static bool AllowsAutoFg(Configuration config) =>
        !config.ForceXeSS && config.PreferGeneration && config.PreferFlip && !config.PreferIntel;

    internal bool TakeAutoRequest(bool allowed,bool active,bool foreground)
    {
        if(CaptureConflict||!allowed||Rtx||!active||!foreground||Combined||Enabled||Flip)return false;
        return Interlocked.CompareExchange(ref autoConsumed,1,0)==0;
    }
    private volatile bool seenSpatial;
    private volatile int xeCode=int.MinValue;
    private long lastXe;
    private int lastLoggedXe;
    private uint outWidth,outHeight;
    private long xeFrames;
    internal long XeFrames=>Interlocked.Read(ref xeFrames);
    private void DescribeXe(void* texture){
        if(texture==null)return;
        D3D11_TEXTURE2D_DESC desc=default;
        ((ID3D11Texture2D*)texture)->GetDesc(&desc);
        outWidth=desc.Width;outHeight=desc.Height;
    }
    private readonly nint[] targets=new nint[128];
    private int targetCount;
    private bool scenePass,processed;
    internal volatile bool UseXe;
    internal volatile string AdapterName="正在识别渲染设备";
    internal volatile string XeStatus="等待游戏画面";
    internal bool Rtx {get;private set;}
    internal bool XeActive=>UseXe&&xeCode==0&&Environment.TickCount64-Interlocked.Read(ref lastXe)<500;
    internal static bool ChooseXe(bool manual,bool rtx,byte channel)=>manual||!rtx||channel==1;
    internal static bool IsRtx(uint vendor,string name)=>vendor==0x10de&&
        name.Contains("RTX",StringComparison.OrdinalIgnoreCase);
    private static void VerifyXe(string path,string hash){
        using var stream=File.OpenRead(path);
        if(Convert.ToHexString(SHA256.HashData(stream))!=hash)throw new IOException("XeSS 文件校验失败");
    }
    private void LoadXe(){
        var bridge=Path.Combine(xeDir,"bridge.sha256");
        if(!File.Exists(bridge))throw new IOException("缺少 XeSS 桥接文件 · 请把 XeSS 文件夹放到 "+xeDir);
        var hash=File.ReadAllText(bridge).Trim();
        if(hash.Length!=64||!hash.All(Uri.IsHexDigit))throw new IOException("XeSS 桥接文件无效");
        string file=Path.Combine(xeDir,hash+".dll");
        if(!File.Exists(file))throw new IOException("缺少 XeSS 桥接文件 · 请重新安装插件");
        VerifyXe(file,hash);
        xeModule=NativeLibrary.Load(file);
        try{BindXe();}
        catch{NativeLibrary.Free(xeModule);xeModule=0;throw;}
    }
    private void BindXe(){
        adapterInfo=(delegate* unmanaged<void*,DXGI_ADAPTER_DESC*,int>)NativeLibrary.GetExport(xeModule,"adapterInfo");
        applyXe=(delegate* unmanaged<nint*,char*,void*,void*,void*,void*,uint,uint,float,float,float,float,int,int>)NativeLibrary.GetExport(xeModule,"applyXe");
        spatial=(delegate* unmanaged<nint*,char*,void*,void*,void*,uint,uint,int,int>)NativeLibrary.GetExport(xeModule,"replaceSpatial");
        closeXe=(delegate* unmanaged<nint,void>)NativeLibrary.GetExport(xeModule,"closeXe");
    }
    private void ReleaseXe(){
        if(xeSession!=0){closeXe(xeSession);xeSession=0;}
        xeCode=int.MinValue;lastXe=0;lastLoggedXe=0;seenSpatial=false;
        ResetScene();
    }
    private void RestoreRoute(){
        var cfg=GraphicsConfig.Instance();
        var device=Device.Instance();
        if(routedDlss&&cfg!=null&&(nint)cfg==graphicsOwner&&cfg->GraphicsRezoUpscaleType==2&&device!=null){
            cfg->GraphicsRezoUpscaleType=1;
            device->RequestResolutionChange=1;
        }
        routedDlss=attemptedRoute=false;
    }
    private void DisposeXe(){
        if(routedDlss)RestoreRoute();
        UseXe=false;
        ReleaseXe();
        if(xeModule!=0){NativeLibrary.Free(xeModule);xeModule=0;}
    }
    private void XeError(string error){
        UseXe=false;xeUnavailable=true;
        XeStatus="XeSS 未接管 · "+error;log(XeStatus);
    }
    internal void UpdateXe(bool manual,bool exclusive,bool hooksOk,bool allowAutomatic){
        if(disposed)return;
        if(Interlocked.Exchange(ref retryPending,0)!=0){
            // A UI request must not clear the path underneath an in-flight render callback.
            xeUnavailable=false;
            nextAdapterProbe=0;
            hasAdapter=false;
            verifiedRuntime=null;
        }
        // Unified output owns the foreground watchdog. A stale XeSS timestamp
        // while the game is minimized must not cancel a running session.
        if(xeUnavailable)return;
        var dev=Device.Instance();
        if(dev==null||dev->SwapChain==null||dev->SwapChain->DXGISwapChain==null)return;
        var sc=dev->SwapChain->DXGISwapChain;
        try{
            if(!hasAdapter||adapterSource!=(nint)sc){
                if(Environment.TickCount64<nextAdapterProbe)return;
                lock(gate){
                    hasAdapter=false;
                    UseXe=false;
                    ReleaseXe();
                    if(verifiedRuntime==null)xePath="";
                    if(xeModule==0)LoadXe();
                    DXGI_ADAPTER_DESC info=default;
                    if(adapterInfo(sc,&info)!=0){
                        nextAdapterProbe=Environment.TickCount64+1000;
                        AdapterName="暂未识别渲染设备，正在重试";
                        return;
                    }
                    nextAdapterProbe=0;
                    AdapterName=new string((char*)&info.Description);
                    Rtx=IsRtx(info.VendorId,AdapterName);
                    log($"DXGI 渲染设备 · {AdapterName} · {info.VendorId:X4}:{info.DeviceId:X4} · RTX={Rtx}");
                    hasAdapter=true;adapterSource=(nint)sc;
                }
            }
            var graphics=GraphicsConfig.Instance();
            if(graphics==null)return;
            if(graphicsOwner!=(nint)graphics){
                graphicsOwner=(nint)graphics;routedDlss=attemptedRoute=false;
            }
            // Preserve the user's on-disk setting. Never force NGX on unsupported hardware.
            if(Rtx&&hooksOk&&dev->IsDlssSupported&&graphics->GraphicsRezoUpscaleType==1&&!attemptedRoute){
                attemptedRoute=routedDlss=true;
                graphics->GraphicsRezoUpscaleType=2;
                dev->RequestResolutionChange=1;
                log("超分 · 临时启用游戏 DLSS 输入通道");
            }
            if(!Rtx&&routedDlss)RestoreRoute();
            currentChannel=graphics->GraphicsRezoUpscaleType;
            bool want=ChooseXe(manual,Rtx,currentChannel);
            if(want&&xePath.Length==0){
                if(verifiedRuntime==null){
                    var file=Path.Combine(Runtimes.Intel.Current,"libxess.dll");
                    if(!File.Exists(file))throw new IOException("缺少 XeSS 运行库 libxess.dll · 请重新安装插件");
                    verifiedRuntime=Task.Run(()=>{VerifyXe(file,Runtimes.Intel.Expected(file,IntelHash));return file;});
                }
                if(!verifiedRuntime.IsCompleted){XeStatus="正在校验 Intel XeSS";return;}
                xePath=verifiedRuntime.GetAwaiter().GetResult();
            }
            if(want!=UseXe){
                lock(gate){
                    ReleaseXe();
                    UseXe=want;XeStatus=want?"等待超分输入":"使用 DLSS";
                    log("超分 · "+XeStatus);
                }
            }
            if(UseXe&&xeCode==0&&Environment.TickCount64-lastXe>750){
                xeCode=int.MinValue;
                XeStatus="等待新的场景帧";
            }
            if(!UseXe){
                XeStatus=graphics->GraphicsRezoUpscaleType==2?"DLSS · RTX":"正在等待 DLSS 通道";
            }
            if(allowAutomatic&&!Rtx&&!exclusive&&Volatile.Read(ref autoConsumed)==0&&
                TakeAutoRequest(allowAutomatic,XeActive,GetForegroundWindow()==(nint)dev->hWnd)){
                SetCombined(true,false);
                LastRequest=OutputMode.FsrFlip;
            }
        }catch(Exception e){XeError(e.Message);}
    }
    internal void CancelAutomaticFg(){
        Interlocked.Exchange(ref autoConsumed,1);
    }
    internal void RetryXe()=>Interlocked.Exchange(ref retryPending,1);
    private void ResetScene(){targetCount=0;scenePass=processed=false;}
    private uint lastInputWidth,lastInputHeight,lastOutputWidth,lastOutputHeight;
    private bool ReportXe(int code,uint w,uint h,bool fromSpatial){
        if(code==0){
            Interlocked.Increment(ref xeFrames);
            Interlocked.Exchange(ref lastXe,Environment.TickCount64);
        }
        if(code!=xeCode||seenSpatial!=fromSpatial||code==0&&
            (w!=lastInputWidth||h!=lastInputHeight||outWidth!=lastOutputWidth||outHeight!=lastOutputHeight)){
            lastInputWidth=w;lastInputHeight=h;lastOutputWidth=outWidth;lastOutputHeight=outHeight;
            seenSpatial=fromSpatial;
            xeCode=code;
            XeStatus=code switch{
                0=>$"XeSS 已接管 · {w}×{h} → {outWidth}×{outHeight} · "+(fromSpatial?"游戏 FSR 通道":"游戏 DLSS 通道"),
                1=>"XeSS 正在初始化，暂用游戏画面",
                2=>"XeSS 队列繁忙，暂用游戏画面",
                3=>"未匹配缩放前的场景纹理，保留游戏画面",
                -1001=>"该显卡不支持 XeSS",
                -1002=>"驱动不支持 XeSS",
                _=>$"XeSS 未接管 · 错误 {code}"
            };
            if(code!=2&&(code!=0||lastLoggedXe==0)){log(XeStatus);if(code==0)lastLoggedXe=1;}
        }
        return code==0;
    }
    internal bool ReplaceDlss(nint args,int output,int size,int jitter,int mv,int cut){
        if(args==0)return false;
        if(!UseXe)return false;
        lock(gate)try{
            if(disposed||!UseXe)return false;
            processed=true;
            var rt=RenderTargetManager.Instance();
            if(rt==null||rt->DepthStencil==null||rt->Velocity==null)return false;
            var src=*(Texture**)args;var dst=*(Texture**)(args+output);
            uint w=*(uint*)(args+size),h=*(uint*)(args+size+4);
            if(src==null||dst==null||src==dst||
                !targets.AsSpan(0,Math.Min(targetCount,targets.Length)).Contains((nint)src))
                return ReportXe(3,w,h,false);
            float* j=(float*)(args+jitter),m=(float*)(args+mv);
            fixed(nint* sessionPtr=&xeSession)fixed(char* file=xePath){
                if(xeCode!=0)DescribeXe(dst->D3D11Texture2D);
                int rc=applyXe(sessionPtr,file,src->D3D11Texture2D,rt->DepthStencil->D3D11Texture2D,
                    rt->Velocity->D3D11Texture2D,dst->D3D11Texture2D,w,h,j[0],j[1],m[0],m[1],*(byte*)(args+cut));
                return ReportXe(rc,w,h,false);
            }
        }catch(Exception e){XeError(e.Message);return false;}
    }
    private void TrackScene(RenderCommandSetTarget* cmd){
        var target=cmd->RenderTargets[0].Value;
        if(processed||target==null)return;
        var cfg=GraphicsConfig.Instance();
        if(cfg==null)return;
        if(cfg->GraphicsRezoUpscaleType==2){
            targets[targetCount++%targets.Length]=(nint)target;
            return;
        }
        if(!UseXe||cfg->GraphicsRezoUpscaleType!=1)return;
        var dev=Device.Instance();
        if(dev==null||dev->SwapChain==null||target!=dev->SwapChain->BackBuffer)return;
        if(cmd->DepthBuffer==null){scenePass=true;return;}
        if(!scenePass)return;
        var rt=RenderTargetManager.Instance();
        if(rt==null||rt->DepthStencil==null||rt->Velocity==null)return;
        lock(gate){
            if(disposed||!UseXe)return;
            uint w=rt->Resolution_Width,h=rt->Resolution_Height;
            if(w==dev->Width&&h==dev->Height&&(cfg->GraphicsRezoScale<.999f||rt->RenderHeight<h)){
                ReportXe(3,w,h,true);return;
            }
            processed=true;
            var reset=Environment.TickCount64-lastXe>100?1:0;
            fixed(nint* sessionPtr=&xeSession)fixed(char* file=xePath){
                if(xeCode!=0)DescribeXe(target->D3D11Texture2D);
                int rc=spatial(sessionPtr,file,rt->DepthStencil->D3D11Texture2D,rt->Velocity->D3D11Texture2D,
                    target->D3D11Texture2D,w,h,reset);
                if(!ReportXe(rc,w,h,true))return;
            }
            Capture(w,h,0,0,w,h,(byte)reset);
            sceneBound=true;
        }
    }
}
