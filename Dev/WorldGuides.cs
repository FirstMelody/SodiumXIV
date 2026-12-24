using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration
{
    private delegate* unmanaged<nint,nint,int,int> worldGuideCapture;
    private WorldGuideMarkers? guideMarkers;
    internal int GuidePairs {get;private set;}
    private void RegisterGuides(){
        if(worldGuideCapture==null||guideMarkers!=null||!GuidesActive||!Monitor.TryEnter(gate))return;
        try{
            if(!disposed)guideMarkers??=new WorldGuideMarkers(()=>GuidesActive,CaptureGuides);
        }finally{Monitor.Exit(gate);}
    }
    private bool GuidesActive=>!disposed&&Combined&&DlssActive&&DlssXefg&&SeparateHud&&
        !PlainFrames&&!Paused&&!MemoryPressure&&!WideColor;
    private void CaptureGuides(int begin){
        if(!Monitor.TryEnter(gate))return;
        try{
            if(!GuidesActive||engine==0||sessionSource==0||pendingColorChange||worldGuideCapture==null)return;
            var dev=Device.Instance();
            if(dev==null||dev->SwapChain==null||(nint)dev->SwapChain->DXGISwapChain!=sessionSource)return;
            if(worldGuideCapture(engine,sessionSource,begin)>0&&begin==0)GuidePairs++;
        }catch{ /* Never unwind through the ImGui renderer. */ }
        finally{Monitor.Exit(gate);}
    }
}
