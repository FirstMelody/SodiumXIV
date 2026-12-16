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
    private static string hostPath=typeof(CleanWindowCompat).Assembly.Location;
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
        if(args.Length>=3)hostPath=Path.GetFullPath(args[2]);
        if(args.Length>=2){
            var replacement=new AssemblyLoadContext("NewCleanWindow",true);
            var upgraded=replacement.LoadFromAssemblyPath(Path.GetFullPath(args[1]));
            Check(upgraded.GetName().Name=="CleanWindow" && upgraded.GetName().Version==new Version(1,0,0,2),"Wrong fixture");
            Check(filter.Refresh(true)&&!filter.Attached&&filter.NativePath,"Rebuilt plugin should use native path");
            Console.WriteLine("PASS rebuilt same version uses native path without hooks");
            replacement.Unload();
            filter.Refresh(false);
        }
        foreach(string mode in new[]{"baseline","filter","filter","filter","reload host","legacy upgrade","Harmony only"}){
            var weak=Run(path,filter,mode);
            bool released=Collect(weak);
            Console.WriteLine($"{mode} · collectible context released: {released}");
            // The raw Harmony control on 2.4.2 retains its target. A future
            // Harmony release fixing that should also pass.
            if(mode is not ("Harmony only" or "legacy upgrade"))Check(released,$"{mode} leaked CleanWindow");
        }
    }

    private static bool Collect(WeakReference weak){
        for(int j=0;j<10&&weak.IsAlive;j++){GC.Collect();GC.WaitForPendingFinalizers();}
        return !weak.IsAlive;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference ReloadHost(Capture capture,IDXGISwapChain* game,IDXGISwapChain* foreign){
        var alc=new AssemblyLoadContext("SodiumXIV test",true);
        var host=alc.LoadFromAssemblyPath(hostPath);
        var type=host.GetType(typeof(CleanWindowCompat).FullName!,true)!;
        using(var filter=(IDisposable)Activator.CreateInstance(type,(Action<string>)(_=>{}))!){
            var refresh=type.GetMethod("Refresh",BindingFlags.NonPublic|BindingFlags.Instance)!;
            Check(refresh.Invoke(filter,[true]) is true,"Fresh host failed to attach");
            type.GetMethod("Publish",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[(nint)game]);
            GC.Collect();
            int before=calls;
            capture(foreign);
            Check(calls==before,"Foreign chain leaked through after GC");
            capture(game);
            Check(calls==before+1,"Reloaded host rejected primary chain");
        }
        int count=calls;
        capture(foreign);
        Check(calls==count+1,"Host disposal did not restore original");
        alc.Unload();
        return new WeakReference(alc);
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
        if(mode=="reload host"){
            for(int i=0;i<16;i++){
                var weak=ReloadHost(capture,a,b);
                Check(Collect(weak),$"Leaked host on round {i}");
            }
            Console.WriteLine($"PASS 16 collectible host reloads with CleanWindow resident ({Path.GetFileName(hostPath)})");
        }
        if(mode is "Harmony only" or "legacy upgrade"){
            // Control for the shared patcher's own lifetime, without SodiumXIV.
            var harmony=new Harmony("SodiumXIV.Test.Control");
            harmony.Patch(method,prefix:new HarmonyMethod(typeof(Program),nameof(SkipCapture)));
            capture(b);
            Check(calls==1,"Control prefix not active");
            if(mode=="legacy upgrade")
                Check(!filter.Refresh(true)&&!filter.Attached,"Must not overwrite another owner's patch");
            capture(b);
            Check(calls==1,"Existing prefix lost");
            harmony.Unpatch(method,HarmonyPatchType.Prefix,harmony.Id);
            capture(b);
            Check(calls==2,"Control prefix not removed");
        }
        if(mode=="legacy upgrade"){
            // Developer upgrade from the old Harmony filter in the same process.
            Check(filter.Refresh(true),"Cannot attach after a previous Harmony unpatch");
            CleanWindowCompat.Publish((nint)a);
            capture(b);capture(a);
            Check(calls==3,"Filtering after legacy unpatch failed");
            Check(filter.Refresh(false),"Detach after legacy unpatch failed");
            capture(b);
            Check(calls==4,"Legacy unpatched capture not restored");
        }
        if(mode!="filter"){
            alc.Unload();
            return new WeakReference(alc);
        }
        CleanWindowCompat.Publish((nint)a);
        Check(filter.Refresh(true)&&filter.Refresh(true),"Attach failed");
        using(var other=new CleanWindowCompat(_=>{}))
            Check(!other.Refresh(true)&&!other.Attached,"Duplicate filter accepted");
        Check(Harmony.GetPatchInfo(method)==null,"Filter registered shared Harmony state");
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
