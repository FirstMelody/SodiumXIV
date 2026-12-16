using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using HarmonyLib;
using TerraFX.Interop.DirectX;

namespace FramePerfect;

// Only filter capture. PresentDetour must still forward every Present, including
// those owned by the FSR presenter thread, XeFG and the OBS preview itself.
internal sealed unsafe class CleanWindowCompat(Action<string> log) : IDisposable
{
    private const string Owner = "FirstMelody.SodiumXIV.CleanWindow";
    private static readonly Guid KnownBuild = new("0f96cc3a-d7e8-4e69-b127-62cae8f52c1f");
    private static nint primary;
    internal bool NativePath { get; private set; }
    internal static bool NeedsFilter(Version? version,Guid build) =>
        version==new Version(1,0,0,2) && build==KnownBuild;
    private readonly object gate = new();
    private MethodInfo? target;
    private IDisposable? detour;
    private Semaphore? ownership;
    private AssemblyLoadContext? context;
    private bool disposed;
    internal bool Attached => Volatile.Read(ref target)!=null;

    internal static void Publish(nint address) => Volatile.Write(ref primary,address);

    private static bool CaptureGameOnly(IDXGISwapChain* chain) =>
        chain!=null && (nint)chain==Volatile.Read(ref primary);

    internal bool Refresh(bool loaded)
    {
        lock(gate){
            if(disposed)return false;
            NativePath=false;
            if(!loaded)return Detach();
            try{
                Assembly? found=null;
                foreach(var assembly in AppDomain.CurrentDomain.GetAssemblies()){
                    if(assembly.IsDynamic || assembly.GetName().Name!="CleanWindow")continue;
                    var alc=AssemblyLoadContext.GetLoadContext(assembly);
                    if(alc==null || !AssemblyLoadContext.All.Contains(alc))continue;
                    if(found!=null)return false;
                    found=assembly;
                }
                if(found==null)return false;
                // Never inspect or patch methods of a different build, including
                // an upstream rebuild released under the same version number.
                if(!NeedsFilter(found.GetName().Version,found.ManifestModule.ModuleVersionId)){
                    if(!Detach())return false;
                    NativePath=true;
                    return true;
                }
                if(target?.Module.Assembly==found)return true;
                if(!Detach())return false;
                var type=found.GetType("CleanWindow.CleanCapture",true)!;
                var method=type.GetMethod("CaptureFrame",BindingFlags.NonPublic|BindingFlags.Instance,
                    null,[typeof(IDXGISwapChain*)],null);
                if(method==null||method.ReturnType!=typeof(void)||method.IsGenericMethod)return false;
                Install(method);
                return true;
            }catch(Exception e){
                log("CleanWindow 兼容初始化失败 · "+e.GetBaseException().Message);
                Detach();
                return false;
            }
        }
    }

    // Harmony.Unpatch keeps the original MethodInfo in process-wide tables.
    // Use the bundled MonoMod factory directly so the only detour we own is
    // disposable. Never edit Harmony's shared dictionaries or another patch.
    private void Install(MethodInfo method)
    {
        // Cover overlapping SodiumXIV load contexts during developer reload.
        var claim=new Semaphore(1,1,$"{Owner}.{Environment.ProcessId}");
        if(!claim.WaitOne(0)){
            claim.Dispose();
            throw new InvalidOperationException("另一个实例正在过滤抓帧");
        }
        ownership=claim;
        context=AssemblyLoadContext.GetLoadContext(method.Module.Assembly)!;
        context.Unloading+=OnUnload;
        if(!AssemblyLoadContext.All.Contains(context))
            throw new InvalidOperationException("CleanWindow 正在卸载");
        if(Harmony.GetPatchInfo(method)?.Owners.Count>0)
            throw new InvalidOperationException("抓帧方法已有其他补丁");

        // Dalamud embeds MonoMod in 0Harmony. Resolve only during install,
        // before applying anything. An incompatible API trips the existing
        // capture conflict guard instead of falling back to a permanent patch.
        var assembly=typeof(Harmony).Assembly;
        var factory=assembly.GetType("MonoMod.Core.DetourFactory",true)!;
        var current=factory.GetProperty("Current")!.GetValue(null)!;
        var create=factory.GetMethod("CreateDetour")!;
        var contract=assembly.GetType("MonoMod.Core.ICoreDetourBase",true)!;
        var apply=contract.GetMethod("Apply")!;
        var applied=contract.GetProperty("IsApplied")!;
        var definition=assembly.GetType("MonoMod.Utils.DynamicMethodDefinition",true)!;
        using var copy=(IDisposable)Activator.CreateInstance(definition,method)!;
        var original=(MethodInfo)definition.GetMethod("Generate",Type.EmptyTypes)!.Invoke(copy,null)!;
        var wrapper=BuildFilter(method.DeclaringType!,original);
        detour=(IDisposable)create.Invoke(null,[current,method,wrapper,false])!;
        apply.Invoke(detour,null);
        if(applied.GetValue(detour) is not true)
            throw new InvalidOperationException("无法确认兼容补丁");
        Volatile.Write(ref target,method);
        log("CleanWindow 1.0.0.2 · 已启用游戏主交换链过滤");
    }

    private static DynamicMethod BuildFilter(Type captureType,MethodInfo original)
    {
        // The copy has an explicit 'this' argument. Rejected chains return
        // before CleanWindow touches their D3D device. No per-frame reflection.
        Type[] signature=[captureType,typeof(IDXGISwapChain*)];
        if(!original.IsStatic || original.ReturnType!=typeof(void) ||
           !original.GetParameters().Select(p=>p.ParameterType).SequenceEqual(signature))
            throw new InvalidOperationException("抓帧方法签名不匹配");
        var wrapper=new DynamicMethod("SodiumXIV_FilterCapture",typeof(void),signature,typeof(CleanWindowCompat),true);
        var il=wrapper.GetILGenerator();
        var done=il.DefineLabel();
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call,typeof(CleanWindowCompat).GetMethod(nameof(CaptureGameOnly),BindingFlags.NonPublic|BindingFlags.Static)!);
        il.Emit(OpCodes.Brfalse_S,done);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call,original);
        il.MarkLabel(done);
        il.Emit(OpCodes.Ret);
        return wrapper;
    }

    private void OnUnload(AssemblyLoadContext unloading){
        lock(gate)if(context==unloading)Detach();
    }

    private bool Detach(){
        var attached=Interlocked.Exchange(ref target,null)!=null;
        try{
            detour?.Dispose();
            detour=null;
        }catch(Exception e){
            log("CleanWindow 过滤卸载失败 · "+e.GetBaseException().Message);
            return false;
        }
        if(context!=null)context.Unloading-=OnUnload;
        context=null;
        if(ownership!=null){
            Publish(0);
            ownership.Release();
            ownership.Dispose();
            ownership=null;
        }
        if(attached)log("CleanWindow · 已移除交换链过滤");
        return true;
    }

    public void Dispose(){
        lock(gate){
            disposed=true;
            Detach();
        }
    }
}
