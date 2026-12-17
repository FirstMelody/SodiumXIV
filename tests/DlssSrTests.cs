using System.Runtime.InteropServices;

namespace FramePerfect;

internal static class DlssSrTests
{
    internal static void Run(){
        const string bin="160_E658700.bin",dll="nvngx_dlss.dll",sr="NVIDIA Deep Learning SuperSampling";
        if(!DlssSrModule.Identity(bin,sr,"NVIDIA")||!DlssSrModule.Identity(dll,sr,"NVIDIA")||
            DlssSrModule.Identity(bin,"NVIDIA DLSS-G MFGLW","NVIDIA")||DlssSrModule.Identity("_nvngx.dll",sr,"NVIDIA")||
            DlssSrModule.Identity(bin,sr,"other")||DlssSrModule.Identity(dll,"NVIDIA DLSS Ray Reconstruction","NVIDIA")||
            ModuleInventory.Identify(bin,"其他","CL 38955375 "+sr)!="DLSS SR"||
            ModuleInventory.Identify(bin,"其他","CL 39026150 NVIDIA DLSS-G MFGLW")!="DLSS-G")throw new Exception("SR identity");
        Console.WriteLine("PASS SR/FG cached identities, driver and RR exclusions");
        if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("SR_TEST_DLL") is not {Length:>0} source||
            Environment.GetEnvironmentVariable("FG_TEST_DLL") is not {Length:>0} fg)return;
        var root=Directory.CreateTempSubdirectory();
        var modules=new HashSet<nint>();
        nint Load(string path,string dir,string name){
            var dest=Path.Combine(root.CreateSubdirectory(dir).FullName,name);
            File.Copy(path,dest);
            var handle=NativeLibrary.Load(dest);
            modules.Add(handle);
            return handle;
        }
        void Unload(nint handle){
            if(!modules.Remove(handle))throw new Exception("duplicate handle");
            NativeLibrary.Free(handle);
        }
        void CheckSr(nint expected,string name){
            using var lease=DlssSrModule.Acquire(out var why)??throw new Exception("SR not found: "+why);
            if(!lease.Label.StartsWith(name)||lease.Evaluate!=NativeLibrary.GetExport(expected,"NVSDK_NGX_D3D11_EvaluateFeature"))
                throw new Exception("bound wrong NGX implementation");
        }
        try{
            var normal=Load(source,"normal",dll);
            CheckSr(normal,dll);
            Unload(normal);
            var other=Load(fg,"fg",bin);
            if(DlssSrModule.Acquire(out _)!=null)throw new Exception("FG only bound as SR or normal DLL retained");
            var cache=Load(source,"cache",bin);
            if(other==cache)throw new Exception("test loader deduplicated cache files");
            for(int i=0;i<12;i++)CheckSr(cache,bin);
            var duplicate=Load(source,"duplicate",dll);
            if(DlssSrModule.Acquire(out _)!=null)throw new Exception("ambiguous SR binding");
            Unload(duplicate);
            using(var held=DlssSrModule.Acquire(out var why)??throw new Exception(why)){
                Unload(cache);
                CheckSr(cache,bin);
                held.Dispose();
            }
            if(DlssSrModule.Acquire(out _)!=null)throw new Exception("cached SR leaked");
            Unload(other);
            Console.WriteLine("PASS actual NVIDIA DLL, same-name FG + SR bins, FG only, duplicate SR, retained reference and 12 rebinds");
        }finally{
            foreach(var module in modules)NativeLibrary.Free(module);
            root.Delete(true);
        }
    }
}
