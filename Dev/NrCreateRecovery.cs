namespace FramePerfect;

// Only request a rebuild for a live game evaluation that predates our hooks.
// No managed state, NGX pointers or callback delegates survive plugin unload.
internal sealed class NrCreateRecovery
{
    private nint created;
    private nint missing;
    private int attempted;

    internal void Created(nint handle)
    {
        Volatile.Write(ref created,handle);
        Interlocked.CompareExchange(ref missing,0,handle);
    }

    internal void Released(nint handle)
    {
        Interlocked.CompareExchange(ref created,0,handle);
        Interlocked.CompareExchange(ref missing,0,handle);
    }

    internal void Observe(nint handle)
    {
        if (handle!=Volatile.Read(ref created) && Volatile.Read(ref attempted)==0)
            Volatile.Write(ref missing,handle);
    }

    internal bool TakeRequest(bool active)
    {
        if(!active || Volatile.Read(ref attempted)!=0)return false;
        var handle=Interlocked.Exchange(ref missing,0);
        return handle!=0 && handle!=Volatile.Read(ref created)
            && Interlocked.Exchange(ref attempted,1)==0;
    }
}
