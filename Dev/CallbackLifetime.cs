namespace FramePerfect;

// Disable the hooks before closing. The last callback releases resources without blocking the framework.
internal sealed class CallbackLifetime
{
    private int references=1;
    private Action? cleanup;

    internal Lease Enter()
    {
        Interlocked.Increment(ref references);
        return new Lease(this);
    }

    internal void Close(Action action)
    {
        if(Interlocked.CompareExchange(ref cleanup,action,null)==null)Leave();
    }

    private void Leave()
    {
        if(Interlocked.Decrement(ref references)==0)cleanup!();
    }

    internal readonly struct Lease(CallbackLifetime owner) : IDisposable
    {
        public void Dispose()=>owner.Leave();
    }
}
