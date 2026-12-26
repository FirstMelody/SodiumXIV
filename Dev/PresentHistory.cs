using System.Diagnostics;

namespace FramePerfect;

// A frame interval runs from one Present entry to the next. Counters are
// sampled at entry, before the host can draw a detached ImGui window.
internal readonly record struct PresentTrace(long Start,long Original,long End,int Thread,long GcTicks,long WaitTicks,int Lookups);

// Single producer on the Present thread. The UI samples a snapshot four times a second.
internal sealed class PresentHistory
{
    private readonly float[] samples = new float[512];
    private readonly object gate = new();
    private int next, count;
    private long sequence;
    internal long Sequence=>Volatile.Read(ref sequence);

    private PresentTrace last;
    private long nextLog,nextLookupLog;

    internal string? Record(in PresentTrace current)
    {
        const double threshold=50;
        double scale=1000d/Stopwatch.Frequency;
        PresentTrace prev;
        float ms;
        bool slow;
        lock(gate)
        {
            prev=last;
            last=current;
            if(prev.Start==0)return null;
            ms=(float)((current.Start-prev.Start)*scale);
            AddSample(ms);
            if(ms<=0||ms>=1000||current.Thread==0||current.Thread!=prev.Thread||prev.End>current.Start)return null;
            slow=ms>=threshold;
            if(!slow&&current.Lookups==prev.Lookups)return null;
            // A normal viewport sample must never hide a subsequent long frame.
            ref long next=ref (slow?ref nextLog:ref nextLookupLog);
            if(current.Start<next)return null;
            next=current.Start+Stopwatch.Frequency;
        }
        // Process GC and limiter waits can overlap these spans. Do not add them.
        string label=slow?"原帧长间隔":"卫月浮窗帧";
        return $"{label} {ms:F2} ms · 前处理 {(prev.Original-prev.Start)*scale:F2} · 原呈现段 {(prev.End-prev.Original)*scale:F2} · 帧间 {(current.Start-prev.End)*scale:F2} · 限帧等待 {(current.WaitTicks-prev.WaitTicks)*scale:F2} · GC {(current.GcTicks-prev.GcTicks)/10000d:F2} · DXGI 快速识别 {current.Lookups-prev.Lookups}";
    }

    internal void Add(float ms)
    {
        lock(gate)AddSample(ms);
    }

    private void AddSample(float ms)
    {
        if (!float.IsFinite(ms) || ms <= 0 || ms >= 1000) { next=count=0; return; }
        Volatile.Write(ref sequence,sequence+1);
        samples[next]=ms;
        next=(next+1)%samples.Length;
        count=Math.Min(count+1,samples.Length);
    }

    internal int Read(Span<float> output, out float mean, out float p99)
        =>Read(output,out mean,out _,out p99);

    internal int Read(Span<float> output,out float mean,out float p95,out float p99)
    {
        int n=0;
        float total=0;
        lock(gate)
        {
            while(n<count && n<output.Length && total<1000)
            {
                var ms=samples[(next+samples.Length-1-n)%samples.Length];
                output[n++]=ms;
                total+=ms;
            }
        }
        mean=n==0 ? 0 : total/n;
        p95=p99=0;
        if(n==0) return 0;
        output[..n].Reverse();
        Span<float> sorted=stackalloc float[n];
        output[..n].CopyTo(sorted);
        sorted.Sort();
        p95=sorted[(int)Math.Ceiling(n*.95)-1];
        p99=sorted[(int)Math.Ceiling(n*.99)-1];
        return n;
    }
}
