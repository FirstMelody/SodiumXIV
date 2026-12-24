using Dalamud.Bindings.ImGui;
namespace FramePerfect;

// The editor brackets only its world channel. No native pointer crosses the
// plugin boundary. Keep both delegates rooted while the draw list is pending.
internal sealed unsafe class WorldGuideMarkers : IDisposable
{
    private const string Key="SodiumXIV.WorldGuides.v1";
    private readonly Func<bool> active;
    private readonly Action<bool> mark;
    private readonly ImDrawCallback begin,end;
    private volatile bool disposed;

    internal WorldGuideMarkers(Func<bool> active,Action<int> capture){
        this.active=active;
        mark=Mark;
        begin=(_,_)=>{if(!disposed)capture(1);};
        end=(_,_)=>{if(!disposed)capture(0);};
        AppDomain.CurrentDomain.SetData(Key,mark);
    }
    private void Mark(bool start){
        try{
            if(!disposed&&active())ImGui.GetBackgroundDrawList().AddCallback(start?begin:end,null);
        }catch{ /* The editor can still draw without the optional markers. */ }
    }
    public void Dispose(){
        disposed=true;
        if(ReferenceEquals(AppDomain.CurrentDomain.GetData(Key),mark))
            AppDomain.CurrentDomain.SetData(Key,null);
    }
}
