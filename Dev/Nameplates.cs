using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.IoC;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Common.Math;
using System.Runtime.InteropServices;

namespace FramePerfect;

[StructLayout(LayoutKind.Sequential)]
internal struct PlateBox
{
    public int X,Y,W,H;
    public uint Key;
}

public sealed partial class Plugin
{
    [PluginService] internal static IAddonLifecycle Addons {get;private set;}=null!;
    private bool plateListener,plateError;

    private void UpdateNameplates(FrameGeneration output){
        bool enabled=quality.SmoothNameplates!=false&&!plateError&&output.Combined&&
            output.CanSmoothPlates&&!output.PlainFrames;
        output.PlatesEnabled=enabled&&!output.MemoryPressure&&!GameGui.GameUiHidden&&!output.Paused&&
            Environment.TickCount64>=Volatile.Read(ref output.AreaReadyAt);
        if(enabled==plateListener)return;
        if(!enabled){StopNameplates();return;}
        try{
            Addons.RegisterListener(AddonEvent.PostDraw,"NamePlate",OnPlates);
            plateListener=true;
        }catch(Exception ex){
            plateError=true;
            output.PlatesEnabled=false;
            Write("铭牌平滑 · 无法注册绘制事件 · "+ex.Message);
        }
    }
    private void StopNameplates(){
        if(!plateListener)return;
        Addons.UnregisterListener(AddonEvent.PostDraw,"NamePlate",OnPlates);
        plateListener=false;
    }
    private unsafe void OnPlates(AddonEvent evt,AddonArgs args){
        if(Volatile.Read(ref shuttingDown)!=0||fg is not {PlatesEnabled:true} output)return;
        try{
            var addon=(AddonNamePlate*)args.Addon.Address;
            if(addon==null||!addon->IsVisible||addon->NamePlateObjectArray==null){
                output.PublishPlates([]);
                return;
            }
            Span<PlateBox> boxes=stackalloc PlateBox[50];
            int n=0,slots=Math.Min(AddonNamePlate.NumNamePlateObjects,boxes.Length);
            for(int i=0;i<slots;i++){
                ref var plate=ref addon->NamePlateObjectArray[i];
                if(!plate.IsVisible||plate.NameplateCollision==null)continue;
                Bounds b=default;
                plate.NameplateCollision->GetBounds(&b);
                const int margin=5; // leave room for outlines and a clear outer pixel
                if(b.Width is <8 or >640-2*margin||b.Height is <6 or >160-2*margin)continue;
                // Only match the same slot and baked text region. Never pass
                // game pointers, actor IDs or names to the output worker.
                var bake=plate.BakeData;
                uint key=(uint)(i+1)|((uint)plate.NamePlateKind<<6)|
                    ((uint)(bake.U&1023)<<12)|((uint)(bake.V&1023)<<22);
                boxes[n++]=new(){X=b.Pos1.X-margin,Y=b.Pos1.Y-margin,W=b.Width+2*margin,H=b.Height+2*margin,Key=key};
            }
            output.PublishPlates(boxes[..n]);
        }catch(Exception ex){
            plateError=true;
            output.PlatesEnabled=false;
            Write("铭牌平滑 · 读取失败 · "+ex.Message);
        }
    }
}

internal sealed unsafe partial class FrameGeneration
{
    internal volatile bool PlatesEnabled;
    private delegate* unmanaged<nint,PlateBox*,int,int> plateMotion;
    internal bool CanSmoothPlates=>DlssActive&&DlssXefg&&plateMotion!=null&&(!WideColor||SawRgb10);
    private readonly PlateBox[] plateBoxes=new PlateBox[50];
    private int plateCount;
    private long plateAt;
    private bool sentPlates;
    private void ResetPlateSnapshot(){
        lock(plateBoxes){
            plateCount=0;
            plateAt=0;
        }
    }
    internal void PublishPlates(ReadOnlySpan<PlateBox> boxes){
        lock(plateBoxes){
            boxes.CopyTo(plateBoxes);
            plateCount=boxes.Length;
            plateAt=Environment.TickCount64;
        }
    }
    // SubmitOutput already owns the engine gate. A snapshot is consumed once.
    private void SubmitPlates(){
        if(plateMotion==null)return;
        bool enable=CanSmoothPlates&&PlatesEnabled&&!PlainFrames&&!MemoryPressure;
        if(!enable){
            if(sentPlates){
                ResetPlateSnapshot();
                plateMotion(engine,null,-1);
                sentPlates=false;
            }
            return;
        }
        long now=Environment.TickCount64;
        lock(plateBoxes){
            int count=now-plateAt>100?0:plateCount;
            fixed(PlateBox* p=plateBoxes)plateMotion(engine,p,count);
            plateCount=0;
        }
        sentPlates=true;
    }
}
