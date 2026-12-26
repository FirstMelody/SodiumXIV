namespace FramePerfect;

// #16: a scaled NGX mode can return the display size for the entire range.
// Publish observations from SelectMode. Only the framework thread can arm
// the game's percentage path, after output retirement and a local refresh.
internal sealed class LockedDlssScale
{
    private sealed record Query(byte Mode,(uint W,uint H) Display,bool Confirmed);
    private volatile Query? observed,applied;
    private Query? requested;

    internal void Observe(byte mode,int ngx,(uint W,uint H) display,(uint W,uint H) optimal,
        (uint W,uint H) min,(uint W,uint H) max)
    {
        if(mode is <3 or >6||ngx!=PoseDlss.Ngx(mode)||display.W==0||display.H==0||
           optimal!=display||min!=display||max!=display){
            observed=null;
            return;
        }
        var previous=observed;
        if(previous==null||previous.Mode!=mode||previous.Display!=display)
            observed=new(mode,display,false);
        else if(!previous.Confirmed)observed=previous with{Confirmed=true};
    }

    internal bool Request(byte mode,(uint W,uint H) display)
    {
        var match=observed;
        if(match is not {Confirmed:true}||match.Mode!=mode||match.Display!=display||match==requested)return false;
        requested=match;
        return true;
    }

    internal bool Activate(byte mode,(uint W,uint H) display)
    {
        var match=requested;
        // A selection that recovered and then regressed during retirement
        // is a new observation, even at the same resolution.
        if(match==null||match.Mode!=mode||match.Display!=display||!ReferenceEquals(match,observed)||match==applied)return false;
        applied=match;
        return true;
    }

    internal bool UsesRatio(byte mode,(uint W,uint H) display)=>
        applied is {} match&&match.Mode==mode&&match.Display==display;

    internal void Reset()=>requested=observed=applied=null;
}
