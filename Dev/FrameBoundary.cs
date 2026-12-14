namespace FramePerfect;

// Only a framework update can arm the next wait. Validate a 1:1 relationship
// before advancing it. A missed update must never cause two waits.
internal sealed class FrameBoundary
{
    private int owner, pairs;
    private bool seen, waited;
    internal bool Armed => owner!=0;
    internal bool Active => pairs>=8;

    internal bool Enter(int thread)
    {
        if(thread!=owner||owner==0)return false;
        if(seen){pairs=0;return false;}
        seen=true;
        return waited=Active;
    }

    internal bool Update(int thread,bool enable)
    {
        bool fallback=!waited;
        pairs=enable&&owner==thread&&seen ? Math.Min(8,pairs+1) : 0;
        owner=enable?thread:0;
        seen=waited=false;
        return fallback;
    }
}
