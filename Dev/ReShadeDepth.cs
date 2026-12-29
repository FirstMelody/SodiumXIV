using System.IO.MemoryMappedFiles;

namespace FramePerfect;

// Optional tail of SodiumLightControl's per-process mapping. Only the DLSS
// evaluation publishes. Texture addresses are identities, never dereferenced.
// The depth-only layout is still valid with an older controller.
internal sealed class ReShadeDepth : IDisposable
{
    private readonly MemoryMappedViewAccessor view;
    private readonly bool hasMotion;
    private int sequence;
    private bool published;
    private const int Seq=364;

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern long GetTickCount64();

    private ReShadeDepth(MemoryMappedViewAccessor view){
        this.view=view;
        hasMotion=view.Capacity>=432&&view.ReadUInt32(412)==1;
        sequence=view.ReadInt32(Seq);
    }

    internal static ReShadeDepth? Open()
    {
        if(!OperatingSystem.IsWindows())return null;
        try{
            using var map=MemoryMappedFile.OpenExisting(@"Local\SodiumXIV.Light."+Environment.ProcessId,MemoryMappedFileRights.ReadWrite);
            return Attach(map.CreateViewAccessor(0,0));
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException){return null;}
    }

    internal static ReShadeDepth? Attach(MemoryMappedViewAccessor view)
    {
        if(view.Capacity>=416&&view.ReadUInt32(0)==0x584C5753&&view.ReadUInt32(360)==1)
            return new(view);
        view.Dispose();
        return null;
    }

    internal string Status=>Describe(view.ReadInt32(408),false);
    internal string MotionStatus=>hasMotion?Describe(view.ReadInt32(424),true):"控制组件不支持运动校正";
    private static string Describe(int status,bool motion)=>status switch{
        1=>"已对齐",2=>"保留手动缩放或偏移",3=>motion?"运动来源或尺寸不匹配":"深度来源或尺寸不匹配",4=>"创建裁剪纹理失败",
        5=>motion?"未启用运动模糊":"无活动深度滤镜",6=>motion?"Lightwarden 未提供运动矢量":"ReShade 未提供场景深度",
        7=>"ReShade 特效已关闭",8=>"本帧未收到匹配的特效绘制",9=>"绘制期间纹理绑定已更改",_=>"等待缩放画面"
    };

    internal void Publish(nint window,nint source,uint w,uint h,uint outputW,uint outputH,nint motion=0)
    {
        if(window==0||source==0||w==0||h==0||w>=outputW||h>=outputH||
           outputW>16384||outputH>16384||Math.Abs((long)w*outputH-(long)h*outputW)>outputW+outputH){
            Clear();
            return;
        }
        sequence=unchecked((sequence&~1)+2);
        if(sequence==0)sequence=2;
        view.Write(Seq,sequence-1);
        Thread.MemoryBarrier();
        view.Write(368,(long)window);
        view.Write(376,(long)source);
        view.Write(384,OperatingSystem.IsWindows()?GetTickCount64():Environment.TickCount64);
        view.Write(392,w);view.Write(396,h);
        view.Write(400,outputW);view.Write(404,outputH);
        if(hasMotion)view.Write(416,(long)motion);
        Thread.MemoryBarrier();
        view.Write(Seq,sequence);
        published=true;
    }

    internal void Clear(){
        if(!published||view.ReadInt32(Seq)!=sequence)return;
        published=false;
        view.Write(Seq,0);
        view.Write(408,0);
        if(hasMotion){
            view.Write(416,0L);
            view.Write(424,0);
        }
    }

    public void Dispose(){
        Clear();
        view.Dispose();
    }
}
