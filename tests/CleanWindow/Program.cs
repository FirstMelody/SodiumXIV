using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Diagnostics;
using System.Security.Cryptography;
using FramePerfect;
using HarmonyLib;
using TerraFX.Interop.DirectX;

unsafe class Program
{
    private delegate void Capture(IDXGISwapChain* chain);
    private static int calls;
    [UnmanagedCallersOnly] private static uint AddRef(nint self){Interlocked.Increment(ref calls);return 2;}
    [UnmanagedCallersOnly] private static uint Release(nint self)=>1;
    [UnmanagedCallersOnly] private static int NoDevice(nint self,Guid* id,void** result){
        *result=null;
        return unchecked((int)0x80004002);
    }
    private static void Check(bool value,string message){if(!value)throw new Exception(message);}
    private static void Main(string[] args){
        string path=Path.GetFullPath(args[0]);
        Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))==
            "8ABA7CDF6E6EE594362EE1912F451348BB5B81D272F4A5B4B278F4C5E1623EE5","Expected CleanWindow 1.0.0.2");
        string home=Environment.GetEnvironmentVariable("DALAMUD_HOME")!;
        AssemblyLoadContext.Default.Resolving+=(context,name)=>{
            string file=Path.Combine(home,name.Name+".dll");
            return File.Exists(file)?context.LoadFromAssemblyPath(file):null;
        };
        var known=new Guid("0f96cc3a-d7e8-4e69-b127-62cae8f52c1f");
        Check(CleanWindowCompat.NeedsFilter(new Version(1,0,0,2),known),"Missing known version");
        Check(!CleanWindowCompat.NeedsFilter(new Version(1,0,0,2),Guid.NewGuid()),"Rebuilt DLL must be skipped");
        Check(!CleanWindowCompat.NeedsFilter(new Version(1,0,0,3),known),"New version must be skipped");
        Console.WriteLine("PASS known version, same-version rebuild, newer version");
        using var filter=new CleanWindowCompat(Console.WriteLine);
        Check(!filter.Refresh(true),"Missing assembly must fall back");
        if(args.Length==2){
            var replacement=new AssemblyLoadContext("NewCleanWindow",true);
            var upgraded=replacement.LoadFromAssemblyPath(Path.GetFullPath(args[1]));
            Check(upgraded.GetName().Name=="CleanWindow" && upgraded.GetName().Version==new Version(1,0,0,2),"Wrong fixture");
            Check(filter.Refresh(true)&&!filter.Attached&&filter.NativePath,"Rebuilt plugin should use native path");
            Console.WriteLine("PASS rebuilt same version uses native path without hooks");
            replacement.Unload();
            filter.Refresh(false);
        }
        foreach(string mode in new[]{"baseline","Harmony only","filter","filter","filter"}){
            var weak=Run(path,filter,mode);
            for(int j=0;j<5&&weak.IsAlive;j++){GC.Collect();GC.WaitForPendingFinalizers();}
            Console.WriteLine($"{mode} · collectible context released: {!weak.IsAlive}");
        }
    }

    private static bool SkipCapture()=>false;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference Run(string path,CleanWindowCompat filter,string mode){
        var alc=new AssemblyLoadContext("CleanWindow",true);
        var asm=alc.LoadFromAssemblyPath(path);
        var type=asm.GetType("CleanWindow.CleanCapture",true)!;
        object instance=RuntimeHelpers.GetUninitializedObject(type);
        var method=type.GetMethod("CaptureFrame",BindingFlags.Instance|BindingFlags.NonPublic)!;
        var capture=method.CreateDelegate<Capture>(instance);
        // A stub with no D3D device exits CaptureFrame before GPU operations.
        nint* table=stackalloc nint[18];
        table[1]=(nint)(delegate* unmanaged<nint,uint>)&AddRef;
        table[2]=(nint)(delegate* unmanaged<nint,uint>)&Release;
        table[7]=(nint)(delegate* unmanaged<nint,Guid*,void**,int>)&NoDevice;
        nint game=(nint)table,foreign=(nint)table;
        var a=(IDXGISwapChain*)&game;
        var b=(IDXGISwapChain*)&foreign;
        calls=0;
        capture(b);
        Check(calls==1,"Stub did not reach capture");
        if(mode=="Harmony only"){
            // Control for the shared patcher's own lifetime, without SodiumXIV.
            var harmony=new Harmony("SodiumXIV.Test.Control");
            harmony.Patch(method,prefix:new HarmonyMethod(typeof(Program),nameof(SkipCapture)));
            capture(b);
            Check(calls==1,"Control prefix not active");
            harmony.Unpatch(method,HarmonyPatchType.Prefix,harmony.Id);
            capture(b);
            Check(calls==2,"Control prefix not removed");
        }
        if(mode!="filter"){
            alc.Unload();
            return new WeakReference(alc);
        }
        CleanWindowCompat.Publish((nint)a);
        Check(filter.Refresh(true)&&filter.Refresh(true),"Attach failed");
        capture(b);capture(a);
        Check(calls==2,"Game or foreign chain routed incorrectly");
        CleanWindowCompat.Publish((nint)b);
        capture(a);capture(b);
        Check(calls==3,"Swap chain replacement failed");
        CleanWindowCompat.Publish(0);
        capture(a);capture(b);
        Check(calls==3,"No primary chain must skip capture");
        CleanWindowCompat.Publish((nint)a);
        for(int i=0;i<10000;i++)capture(b);
        var watch=new Stopwatch();
        long before=GC.GetAllocatedBytesForCurrentThread();
        watch.Start();
        for(int i=0;i<1000000;i++)capture(b);
        watch.Stop();
        long bytes=GC.GetAllocatedBytesForCurrentThread()-before;
        Check(calls==3&&bytes==0,"Unexpected capture or allocation");
        Console.WriteLine($"PASS 1M rejected calls, {bytes} B, {watch.Elapsed.TotalNanoseconds/1000000:F1} ns/call");
        filter.Refresh(false);
        capture(b);
        Check(calls==4,"Detach did not restore capture");
        Check(filter.Refresh(true),"Reattach failed");
        alc.Unload();
        Check(!filter.Attached,"Filter remained attached");
        capture(b);
        Check(calls==5,"Unload did not restore capture");
        return new WeakReference(alc);
    }
}
