namespace FramePerfect;

// Only used on setup failure or unload. One broken subscription or hook must
// not prevent cleanup of unrelated hooks, the native runtime and the log pump.
internal readonly struct Teardown(Action<string> warn)
{
    internal void Run(Action action)
    {
        try{action();}
        catch(Exception e){Report(action.Method.Name,e);}
    }

    internal void Release(IDisposable? item)
    {
        if(item==null)return;
        try{item.Dispose();}
        catch(Exception e){Report(item.GetType().Name,e);}
    }

    private void Report(string name,Exception e)
    {
        try{warn($"清理失败 · {name} · {e.GetBaseException().Message}");}
        catch(Exception){ /* Log service may already have shut down. */ }
    }
}
