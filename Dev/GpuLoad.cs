using System.Runtime.InteropServices;
namespace FramePerfect;

// PDH aggregation runs off both the game thread and the output worker.
internal sealed class GpuLoad : IDisposable
{
    [DllImport("pdh.dll")] static extern uint PdhOpenQueryW(nint source,nuint user,out nint query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern uint PdhAddEnglishCounterW(nint query,string path,nuint user,out nint counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(nint query);
    [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterArrayW(nint counter,uint format,ref uint size,out uint count,nint data);
    [StructLayout(LayoutKind.Sequential)]
    struct Item {public nint Name;public uint Status;public double Value;}
    private readonly CancellationTokenSource stop=new();
    private long lastUse,adapter;
    private Task? worker;
    internal sealed record Sample(long Adapter,long Time,int Percent,bool High,bool Board);
    private volatile Sample? latest;
    internal Sample? Read(long luid){
        long now=Environment.TickCount64;
        Interlocked.Exchange(ref lastUse,now);
        Interlocked.Exchange(ref adapter,luid);
        if(luid!=0 && Volatile.Read(ref worker)==null && !stop.IsCancellationRequested)
            lock(stop)worker??=Task.Run(Loop);
        return Peek(luid);
    }
    internal Sample? Peek(long luid){
        long now=Environment.TickCount64;
        var value=latest;
        return value!=null&&value.Adapter==luid&&now-value.Time<2500?value:null;
    }
    private int high,low;
    internal bool Observe(int percent){
        if(percent>=96){high=Math.Min(5,high+1);low=0;}
        else if(high<5||++low>=3){high=low=0;}
        return high==5;
    }
    private async Task Loop(){
        var token=stop.Token;
        try{
            while(!token.IsCancellationRequested){
                nint query=0;
                try{
                    long id=Interlocked.Read(ref adapter);
                    if(id!=0&&Environment.TickCount64-Interlocked.Read(ref lastUse)<2000){
                        using var nv=new NvidiaLoad(id);
                        nint counter=0;
                        // Open PDH only if board telemetry is unavailable.
                        string prefix=$"pid_{Environment.ProcessId}_luid_0x{(uint)(id>>32):x8}_0x{(uint)id:x8}_";
                        high=low=0;
                        while(!token.IsCancellationRequested){
                            int load=nv.Read();
                            bool board=load>=0;
                            if(!board){
                                if((query==0 && (PdhOpenQueryW(0,0,out query)!=0 ||
                                    PdhAddEnglishCounterW(query,@"\GPU Engine(*)\Utilization Percentage",0,out counter)!=0)) ||
                                    PdhCollectQueryData(query)!=0){latest=null;break;}
                                load=Peak(counter,prefix);
                            }
                            latest=load<0?null:new(id,Environment.TickCount64,load,Observe(load),board);
                            if(load<0)high=low=0;
                            await Task.Delay(1000,token).ConfigureAwait(false);
                            if(id!=Interlocked.Read(ref adapter)||Environment.TickCount64-Interlocked.Read(ref lastUse)>2000)break;
                        }
                    }
                }catch(Exception) when(!token.IsCancellationRequested){
                    // A transient driver failure must not stop sampling until reload.
                    latest=null;
                }finally{if(query!=0)PdhCloseQuery(query);}
                await Task.Delay(2000,token).ConfigureAwait(false);
            }
        }catch(OperationCanceledException){}catch(Exception){latest=null;}
    }
    private static unsafe int Peak(nint counter,string prefix){
        uint size=0;
        PdhGetFormattedCounterArrayW(counter,0x200,ref size,out _,0);
        if(size==0||size>16777216)return -1;
        var buffer=System.Buffers.ArrayPool<byte>.Shared.Rent((int)size);
        try{
            fixed(byte* data=buffer){
                if(PdhGetFormattedCounterArrayW(counter,0x200,ref size,out var count,(nint)data)!=0||count>size/sizeof(Item))return -1;
                double peak=-1;
                for(int i=0;i<count;i++){
                    var item=((Item*)data)[i];
                    if(item.Status>1||item.Name==0||!double.IsFinite(item.Value))continue;
                    var name=MemoryMarshal.CreateReadOnlySpanFromNullTerminated((char*)item.Name);
                    if(name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)&&
                        (name.Contains("engtype_3D",StringComparison.OrdinalIgnoreCase)||name.Contains("engtype_Compute",StringComparison.OrdinalIgnoreCase)))
                        peak=Math.Max(peak,item.Value);
                }
                return (int)Math.Round(Math.Clamp(peak,-1,100));
            }
        }finally{System.Buffers.ArrayPool<byte>.Shared.Return(buffer);}
    }
    public void Dispose()=>stop.Cancel();
}
