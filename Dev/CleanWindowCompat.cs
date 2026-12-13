using System.Reflection;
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
    private AssemblyLoadContext? context;
    private bool disposed;
    internal bool Attached => Volatile.Read(ref target)!=null;

    internal static void Publish(nint address) => Volatile.Write(ref primary,address);

    private static bool CaptureGameOnly(IDXGISwapChain* __0) =>
        __0!=null && (nint)__0==Volatile.Read(ref primary);

    internal bool Refresh(bool loaded)
    {
        lock(gate){
            if(disposed)return false;
            NativePath=false;
            if(!loaded){Detach();return true;}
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
                    Detach();
                    NativePath=true;
                    return true;
                }
                if(target?.Module.Assembly==found)return true;
                Detach();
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

    private void Install(MethodInfo method)
    {
        var harmony=new Harmony(Owner);
        if(Harmony.GetPatchInfo(method)?.Owners.Contains(Owner)==true)
            throw new InvalidOperationException("已存在兼容补丁");
        var prefix=typeof(CleanWindowCompat).GetMethod(nameof(CaptureGameOnly),BindingFlags.NonPublic|BindingFlags.Static)!;
        context=AssemblyLoadContext.GetLoadContext(method.Module.Assembly)!;
        context.Unloading+=OnUnload;
        target=method;
        harmony.Patch(method,prefix:new HarmonyMethod(prefix));
        if(Harmony.GetPatchInfo(method)?.Prefixes.Any(p=>p.owner==Owner && p.PatchMethod==prefix)!=true)
            throw new InvalidOperationException("无法确认兼容补丁");
        log("CleanWindow 1.0.0.2 · 已启用游戏主交换链过滤");
    }

    private void OnUnload(AssemblyLoadContext unloading){
        lock(gate)if(context==unloading)Detach();
    }

    private void Detach(){
        if(context!=null)context.Unloading-=OnUnload;
        context=null;
        var method=target;
        target=null;
        if(method==null)return;
        try{
            new Harmony(Owner).Unpatch(method,HarmonyPatchType.Prefix,Owner);
            log("CleanWindow · 已移除交换链过滤");
        }catch(Exception e){log("CleanWindow 过滤卸载失败 · "+e.GetBaseException().Message);}
    }

    public void Dispose(){
        lock(gate){
            disposed=true;
            Detach();
            Publish(0);
        }
    }
}
