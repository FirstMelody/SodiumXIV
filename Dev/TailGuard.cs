namespace FramePerfect;

// ReShade reports the frame before Dalamud draws. If the ImGui end marker is
// missing, that image has no plugin windows. Keep the previous frame for a
// moment, but never freeze the output when Dalamud has stopped drawing.
internal sealed class TailGuard
{
    internal const int MinFrames=12,MinMs=300;
    private bool expected;
    private int run;
    private long since;
    internal int Missing {get;private set;}
    internal int Held {get;private set;}
    internal int Longest {get;private set;}
    internal int Released {get;private set;}
    // Where the marker got lost: Dalamud never drew, or drew without reaching it.
    private int undrawn,shortBefore,shortAfter;
    private double presentMs;
    private bool afterMissing;
    internal const double ShortMs=4;
    internal void Observe(bool seen,bool drawn,double gapMs,double originalMs){
        bool close=gapMs is >0 and <ShortMs;
        if(afterMissing&&close)shortAfter++;
        afterMissing=!seen;
        if(seen)return;
        if(!drawn)undrawn++;
        if(close)shortBefore++;
        presentMs+=originalMs;
        observed++;
    }
    private int observed;
    internal string Detail=>observed==0?"":
        $" · 卫月未绘制 {undrawn} · 已绘制但标记丢失 {observed-undrawn} · 紧跟上一帧 {shortBefore} · 下一帧紧跟 {shortAfter} · Present 平均 {presentMs/observed:F2} ms";
    // The run of missing markers that ended with this frame, otherwise zero.
    internal int Ended {get;private set;}

    internal bool Hold(bool seen,long now){
        Ended=0;
        if(seen){
            Ended=run;
            expected=true;run=0;
            return false;
        }
        Missing++;
        if(run++==0)since=now;
        Longest=Math.Max(Longest,run);
        if(!expected)return false;
        if(run<=MinFrames||now-since<MinMs){Held++;return true;}
        expected=false;Released++;
        return false;
    }
    // A new output has nothing on screen to keep.
    internal void Reset(){expected=false;run=0;}
    internal string Report=>$"卫月画面标记 · 缺失 {Missing} 帧 · 保留上一帧 {Held} · 最长连续 {Longest} · 放行 {Released}{Detail}";
}

// Cutscene and hidden-UI flags also remove the windows. A hide shorter than
// half a second is a flicker, not a cutscene.
internal sealed class HideWatch
{
    internal const int ShortMs=500;
    private int frames;
    private long since;
    private string reason="",last="";
    internal int Short {get;private set;}
    internal bool Active=>frames!=0;

    // Describes a short hide when it ends, otherwise null. Only the first
    // hidden frame supplies the reason.
    internal string? Observe(string? hidden,long now){
        if(hidden!=null){
            if(frames++==0){since=now;reason=hidden;}
            return null;
        }
        int count=frames;
        frames=0;
        if(count==0||now-since>=ShortMs)return null;
        Short++;
        return last=$"{reason} · {count} 帧 / {now-since} ms";
    }
    internal string Report=>$"插件窗口短暂隐藏 {Short} 次"+(Short==0?"":" · 末次 "+last);
}
