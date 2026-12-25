namespace FramePerfect;

internal static class TailGuardTests
{
    private static void Check(bool ok,string reason){if(!ok)throw new Exception("#13 "+reason);}
    internal static void Run(){
        var g=new TailGuard();
        long now=1000;
        for(int i=0;i<50;i++)Check(!g.Hold(false,now+=10),"never hold before the first marker");
        Check(!g.Hold(true,now+=10)&&g.Held==0,"marker");
        // The recording: single frames and about 100 ms at 101 fps.
        foreach(int count in new[]{1,3,10}){
            for(int i=0;i<count;i++)Check(g.Hold(false,now+=10),$"hold {count}");
            Check(!g.Hold(true,now+=10)&&g.Ended==count,$"resume {count}");
            Check(!g.Hold(true,now+=10)&&g.Ended==0,"resume is reported once");
        }
        Check(g.Held==14&&g.Longest==50&&g.Released==0,"totals");
        // Dalamud stopped drawing: show the game again, at any frame rate.
        foreach(var (step,limit) in new[]{(2,150),(10,30),(100,12),(2000,12)}){
            Check(!g.Hold(true,now+=step),"armed");
            int held=0;
            while(g.Hold(false,now+=step))Check(++held<=limit,$"frozen at {step} ms");
            Check(held==limit,$"held {held}/{limit} at {step} ms");
            for(int i=0;i<100;i++)Check(!g.Hold(false,now+=step),"released until the marker returns");
        }
        Check(g.Released==4,"released");
        Check(!g.Hold(true,now+=10),"armed before reset");
        g.Reset();
        Check(!g.Hold(false,now+=10),"a new output has no previous frame");

        var d=new TailGuard();
        Check(d.Report.EndsWith("放行 0"),"no detail without missing markers");
        d.Observe(true,true,12,1);
        d.Observe(false,false,2.2,.5);  // right after the previous frame
        d.Observe(false,true,12,1.5);
        d.Observe(true,true,2.2,1);     // the next frame follows at once
        d.Observe(true,true,2.2,1);
        Check(d.Report.EndsWith("卫月未绘制 1 · 已绘制但标记丢失 1 · 紧跟上一帧 1 · 下一帧紧跟 1 · Present 平均 1.00 ms"),d.Report);

        var h=new HideWatch();
        Check(h.Observe(null,now)==null&&h.Short==0,"visible");
        Check(!h.Active&&h.Observe("cut",now+=10)==null&&h.Active&&h.Observe("",now+=10)==null,"hidden");
        Check(h.Observe(null,now+=10)=="cut · 2 帧 / 20 ms"&&h.Short==1&&h.Observe(null,now+=10)==null,"flicker");
        h.Observe("cut",now+=10);
        Check(h.Observe(null,now+=HideWatch.ShortMs)==null&&h.Short==1,"a cutscene is not a flicker");
        Console.WriteLine("PASS #13 missing window layer: hold, release, reset");
    }
}
