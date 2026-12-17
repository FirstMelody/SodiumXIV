using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace FramePerfect;

// NVIDIA's cache can map SR and FG from different paths with identical .bin names.
// Acquire a counted reference by address before looking up any entry point.
internal sealed class DlssSrModule : IDisposable
{
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern bool GetModuleHandleExW(uint flags,nint address,out nint handle);
    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
    static extern uint GetModuleFileNameW(nint handle,StringBuilder path,int size);

    private nint handle;
    internal readonly nint Create,Evaluate,Release;
    internal readonly string Label;
    private DlssSrModule(nint module,nint create,nint evaluate,nint release,string label){
        handle=module;Create=create;Evaluate=evaluate;Release=release;Label=label;
    }

    internal static bool Candidate(string name)=>name.Equals("nvngx_dlss.dll",StringComparison.OrdinalIgnoreCase)||
        name.EndsWith(".bin",StringComparison.OrdinalIgnoreCase);
    internal static bool Identity(string name,string? product,string? vendor)=>
        Candidate(name)&&(vendor is "NVIDIA" or "NVIDIA Corporation")&&
        (string.Equals(product?.Trim(),"NVIDIA Deep Learning SuperSampling",StringComparison.OrdinalIgnoreCase)||
         (name.Equals("nvngx_dlss.dll",StringComparison.OrdinalIgnoreCase)&&product=="NVIDIA DLSS"));

    internal static DlssSrModule? Acquire(out string reason){
        reason="等待 DLSS 超分模块";
        const uint FromAddress=4,Unchanged=2;
        using var process=Process.GetCurrentProcess();
        DlssSrModule? selected=null;
        try{
            foreach(ProcessModule module in process.Modules){
                using(module){
                    if(!Candidate(module.ModuleName)||!GetModuleHandleExW(FromAddress,module.BaseAddress,out var held))continue;
                    try{
                        if(held!=module.BaseAddress)continue;
                        var path=new StringBuilder(32768);
                        uint n=GetModuleFileNameW(held,path,path.Capacity);
                        if(n==0||n>=path.Capacity||!string.Equals(path.ToString(),module.FileName,StringComparison.OrdinalIgnoreCase))continue;
                        var info=FileVersionInfo.GetVersionInfo(module.FileName);
                        if(!Identity(module.ModuleName,info.ProductName,info.CompanyName)){
                            if(module.ModuleName.EndsWith(".dll",StringComparison.OrdinalIgnoreCase))reason="DLSS 超分模块身份不符";
                            else if(info.ProductName?.Contains("DLSS-G")==true&&reason=="等待 DLSS 超分模块")reason="仅检测到 DLSS-G，等待超分模块";
                            continue;
                        }
                        bool Entry(string suffix,out nint entry)=>
                            NativeLibrary.TryGetExport(held,"NVSDK_NGX_D3D11_"+suffix,out entry)&&
                            GetModuleHandleExW(FromAddress|Unchanged,entry,out var owner)&&owner==held;
                        if(!Entry("CreateFeature",out var create)||!Entry("EvaluateFeature",out var evaluate)||!Entry("ReleaseFeature",out var release)){
                            reason="DLSS 超分模块缺少 DX11 接口";
                            continue;
                        }
                        if(selected!=null){
                            reason="检测到多个 DLSS 超分模块";
                            return null;
                        }
                        selected=new(held,create,evaluate,release,$"{module.ModuleName} · {info.FileVersion} · {info.OriginalFilename}");
                        held=0; // ownership moves to the returned lease
                    }
                    catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){
                        reason="无法读取 DLSS 模块信息";
                    }
                    finally{if(held!=0)NativeLibrary.Free(held);}
                }
            }
            var result=selected;
            selected=null;
            if(result!=null)reason="";
            return result;
        }finally{selected?.Dispose();}
    }

    public void Dispose(){
        var module=Interlocked.Exchange(ref handle,0);
        if(module!=0)NativeLibrary.Free(module);
    }
}
