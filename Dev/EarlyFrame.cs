using Dalamud.Hooking;

namespace FramePerfect;

internal sealed partial class FramePacing
{
    // CN 2026.11.25. Check both the message pump and the downstream Tick.
    private const string LoopSignature =
        "40 53 48 83 EC 60 48 89 6C 24 70 48 8D 4C 24 30 33 ED 45 33 C9 45 33 C0 89 6C 24 20 33 D2 BB 0A 00 00 00 FF 15 ?? ?? ?? ?? 85 C0 0F 84 10 01 00 00";
    private delegate byte LoopDelegate();
    private Hook<LoopDelegate>? loopHook;
    private readonly FrameBoundary boundary=new();
    private volatile bool loopLive;
    private bool probed,reportedEarly;
    internal string WaitStatus => !config.EarlyFrameWait ? "等待位置 · 框架更新" :
        !probed||loopLive&&!boundary.Armed ? "等待位置 · 当前无需提前等待" :
        !loopLive ? "等待位置 · 框架更新（兼容模式）" :
        boundary.Active ? "等待位置 · 消息分发前" : "等待位置 · 框架更新（校验帧顺序中）";

    // A disabled Reloaded.Hooks entry can remain installed until process exit.
    // Keep only bytes observed immediately after our own hook was created in
    // its disabled state. Do not retain the old assembly, hook or delegates.
    private static string LoopKey(nint address)=>$"SodiumXIV.FrameLoop.v1.{address:X}";

    private unsafe void ProbeLoop()
    {
        probed=true;
        try{
            ReadOnlySpan<byte> entry=[0x40,0x53,0x48,0x83,0xec,0x60,0x48,0x89,0x6c,0x24,0x70,0x48,0x8d,0x4c,0x24,0x30];
            ReadOnlySpan<byte> tick=[0x48,0x8b,0x01,0xff,0x50,0x20,0x33,0xc9,0x0f,0xb6,0xd8,0xff,0x15];
            if(!Plugin.SigScanner.TryScanText(LoopSignature,out var address) ||
               !FrameBoundary.Matches(new ReadOnlySpan<byte>((void*)address,entry.Length),entry,
                   AppDomain.CurrentDomain.GetData(LoopKey(address)) as byte[]) ||
               !new ReadOnlySpan<byte>((void*)(address+0x16f),tick.Length).SequenceEqual(tick)){
                log.Warn("Frame loop mismatch, keeping framework timing");
                return;
            }
            loopHook=Plugin.GameInterop.HookFromAddress<LoopDelegate>(address,LoopDetour);
            var disabledEntry=new ReadOnlySpan<byte>((void*)address,entry.Length).ToArray();
            loopHook.Enable();
            AppDomain.CurrentDomain.SetData(LoopKey(address),disabledEntry);
            loopLive=true;
            log.Info("Frame loop timing probe enabled");
        }catch(Exception ex){
            loopLive=false;
            new Teardown(log.Warn).Release(loopHook);
            loopHook=null;
            log.Warn($"Frame loop unavailable: {ex.Message}");
        }
    }

    // Calling Original enters the framework, which can unload us before the
    // loop returns. The first nested update is past the native trampoline.
    [ThreadStatic] private static FramePacing? enteringLoop;
    private CallbackLifetime.Lease loopLease;
    private bool inOriginalLoop;

    private void EnteredFramework()
    {
        if(enteringLoop==this&&inOriginalLoop)LeaveLoop();
    }

    private void LeaveLoop()
    {
        enteringLoop=null;
        inOriginalLoop=false;
        loopLease.Dispose();
    }

    private byte LoopDetour()
    {
        if(enteringLoop!=null||Environment.CurrentManagedThreadId!=mainThreadId){
            using var nested=callbacks.Enter();
            return nested.Entered?loopHook!.Original():loopHook!.OriginalDisposeSafe();
        }
        loopLease=callbacks.Enter();
        if(!loopLease.Entered)return loopHook!.OriginalDisposeSafe();
        try{
            enteringLoop=this;
            BeforeLoop();
            inOriginalLoop=true;
            return loopHook!.Original();
        }finally{
            if(enteringLoop==this)LeaveLoop();
        }
    }

    private void BeforeLoop()
    {
        if(loopLive&&boundary.Enter(Environment.CurrentManagedThreadId)){
            try{WaitForFrame();}
            catch(Exception ex){
                loopLive=false;
                log.Warn($"Early timing failed, reverting to framework: {ex.Message}");
            }
        }
    }
}
