using System.Runtime.InteropServices;
namespace FramePerfect;

// Match the DXGI adapter by PCI address. Never assume the game runs on GPU 0.
internal sealed class NvidiaLoad : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Adapter { public long Luid; public uint Handle; }
    [StructLayout(LayoutKind.Sequential)]
    struct Query { public uint Handle,Type; public nint Data; public uint Size; }
    [StructLayout(LayoutKind.Sequential)]
    struct Address { public uint Bus,Device,Function; }
    [StructLayout(LayoutKind.Sequential)]
    struct Utilization { public uint Gpu,Memory; }
    [DllImport("gdi32.dll")] static extern int D3DKMTOpenAdapterFromLuid(ref Adapter adapter);
    [DllImport("gdi32.dll")] static extern int D3DKMTQueryAdapterInfo(ref Query query);
    [DllImport("gdi32.dll")] static extern int D3DKMTCloseAdapter(ref uint handle);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll")] static extern int nvmlInit_v2();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll")] static extern int nvmlShutdown();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll",ExactSpelling=true)] static extern int nvmlDeviceGetHandleByPciBusId_v2(string pci,out nint device);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetUtilizationRates(nint device,out Utilization utilization);
    private bool initialized;
    private nint device;
    internal unsafe NvidiaLoad(long luid){
        try{
            Adapter a=new(){Luid=luid};
            if(D3DKMTOpenAdapterFromLuid(ref a)!=0)return;
            Address address=default;
            try{
                Query q=new(){Handle=a.Handle,Type=6,Data=(nint)(&address),Size=(uint)sizeof(Address)};
                if(D3DKMTQueryAdapterInfo(ref q)!=0)return;
            }finally{D3DKMTCloseAdapter(ref a.Handle);}
            string pci=$"0000:{address.Bus:X2}:{address.Device:X2}.{address.Function}";
            if(nvmlInit_v2()!=0)return;
            initialized=true;
            if(nvmlDeviceGetHandleByPciBusId_v2(pci,out var handle)==0)device=handle;
        }catch(Exception){device=0;}
    }
    internal int Read(){
        if(device!=0)try{
            if(nvmlDeviceGetUtilizationRates(device,out var u)==0&&u.Gpu<=100)return (int)u.Gpu;
        }catch(Exception){device=0;}
        return -1;
    }
    public void Dispose(){
        if(!initialized)return;
        initialized=false;
        device=0;
        try{nvmlShutdown();}catch(EntryPointNotFoundException){}
    }
}
