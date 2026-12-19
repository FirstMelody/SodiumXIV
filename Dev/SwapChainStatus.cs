using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using TerraFX.Interop.DirectX;

namespace FramePerfect;

// No cached COM pointers across resizes. Mode transitions run on Framework.Update.
internal static unsafe class SwapChainStatus
{
    [System.Runtime.InteropServices.DllImport("user32.dll",ExactSpelling=true)]
    private static extern int EnumDisplaySettingsW(char* name,int mode,byte* dm);
    internal static bool? Exclusive(out uint width,out uint height){
        width=height=0;
        var dev=Device.Instance();
        if(dev==null||dev->SwapChain==null)return null;
        var sc=(IDXGISwapChain*)dev->SwapChain->DXGISwapChain;
        DXGI_SWAP_CHAIN_DESC desc;
        if(sc==null||sc->GetDesc(&desc)<0)return null;
        width=desc.BufferDesc.Width;
        height=desc.BufferDesc.Height;
        return !desc.Windowed;
    }
    internal static int Hz()
    {
        var dev=Device.Instance();
        if(dev==null || dev->SwapChain==null)return 0;
        var sc=(IDXGISwapChain*)dev->SwapChain->DXGISwapChain;
        IDXGIOutput* output=null;
        if(sc==null || sc->GetContainingOutput(&output)<0 || output==null)return 0;
        try
        {
            DXGI_OUTPUT_DESC desc;
            if(output->GetDesc(&desc)<0)return 0;
            byte* dm=stackalloc byte[220];
            new Span<byte>(dm,220).Clear();
            *(ushort*)(dm+68)=220;
            return EnumDisplaySettingsW((char*)&desc.DeviceName,-1,dm)!=0? *(int*)(dm+184):0;
        }
        finally {output->Release();}
    }

    internal static bool Fullscreen()
    {
        var dev=Device.Instance();
        if(dev==null || dev->SwapChain==null) return false;
        var sc=(IDXGISwapChain*)dev->SwapChain->DXGISwapChain;
        DXGI_SWAP_CHAIN_DESC desc;
        return sc!=null && sc->GetDesc(&desc)>=0 && !desc.Windowed;
    }

    internal static string SetFull(bool enable,int hz=0)
    {
        var dev=Device.Instance();
        if(dev==null || dev->SwapChain==null) return "设备未就绪";
        var sc=(IDXGISwapChain*)dev->SwapChain->DXGISwapChain;
        DXGI_SWAP_CHAIN_DESC desc;
        if(sc==null || sc->GetDesc(&desc)<0) return "未找到交换链";
        if(enable && (!desc.Windowed || (int)desc.SwapEffect!=0 || hz<24 || hz>1000)) return "当前交换链或刷新率不支持独占试验";
        if(!enable && desc.Windowed) return "已在窗口模式";
        if(enable)
        {
            IDXGIOutput* output=null;
            if(sc->GetContainingOutput(&output)<0 || output==null) return "无法查询显示器";
            DXGI_MODE_DESC match;
            try
            {
                var want=desc.BufferDesc;
                DXGI_OUTPUT_DESC monitor;
                if(output->GetDesc(&monitor)<0)return "无法读取显示器尺寸";
                var bounds=monitor.DesktopCoordinates;
                if(want.Width!=bounds.right-bounds.left||want.Height!=bounds.bottom-bounds.top)
                    return "请先将无边框游戏分辨率设为当前显示器分辨率";
                want.RefreshRate.Numerator=(uint)hz;
                want.RefreshRate.Denominator=1;
                want.ScanlineOrdering=0;
                want.Scaling=0;
                if(output->FindClosestMatchingMode(&want,&match,null)<0 ||
                    match.Width!=want.Width || match.Height!=want.Height || match.RefreshRate.Denominator==0 ||
                    Math.Abs((double)match.RefreshRate.Numerator/match.RefreshRate.Denominator-hz)>1.05)
                    return $"未找到 {want.Width}×{want.Height} {hz} Hz 模式";
            }
            finally {output->Release();}
            var enter=sc->SetFullscreenState(true,null);
            if(enter.Value!=0)return $"全屏切换失败 0x{enter.Value:X8}";
            var resize=sc->ResizeTarget(&match);
            if(resize.Value<0){
                var rollback=sc->SetFullscreenState(false,null);
                return $"显示模式切换失败 0x{resize.Value:X8}，恢复窗口 0x{rollback.Value:X8}";
            }
            return $"DXGI 全屏 {match.RefreshRate.Numerator}/{match.RefreshRate.Denominator} Hz · ResizeTarget 0x{resize.Value:X8}";
        }
        var hr=sc->SetFullscreenState(enable,null);
        return $"DXGI 全屏请求 {enable} HRESULT=0x{hr.Value:X8}";
    }

    internal static string Read()
    {
        var device = Device.Instance();
        if (device == null || device->SwapChain == null) return "交换链尚未就绪";
        var chain = (IDXGISwapChain*)device->SwapChain->DXGISwapChain;
        if (chain == null) return "尚未获得 DXGI 交换链";
        DXGI_SWAP_CHAIN_DESC desc;
        var result = chain->GetDesc(&desc);
        if (result < 0) return $"DXGI 查询失败 0x{result.Value:X8}";
        var mode = (int)desc.SwapEffect switch
        {
            0 => "Discard（复制）",
            1 => "Sequential（复制）",
            3 => "Flip Sequential",
            4 => "Flip Discard",
            _ => desc.SwapEffect.ToString()
        };
        var allow = (desc.Flags & 0x800) != 0;
        var wait = (desc.Flags & 0x40) != 0;
        return $"{mode} · {Hz()} Hz · {desc.BufferDesc.Width} × {desc.BufferDesc.Height} · {desc.BufferCount} 缓冲 · {(desc.Windowed ? "窗口" : "独占全屏")}\n"+
            $"允许撕裂 {(allow?"是":"否")} · 可等待交换链 {(wait?"是":"否")} · 采样数 {desc.SampleDesc.Count} · Flags 0x{desc.Flags:X}";
    }
}
