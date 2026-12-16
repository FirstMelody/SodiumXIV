using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.DirectX;

namespace FramePerfect;

internal static unsafe class OutputSupport
{
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint hwnd,uint flags);
    // Hybrid laptops may drive the display and render the game on different adapters.
    private static string RenderMemory(IDXGIFactory1* factory,long luid)
    {
        IDXGIAdapter1* adapter=null;
        for(uint i=0;factory->EnumAdapters1(i,&adapter)>=0;i++){
            try{
                DXGI_ADAPTER_DESC1 info;
                if(adapter->GetDesc1(&info)<0||(((long)info.AdapterLuid.HighPart<<32)|info.AdapterLuid.LowPart)!=luid)continue;
                string result=$"渲染设备 {info.VendorId:X4}:{info.DeviceId:X4} · 专用显存 {info.DedicatedVideoMemory/1048576} MiB";
                IDXGIAdapter3* memory=null;
                var iid=IID.IID_IDXGIAdapter3;
                if(adapter->QueryInterface(&iid,(void**)&memory)<0||memory==null)return result;
                try{
                    for(int segment=0;segment<=1;segment++){
                        DXGI_QUERY_VIDEO_MEMORY_INFO state;
                        if(memory->QueryVideoMemoryInfo(0,(DXGI_MEMORY_SEGMENT_GROUP)segment,&state)>=0)
                            result+=$" · 进程{(segment==0?"本地":"非本地")}用量/预算 {state.CurrentUsage/1048576}/{state.Budget/1048576} MiB";
                    }
                }finally{memory->Release();}
                return result;
            }finally{adapter->Release();}
        }
        return "当前渲染设备未找到";
    }

    public static string Read(nint window,long renderLuid=0)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10)) return "需要 Windows 10 或更高版本";
        if (window==0) return "游戏窗口尚未就绪";
        var monitor=MonitorFromWindow(window,2);
        IDXGIFactory1* factory=null;
        var id=IID.IID_IDXGIFactory1;
        if(CreateDXGIFactory1(&id,(void**)&factory)<0 || factory==null) return "DXGI 查询失败";
        try
        {
            string memory=renderLuid==0?"":RenderMemory(factory,renderLuid)+"\n";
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
                            DXGI_ADAPTER_DESC1 display;
                            string via=renderLuid!=0&&adapter->GetDesc1(&display)>=0?$" · 显示设备 {display.VendorId:X4}:{display.DeviceId:X4}":"";
                            IDXGIOutput6* advanced=null;
                            var iid=IID.IID_IDXGIOutput6;
                            if(output->QueryInterface(&iid,(void**)&advanced)<0 || advanced==null) continue;
                            try
                            {
                                uint flags=0;
                                if(advanced->CheckHardwareCompositionSupport(&flags)<0) continue;
                                DXGI_OUTPUT_DESC1 details;
                                string color=advanced->GetDesc1(&details)>=0?$" · {details.BitsPerColor} bpc · {details.ColorSpace}":"";
                                return $"{memory}{name.Replace(@"\\.\","")}{via}{color} · 硬件合成能力   全屏 {((flags&1)!=0?"支持":"未报告")}   窗口 {((flags&2)!=0?"支持":"未报告")}";
                            }
                            finally { advanced->Release(); }
                        }
                        finally { output->Release(); }
                    }
                }
                finally { adapter->Release(); }
            }
            return memory+"未获得当前显示器的硬件合成能力";
        }
        finally { factory->Release(); }
    }
}

