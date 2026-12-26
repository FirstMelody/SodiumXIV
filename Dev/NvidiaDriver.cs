using System.Runtime.InteropServices;
namespace FramePerfect;

internal static class NvidiaDriver
{
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvcuda.dll",ExactSpelling=true)]
    private static extern int cuDriverGetVersion(out int version);

    // Query the driver API without creating a CUDA context or requiring a toolkit.
    internal static int Query()
    {
        try{return cuDriverGetVersion(out int version)==0?version:0;}
        catch(Exception ex) when(ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException){return 0;}
    }

    internal static string? CompatibilityError(bool compatible,Func<int> query,Action<string> log)
    {
        if(!compatible)return null;
        int version=query();
        if(version<1000||version%10!=0){
            log("第三方补帧 · 无法读取 CUDA 驱动接口版本，继续由 SDK 检测");
            return null;
        }
        string api=$"{version/1000}.{version%1000/10}";
        log($"第三方补帧 · CUDA 驱动接口 {api}");
        if(version>=13000)return null;
        return "请将显卡驱动升级至 R580+ 并重启电脑，或改用 FSR FG";
    }
}
