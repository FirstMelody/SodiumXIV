namespace FramePerfect;

// Disable hooks before Close. The sign bit closes admission atomically, even
// for a detour dispatched before Disable that has not entered managed code yet.
internal sealed class CallbackLifetime
{
    private const int Closed=int.MinValue;
    private int references;
    private Action? cleanup;

    internal Lease Enter()
    {
        int count=Volatile.Read(ref references);
        while(count>=0){
            int before=Interlocked.CompareExchange(ref references,count+1,count);
            if(before==count)return new Lease(this);
            count=before;
        }
        return default;
    }

    internal void Close(Action action)
    {
        if(Interlocked.CompareExchange(ref cleanup,action,null)!=null)return;
        if(Interlocked.Or(ref references,Closed)==0)Finish();
    }

    private void Leave()
    {
        if(Interlocked.Decrement(ref references)==Closed)Finish();
    }

    // Drop the captured resources even when a disabled hook is still referenced.
    private void Finish()=>Interlocked.Exchange(ref cleanup,static ()=>{})!.Invoke();

    internal readonly struct Lease(CallbackLifetime? owner) : IDisposable
    {
        internal bool Entered=>owner!=null;
        public void Dispose()=>owner?.Leave();
    }
}
