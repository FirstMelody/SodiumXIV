// SodiumXIV integration for Lightwarden. AGPL-3.0-or-later.
using System.Reflection;
using System.Runtime.InteropServices;
using Dalamud.Hooking;

namespace Lightwarden;

// Only for entries validated by the panel's game self-test. Reloaded leaves a
// disabled forwarding jump on every unload. API 15's public backend argument
// is ignored, so bind Dalamud's tracked SafetyHook implementation locally.
// Never change the process-wide backend or write back game code ourselves.
internal sealed class RestoringHook<T> : IDisposable where T : Delegate
{
    private readonly Hook<T> hook;
    private readonly T restored;
    private readonly object gate = new();
    private bool closed;
    private int users;

    internal RestoringHook(nint address, T detour)
    {
        var type = typeof(Hook<>).Assembly.GetType("Dalamud.Hooking.Internal.SafetyHookHook`1")
            ?.MakeGenericType(typeof(T));
        var ctor = type?.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null,
            [typeof(nint), typeof(T), typeof(Assembly)], null);
        if (ctor == null || !typeof(Hook<T>).IsAssignableFrom(type))
            throw new NotSupportedException("当前 Dalamud 不支持可还原的 SafetyHook，已跳过该功能。");
        restored = Marshal.GetDelegateForFunctionPointer<T>(address);
        hook = (Hook<T>)ctor.Invoke(BindingFlags.DoNotWrapExceptions, null,
            [address, detour, typeof(RestoringHook<T>).Assembly], null);
    }

    internal void Enable() => hook.Enable();

    internal readonly struct Call(RestoringHook<T>? owner, T original) : IDisposable
    {
        internal T Original { get; } = original;
        public void Dispose() => owner?.Leave();
    }

    internal Call Enter()
    {
        lock (gate)
        {
            // A callback already on its way into managed code can arrive after
            // Disable. The entry is restored by then; its trampoline may be gone.
            if (closed) return new(null, restored);
            var original = hook.Original;
            users++;
            return new(this, original);
        }
    }

    private void Leave()
    {
        lock (gate)
            if (--users == 0 && closed) hook.Dispose();
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (closed) return;
            hook.Disable();
            closed = true;
            if (users == 0) hook.Dispose();
        }
    }
}
