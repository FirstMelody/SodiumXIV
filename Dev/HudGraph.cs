using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace FramePerfect;

internal static class HudGraph
{
    // A segment takes its colour from the destination sample. Adjacent
    // runs must share the vertex at the boundary, including isolated spikes.
    internal static int Draw(ImDrawListPtr list,ReadOnlySpan<float> samples,Span<Vector2> points,
        float max,Vector2 origin,Vector2 size,uint normal,uint warning)
    {
        if(samples.Length<2)return 0;
        float step=size.X/(samples.Length-1);
        int first=0,runs=0;
        for(int i=0;i<samples.Length;i++){
            points[i]=new(origin.X+i*step,origin.Y+size.Y-1-Math.Min(1,samples[i]/max)*(size.Y-2));
            if(i==0)continue;
            bool spike=samples[i]>max;
            if(i+1<samples.Length && spike==(samples[i+1]>max))continue;
            list.AddPolyline(ref points[first],i-first+1,spike?warning:normal,ImDrawFlags.None,1.4f);
            first=i;
            runs++;
        }
        return runs;
    }
}
