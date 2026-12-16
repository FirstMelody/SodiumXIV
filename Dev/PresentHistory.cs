namespace FramePerfect;

// Single producer on the Present thread. The UI samples a snapshot four times a second.
internal sealed class PresentHistory
{
    private readonly float[] samples = new float[512];
    private readonly object gate = new();
    private int next, count;
    private long sequence;
    internal long Sequence=>Volatile.Read(ref sequence);

    internal void Add(float ms)
    {
        lock(gate)
        {
            if (!float.IsFinite(ms) || ms <= 0 || ms >= 1000) { next=count=0; return; }
            Volatile.Write(ref sequence,sequence+1);
            samples[next]=ms;
            next=(next+1)%samples.Length;
            count=Math.Min(count+1,samples.Length);
        }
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
