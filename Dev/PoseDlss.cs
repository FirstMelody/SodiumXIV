namespace FramePerfect;

// SelectMode may run before the framework tick that observes a GPose transition.
// Only coalesce automatic requests. Startup, NR and explicit edits stay independent.
internal sealed class PoseDlss
{
    private sealed record Selection(byte Dynamic,byte Mode,long At);
    private volatile Selection? selected;
    private long lastPose=-10000,deadline;
    private byte pendingDynamic;

    // GraphicsConfig codes and NVSDK_NGX_PerfQuality_Value have different orders.
    internal static int Ngx(byte mode)=>mode switch{1=>5,3=>2,4=>1,5=>0,6=>3,_=>-1};
    internal static bool NeedsMode(byte dynamicActive,byte mode,bool pose)=>
        pose&&dynamicActive==0&&mode is 3 or 4 or 5 or 6;

    internal void Selected(byte dynamicActive,byte mode,int ngx,bool ok,long now){
        selected=ok&&Ngx(mode)>=0&&Ngx(mode)==ngx?new(dynamicActive,mode,now):null;
    }

    internal bool Rebuild(long now,bool pose,bool forced,byte mode,
        (byte Type,byte Dynamic)? previous,(byte Type,byte Dynamic) current){
        if(pose)lastPose=now;
        if(!forced||previous==null||previous.Value.Type!=current.Type||current.Type!=2){
            deadline=0;
            selected=null;
            return forced&&previous.HasValue&&previous.Value!=current;
        }
        if(previous.Value.Dynamic!=current.Dynamic){
            pendingDynamic=current.Dynamic;
            deadline=now+500;
        }
        if(deadline==0)return false;
        var result=selected;
        if(now-lastPose<=2000&&result!=null&&result.Dynamic==pendingDynamic&&
            result.Mode==mode&&now-result.At<=2000){
            deadline=0;
            selected=null;
            return false;
        }
        if(now<deadline)return false;
        deadline=0;
        return true;
    }

    internal void Applied()=>deadline=0;
}
