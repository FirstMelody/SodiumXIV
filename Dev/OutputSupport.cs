using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.DirectX;

namespace FramePerfect;

internal static unsafe class OutputSupport
{
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint hwnd,uint flags);
    public static string Read(nint window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10)) return "需要 Windows 10 或更高版本";
        if (window==0) return "游戏窗口尚未就绪";
        var monitor=MonitorFromWindow(window,2);
        IDXGIFactory1* factory=null;
        var id=IID.IID_IDXGIFactory1;
        if(CreateDXGIFactory1(&id,(void**)&factory)<0 || factory==null) return "DXGI 查询失败";
        try
        {
            IDXGIAdapter1* adapter=null;
            for(uint i=0;factory->EnumAdapters1(i,&adapter)>=0;i++)
            {
                try
                {
                    IDXGIOutput* output=null;
                    for(uint j=0;adapter->EnumOutputs(j,&output)>=0;j++)
                    {
                        try
                        {
                            DXGI_OUTPUT_DESC desc;
                            if(output->GetDesc(&desc)<0 || (nint)desc.Monitor!=monitor) continue;
                            var name=new string(MemoryMarshal.CreateReadOnlySpanFromNullTerminated((char*)&desc.DeviceName));
                            IDXGIOutput6* advanced=null;
                            var iid=IID.IID_IDXGIOutput6;
                            if(output->QueryInterface(&iid,(void**)&advanced)<0 || advanced==null) continue;
                            try
                            {
                                uint flags=0;
                                if(advanced->CheckHardwareCompositionSupport(&flags)<0) continue;
                                return $"{name} · 硬件合成能力   全屏 {((flags&1)!=0?"支持":"未报告")}   窗口 {((flags&2)!=0?"支持":"未报告")}";
                            }
                            finally { advanced->Release(); }
                        }
                        finally { output->Release(); }
                    }
                }
                finally { adapter->Release(); }
            }
            return "未获得当前显示器的硬件合成能力";
        }
        finally { factory->Release(); }
    }
}

