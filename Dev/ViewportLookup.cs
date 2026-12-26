using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;

namespace FramePerfect;

// #13: each new secondary viewport asks whether the swap chain is wrapped.
// Dalamud 15.0.4.3 enumerates every process module even for Windows DXGI.
internal sealed class ViewportLookup : IDisposable
{
    private static readonly Guid KnownBuild=new("cae70e8e-1db7-486b-9ab4-6155a0958097");
    private static readonly string SystemDxgi=Path.Join(Environment.SystemDirectory,"dxgi.dll");
    private readonly Harmony patch=new("SodiumXIV.ViewportLookup."+Guid.NewGuid().ToString("N"));
    private readonly MethodInfo target,replacement;
    private readonly Dictionary<MethodInfo,MethodBase> originals;
    private static int hits;
    private int disposed;
    private readonly int baseline=TotalHits;
    internal static int TotalHits=>Volatile.Read(ref hits);
    internal int Hits=>TotalHits-baseline;

    internal static ViewportLookup? Install(Assembly host)
    {
        if(host.ManifestModule.ModuleVersionId!=KnownBuild)return null;
        var method=host.GetType("Dalamud.Interface.ImGuiBackend.Helpers.ReShadePeeler")?
            .GetMethod("BelongsInReShadeDll",BindingFlags.Static|BindingFlags.NonPublic,[typeof(nint)]);
        if(method?.ReturnType!=typeof(bool)||Harmony.GetPatchInfo(method)?.Owners.Count>0)return null;
        // Harmony 2.4 keeps old wrappers after unpatch. Require cleanup support.
        var field=typeof(Harmony).Assembly.GetType("HarmonyLib.HarmonySharedState")?
            .GetField("originals",BindingFlags.Static|BindingFlags.NonPublic);
        return field?.GetValue(null) is Dictionary<MethodInfo,MethodBase> table?new(method,table):null;
    }

    private ViewportLookup(MethodInfo method,Dictionary<MethodInfo,MethodBase> table)
    {
        target=method;
        originals=table;
        replacement=patch.Patch(method,prefix:new HarmonyMethod(typeof(ViewportLookup),nameof(Check)));
    }

    [DllImport("kernel32.dll",ExactSpelling=true)]
    private static extern bool GetModuleHandleExW(uint flags,nint address,out nint module);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    private static extern unsafe uint GetModuleFileNameW(nint module,char* path,uint capacity);

    // Anonymous code, third-party wrappers and even a second dxgi.dll in the
    // game directory must still go through the host's full detection.
    private static unsafe bool Check(nint __0,ref bool __result)
    {
        const uint fromAddress=4;
        if(__0==0||!GetModuleHandleExW(fromAddress,__0,out var module))return true;
        try{
            char* path=stackalloc char[512];
            uint length=GetModuleFileNameW(module,path,512);
            if(length==0||length>=512||!new ReadOnlySpan<char>(path,(int)length).Equals(SystemDxgi,StringComparison.OrdinalIgnoreCase))return true;
            Interlocked.Increment(ref hits);
            __result=false;
            return false;
        }finally{NativeLibrary.Free(module);}
    }

    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        patch.Unpatch(target,HarmonyPatchType.Prefix,patch.Id);
        lock(originals)
            if(originals.TryGetValue(replacement,out var original)&&original==target)originals.Remove(replacement);
    }
}
