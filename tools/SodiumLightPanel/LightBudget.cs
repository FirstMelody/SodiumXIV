// SodiumXIV integration for Lightwarden. AGPL-3.0-or-later.
namespace Lightwarden;

// Quality limits are applied to reads on the render path only. Neither the saved
// preset nor the upstream quality editor sees these temporary values.
internal sealed class LightBudget
{
    internal const int Original=0, Balanced=1, Fast=2, Adaptive=3;
    internal int Mode { get; private set; }
    internal int Target { get; private set; }=50;
    private int baseLevel,relief;
    internal int Level=>Math.Max(baseLevel,relief);
    internal bool MemoryLimited {get;private set;}
    internal bool MemorySevere {get;private set;}
    internal bool Relieved=>relief>baseLevel;
    internal void Protect(int pressure,bool allowNative,int memory=0){
        bool allowed=Mode!=Original||allowNative;
        MemoryLimited=allowed&&memory>0;
        MemorySevere=allowed&&memory>=2;
        relief=allowed?Math.Max(pressure,memory) switch{1=>2,2=>4,_=>0}:0;
    }
    internal float FrameMs { get; private set; }
    internal int Load { get; private set; }=-1;
    internal bool Sampling { get; private set; }
    private long nextSample,settleUntil,lastSample;
    private int slow,spare;
    private readonly long[] retryAt=new long[5];
    private long raisedUntil;
    private int lampCeiling=16384;
    internal bool InPose { get; private set; }

    internal bool Scene(string state,long now){
        bool pose=state=="GPose";
        if(InPose!=pose){
            InPose=pose;
            lampCeiling=16384;
            Array.Clear(retryAt);
            Reset(now);
        }
        return pose||state=="Gameplay";
    }

    // Twenty D16 character maps at 16K can consume 10 GiB. Keep the
    // upstream allocation planner as the final check against live usage.
    // Only tighten within a pose so a smaller allocation cannot cause a loop.
    internal int PoseLamps(int normal,bool boost,long budgetMb,long usageMb){
        if(!InPose)return normal;
        int limit=usageMb<=0||budgetMb-usageMb<1024||budgetMb<=4096?2048:
            budgetMb<=8192?4096:budgetMb<16384?8192:16384;
        lampCeiling=Math.Min(lampCeiling,limit);
        return Shadow(Math.Min(boost?16384:normal,lampCeiling));
    }

    internal void Configure(int mode,int target,long now){
        Mode=mode is >=0 and <=Adaptive?mode:Original;
        Target=Math.Clamp(target,30,90);
        baseLevel=Mode switch{Fast=>3,Original=>0,_=>1};
        relief=0;
        MemoryLimited=false;
        MemorySevere=false;
        Array.Clear(retryAt);
        Reset(now);
    }
    private void Reset(long now){
        slow=spare=0;
        raisedUntil=0;
        FrameMs=0;
        Load=-1;
        Sampling=false;
        settleUntil=now+2000;
    }
    internal void Update(long now,bool active,bool visible,Func<(float Ms,int Load)> read){
        if(!active||(!visible&&Mode!=Adaptive)){
            if(Sampling)Reset(now);
            return;
        }
        if(now<nextSample)return;
        nextSample=now+500;
        var (ms,load)=read();
        if(!float.IsFinite(ms)||ms is <=0 or >500||load is <0 or >100){
            Reset(now);
            return;
        }
        if(!Sampling||now-lastSample>1500)Reset(now);
        lastSample=now;
        FrameMs=Sampling?FrameMs*.6f+ms*.4f:ms;
        Load=load;
        Sampling=true;
        if(Mode!=Adaptive||now<settleUntil)return;

        // A frame cap or a CPU bottleneck alone is never a reason to reduce quality.
        float budget=1000f/Target;
        slow=load>=94&&FrameMs>budget*1.08f?Math.Min(4,slow+1):0;
        bool headroom=(load<90&&FrameMs<budget*.83f)||(load<78&&FrameMs<=budget*1.04f);
        spare=relief==0&&headroom&&now>=retryAt[Level]?Math.Min(12,spare+1):0;
        int change=slow>=4&&Level<4?1:spare>=12&&Level>1?-1:0;
        if(change==0)return;
        baseLevel=Level+change;
        // When a quality increase immediately overloads the GPU, hold off
        // only on repeating that step. Deeper reductions remain available.
        if(change>0&&now<raisedUntil)retryAt[Level]=now+30000;
        raisedUntil=change<0?now+15000:0;
        slow=spare=0;
        settleUntil=now+(change>0?3000:2000);
    }

    // Only memory pressure may resize native maps. Transient GPU or queue
    // relief must not rebuild shadow textures.
    internal int Shadow(int v)=>baseLevel==0&&!MemoryLimited?v:Math.Min(v,2048);
    internal int SceneryShadow(int v)=>baseLevel==0&&!MemoryLimited?v:Math.Min(v,4096);
    // Upstream orders 8 / 16 / 24 / 32 / 48 taps as 4 / 0 / 1 / 2 / 3.
    internal int ShadowSamples(int v)=>v==4||Level==4?4:Limit(v,2,2,1,0);
    internal int Characters(int v)=>Level==0?v:Math.Min(v<=0?int.MaxValue:v,Level switch{1=>6,2=>5,3=>3,_=>2});
    internal int Limit(int v,int balanced,int reduced,int fast,int minimum)=>
        Level==0?v:Math.Min(v,Level switch{1=>balanced,2=>reduced,3=>fast,_=>minimum});
    internal bool Below(bool enabled,int threshold)=>enabled&&Level<threshold;
    internal bool HalfRate(bool value)=>value||Level!=0;
}
