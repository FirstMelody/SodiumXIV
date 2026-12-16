using System.Numerics;

namespace FramePerfect;

internal struct CameraContinuity
{
    private Vector3 forward, position;
    private bool valid;

    internal bool Observe(in Matrix4x4 view)
    {
        // Rigid row-vector view matrix. Invert translation without a full inverse.
        var direction=new Vector3(view.M13,view.M23,view.M33);
        var eye=Vector3.TransformNormal(-view.Translation,Matrix4x4.Transpose(view));
        bool cut=valid&&(Vector3.Dot(direction,forward)<.5f||Vector3.DistanceSquared(position,eye)>400f);
        forward=direction;position=eye;valid=true;
        return cut;
    }
}

// A missed early token still falls back on the output worker for that frame.
// After repeated misses, stay there instead of oscillating on every other frame.
internal sealed class ReflexPlacement
{
    private long retryAt;
    private int misses, attempts;
    internal bool TryEarly(long now)=>now>=retryAt;
    internal void Reset(){retryAt=0;attempts=misses=0;}
    internal void Report(bool success,long now)
    {
        if(!success && ++misses>=3){
            retryAt=now+5000;
            attempts=misses=0;
        }else if(++attempts>=32)attempts=misses=0;
    }
}

// Only constrains combined FSR when the output queue repeatedly rejects input.
// Recover gradually, without multiplying the measured rate by the FG multiplier.
internal sealed class QueuePressure
{
    private int overloaded, stable;
    internal float Cap {get;private set;}
    internal void Reset(){Cap=0;stable=overloaded=0;}
    internal float Limit(float fps)=>Cap==0?fps:fps==0?Cap:Math.Min(fps,Cap);
    internal void Observe(bool eligible,long completed,int busy,long ms)
    {
        if(!eligible||ms is <800 or >1600||completed<12){Reset();return;}
        if(busy>=3 && busy*10L>=completed+busy){
            stable=0;
            if(++overloaded<2)return;
            float target=Math.Clamp(completed*980f/ms,24,360);
            Cap=Cap==0?target:Math.Min(Cap,target);
            overloaded=0;
            return;
        }
        overloaded=0;
        if(Cap==0)return;
        if(busy>0){stable=0;return;}
        if(++stable>=4){
            stable=0;
            Cap=completed*1000f/ms<Cap*.85f||Cap>=345?0:Cap*1.04f;
        }
    }
}
