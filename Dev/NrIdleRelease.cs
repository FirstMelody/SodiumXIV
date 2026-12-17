namespace FramePerfect;

// Keep both module references until native teardown returns. No event,
// logger or plugin instance is captured across a hot reload.
internal static class NrStopRetry
{
    private const string Key="SodiumXIV.NR.Stop.v1";
    internal static string Status=>AppDomain.CurrentDomain.GetData(Key) as string??"";
    internal static async Task Run(Func<bool> stop,IDisposable sr)
    {
        AppDomain.CurrentDomain.SetData(Key,"等待 GPU 释放旧实例");
        bool stopped=false;
        try{
            foreach(int ms in new[]{250,1000,3000}){
                await Task.Delay(ms).ConfigureAwait(false);
                if(stop()){stopped=true;break;}
            }
        }catch(Exception){ /* Never unmap a failed native session. */ }
        finally{
            AppDomain.CurrentDomain.SetData(Key,stopped?"":"停止失败，需重启游戏");
            sr.Dispose();
        }
    }
}

// Framework schedules the trim. Only the game Present callback may execute
// it. A rapid re-enable cancels a stale completion without blocking either.
internal sealed class NrIdleRelease
{
    // 0 = enabled, positive = deadline, negative = terminal result.
    private long due;
    internal long Due=>Volatile.Read(ref due);
    internal string Status=>Due switch {
        0=>"运行中", -1=>"工作资源已回收", -2=>"配置要求保留",
        -3=>"运行库不支持回收", _=>"等待回收"
    };
    internal bool Update(bool enabled,bool pressure,long now)
    {
        if(enabled){Interlocked.Exchange(ref due,0);return false;}
        long current=Due;
        if(current<0)return false;
        long deadline=Math.Max(1,now+(pressure?0:5000));
        if(current==0 || (pressure && current>deadline))
            Interlocked.CompareExchange(ref due,deadline,current);
        return true;
    }
    internal void Complete(long expected,int result,long now)
    {
        long next=result switch {1=>-1,2=>-2,0=>now+250,_=>-3};
        Interlocked.CompareExchange(ref due,next,expected);
    }
}
