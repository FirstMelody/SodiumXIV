using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace FramePerfect;

// The separate Lightwarden plugin creates this link only after its first FG request.
// Read the request, not the renderer reply (which can lag or be absent on failure).
internal sealed class LightFrameProbe : IDisposable
{
    private const uint ReadAccess=4, HeaderSize=24;
    internal const string Link=@"Local\Lightwarden.MadeFrames.v1";
    private const int FreshMs=1500;
    private SafeFileHandle? mapping;
    private SafeMemoryMappedViewHandle? view;
    private long retryAt,verifiedUntil,lastOn;
    private bool single;
    private Task<bool>? checking;

    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    private static extern nint OpenFileMappingW(uint access,bool inherit,string name);
    [DllImport("kernel32.dll", ExactSpelling=true)]
    private static extern SafeMemoryMappedViewHandle MapViewOfFile(SafeFileHandle file,uint access,uint high,uint low,nuint size);

    private SafeMemoryMappedViewHandle? Open(string name){
        // An absent link is normal. Don't create a writer or throw on every poll.
        var handle=OpenFileMappingW(ReadAccess,false,name);
        if(handle==0)return null;
        // Retain the object handle with its view. A view alone can outlive the
        // name, leaving us on an orphaned page when LW reloads between polls.
        mapping=new SafeFileHandle(handle,true);
        var map=MapViewOfFile(mapping,ReadAccess,0,0,HeaderSize);
        if(map.IsInvalid){map.Dispose();mapping.Dispose();mapping=null;return null;}
        map.Initialize((ulong)HeaderSize);
        return map;
    }

    internal static bool? Read(SafeBuffer map,long now){
        uint seq=map.Read<uint>(8);
        if(seq==0||(seq&1)!=0)return null;
        Thread.MemoryBarrier();
        uint magic=map.Read<uint>(0),version=map.Read<uint>(4),flags=map.Read<uint>(12);
        long stamp=map.Read<long>(16);
        Thread.MemoryBarrier();
        if(seq!=map.Read<uint>(8)||magic!=0x464D574C||version!=1||stamp<=0||now-stamp is <0 or >FreshMs)return null;
        return (flags&1)!=0;
    }

    internal bool Poll(long now,Func<bool> oneClient,string name=Link){
        if(view==null){
            if(now<retryAt)return false;
            retryAt=now+32;
            view=Open(name);
            if(view==null)return false;
        }
        var on=Read(view,now);
        if(on==null){
            // A concurrent write isn't an off request. Release orphaned links.
            if(lastOn!=0&&now-lastOn<=FreshMs)return single;
            Detach();
            retryAt=now+100;
            return false;
        }
        if(!on.Value){
            if(lastOn!=0){lastOn=verifiedUntil=0;single=false;checking=null;}
            return false;
        }
        lastOn=now;
        // v1 has no process ID. Never attribute a sibling client's request to us.
        if(checking is {IsCompleted:true} done){
            single=done.IsCompletedSuccessfully&&done.Result;
            checking=null;
            verifiedUntil=now+2000;
        }
        if(now>=verifiedUntil)checking??=Task.Run(oneClient);
        return single;
    }

    internal void Detach(){
        view?.Dispose();
        view=null;
        mapping?.Dispose();
        mapping=null;
        retryAt=lastOn=verifiedUntil=0;
        single=false;
        checking=null;
    }

    public void Dispose()=>Detach();
}
