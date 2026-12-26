namespace FramePerfect;

internal static class CongestionTests
{
    private static void CheckSlowSource(){
        var budget=new FrameBudget();
        long now=10000;
        // 09:52:14–32, CUDA XeFG x2 + Lightwarden + OBS. The log stores
        // rounded output rates and mean waits. Approximate totals using
        // window length and completed originals respectively.
        (int ms,int input,int real,int output,int busy,int gpu,double reuse,double wait)[] capture=[
            (1002,9,9,18,0,97,97.34,828.3),(1384,8,8,17,0,10,72.86,522.8),
            (1011,14,13,26,0,94,72.9,882.8),(1009,11,11,22,0,93,88.48,914.2),
            (1004,12,13,26,0,96,83.85,1008.7),(1024,12,12,24,0,95,70.46,782),
            (1092,11,10,21,0,22,86.44,843.7),(1229,8,7,14,1,80,158.12,764.9),
            (1154,9,9,18,0,84,155.7,912.1),(1069,8,8,15,1,96,153.66,919.7),
            (1128,11,8,12,2,97,119.88,338.1),(1061,7,7,14,0,97,152.87,909.3),
            (1017,7,8,16,0,93,165.13,1020.6),(1190,6,5,10,0,94,188.75,853.1),
            (1246,13,11,19,3,94,135.59,679.4),(1005,7,7,14,0,95,145.89,783.7),
            (997,7,6,12,0,89,160.42,774),(1139,6,6,13,0,97,158.77,1015.3)];
        for(int i=0;i<capture.Length;i++){
            var w=capture[i];
            budget.Observe(now+=w.ms,w.ms,true,w.input,w.real,w.output,w.busy,w.busy,w.gpu,w.reuse,producerWaitMs:w.wait);
            int expected=i<3?0:i<5?1:2;
            if(budget.Level!=expected||budget.Bypass!=(i==capture.Length-1))
                throw new Exception($"lighting before bypass, sample {i}");
        }
        for(int i=0;i<15;i++)budget.ObservePlain(now+=1000,1000,true,18,0,96);
        if(!budget.Bypass)throw new Exception("premature probe while GPU remains saturated");
        for(int i=0;i<3;i++)budget.ObservePlain(now+=1000,1000,true,58,0,80);
        if(budget.Bypass||budget.Level!=2)throw new Exception("restore output before lighting");
        budget.Reset();
        void Feed(int fps=8,int gpu=96,bool active=true,double? wait=850,int missed=0,bool aboveFloor=false,bool safe=true)=>
            budget.Observe(now+=1000,1000,active,fps,fps,fps*2,0,missed,gpu,900.0/fps,safe,aboveFloor,wait);
        for(int i=0;i<9;i++){
            Feed();Feed(active:false);Feed(gpu:60);Feed(wait:12);Feed(missed:1);Feed(aboveFloor:true);Feed(30);
        }
        if(budget.Bypass||budget.Level!=0)throw new Exception("inactive, UI, CPU, brief or capped source");
        for(int i=0;i<10;i++)Feed(15);
        if(budget.Bypass||budget.Level!=2)throw new Exception("15 fps: lighting only");
        for(int i=0;i<10;i++)Feed(safe:false);
        if(budget.Bypass)throw new Exception("unsafe proxy transition");
        budget.Reset();
        for(int i=0;i<7;i++)Feed(wait:null);
        if(!budget.Bypass)throw new Exception("reuse timing fallback without NV fences");
        Console.WriteLine("PASS: slow producer replay, x2 bypass, probe, exclusions and non-NV timing");
    }

    private static void CheckFrameBudget(){
        CheckSlowSource();
        var budget=new FrameBudget();
        if(FrameBudget.ScaleHint(1440,864,864,864,720,1440)!=792||
            FrameBudget.ScaleHint(1440,864,864,864,844,1440)!=846||
            FrameBudget.ScaleHint(1440,864,864,864,864,864)!=0||
            FrameBudget.ScaleHint(1440,864,864,846,720,1440)!=0||
            FrameBudget.ScaleHint(1440,864,900,900,720,1440)!=0||
            FrameBudget.ScaleHint(1440,864,864,864,720,2160)!=0)
            throw new Exception("dynamic range, pending step, locked or stale dimensions");
        // 0.16.11 GPose, CUDA XeFG x2. Present is fast throughout the deficit.
        (int ms,int input,int real,int fps,int busy,double reuse)[] pose=[
            (1000,16,11,22,4,99.63),(1014,19,13,26,7,90.07),(1012,19,13,26,6,86.41),
            (1035,19,12,23,6,91.13),(1017,20,14,28,7,95.96),(1032,19,12,23,6,96.15),
            (1036,20,14,27,7,96.46),(1015,19,12,24,6,96.94),(1017,20,14,28,7,94.65)];
        long t=10000;
        int steps=0;
        void Replay(){
            foreach(var w in pose){
                t+=w.ms;
                budget.Observe(t,w.ms,true,w.input,w.real,(long)Math.Round(w.fps*w.ms/1000d),
                    w.busy,w.busy,99,w.reuse);
                if(budget.ScaleRequested)steps++;
                if(budget.Bypass)break;
            }
        }
        void Window(bool eligible=true,int gpu=99,int busy=7,int outputs=26,double reuse=96)=>
            budget.Observe(t+=1000,1000,eligible,20,13,outputs,busy,7,gpu,reuse);
        void Plain(int fps,int gpu,bool eligible=true)=>budget.ObservePlain(t+=1000,1000,eligible,fps,0,gpu);
        Window();
        if(budget.Level!=0||budget.Bypass)throw new Exception("single spike");
        Window(false);
        for(int i=0;i<10;i++){
            Window(gpu:-1);Window(gpu:75);Window(busy:1);Window(outputs:39);Window(reuse:15);
        }
        if(budget.Level!=0||budget.Bypass)throw new Exception("load without correlated evidence");
        for(int i=0;i<8;i++)budget.Observe(t+=1000,1000,true,20,13,26,7,7,99,96,adaptiveAboveFloor:true);
        if(budget.Level!=0||budget.Bypass)throw new Exception("multiplier must back off first");
        Window();Window();
        if(budget.Level!=1||budget.Bypass)throw new Exception("lighting first");
        Window(false);
        if(budget.Level!=1||budget.Bypass)throw new Exception("hold quality across guarded frames");
        Replay();
        if(!budget.Bypass||budget.Level<2||steps!=1)throw new Exception("pose deficit masked by generated frames");
        if(budget.InferenceWidth(0,1920,false,16000)!=0||budget.InferenceWidth(0,1920,true,1500)!=0||
            budget.InferenceWidth(0,1920,true,9000)!=1280||budget.InferenceWidth(960,1920,true,1200)!=960||
            budget.InferenceWidth(0,1920,true,1200)!=1280||budget.InferenceWidth(0,1920,false,9000)!=0)
            throw new Exception("NR opt-in, hysteresis or VRAM priority");
        for(int i=0;i<20;i++)Plain(21,99);
        Plain(60,60);Plain(60,60);Plain(60,60,false);Plain(60,60);
        if(!budget.Bypass)throw new Exception("unsafe early probe");
        Plain(60,60);Plain(60,60);
        if(budget.Bypass||budget.Level==0)throw new Exception("resume before restoring quality");
        Replay();
        if(!budget.Bypass)throw new Exception("failed probe");
        for(int i=0;i<6;i++)Plain(60,60);
        if(!budget.Bypass)throw new Exception("probe oscillation");
        for(int i=0;i<30;i++)Plain(60,60);
        for(int i=0;i<40;i++)budget.Observe(t+=1000,1000,true,60,60,120,0,0,70,10);
        if(budget.Bypass||budget.Level!=0)throw new Exception("restore quality");
        for(int i=0;i<12;i++)budget.Record(t+=20,i==2);
        if(budget.Limit(t,0)!=0)throw new Exception("single rejection limited source");
        for(int i=0;i<14;i++)budget.Record(t+=20,i%3==0);
        if(budget.Limit(t,0) is <24 or >40||budget.Limit(t,22)!=22||budget.Limit(t+1200,0)!=0)
            throw new Exception("short queue pressure or manual limit");
        budget.Hold();
        if(budget.Limit(t,0)!=0)throw new Exception("stale cap across focus");
        Replay();budget.Reset();
        if(budget.Bypass||budget.Level!=0||budget.Limit(t,0)!=0)throw new Exception("mode change");
        for(int i=0;i<15;i++)budget.Observe(t+=1000,1000,true,20,13,26,7,7,99,96,canBypass:false);
        if(budget.Bypass||budget.Level!=2)throw new Exception("official proxy must not pause and reuse");
        Console.WriteLine("PASS: GPU budget, queue bursts, GPose deficit, guarded windows and probe backoff");
    }
    private static void CheckIssue16(){
        // #16, DLSSG x2. The report contains one-second counters. These
        // synthetic 203 ms windows reproduce its 48.77 and 26.60 FPS caps.
        const float cap=81.34f;
        var budget=new FrameBudget();
        long t=10000;
        void Begin(){
            budget.Observe(t,1000,true,81,81,162,0,0,91,8.1);
            budget.Record(t,false,cap);
        }
        void Burst(int accepted,int busy){
            int total=accepted+busy;
            for(int i=1;i<=total;i++)budget.Record(t+203*i/total,i>accepted,cap);
            t+=203;
        }
        Begin();
        Burst(11,6);
        if(budget.Limit(t,cap) is <73 or >74||budget.Limit(t,60)!=60||budget.Limit(t+251,cap)!=cap||
           budget.MinBurstCap!=budget.Limit(t,cap))
            throw new Exception("one burst collapsed the learned ceiling");
        Burst(10,5);
        if(budget.Limit(t,cap) is <44 or >45||budget.Limit(t+599,cap)>=cap||budget.Limit(t+600,cap)!=cap)
            throw new Exception("sustained pressure lost full protection");
        budget.Hold();
        if(budget.MinBurstCap!=0)throw new Exception("stale short-limit report");
        Begin();
        Burst(6,9);
        if(budget.Limit(t,cap)<73)throw new Exception("stale pressure after pause");
        Burst(15,0);
        Burst(10,6);
        if(budget.Limit(t,cap)<73)throw new Exception("clean sample must separate bursts");

        // Recorded completions / queue rejects, 20:27:25–30. At the
        // first change stop using the trace as a prediction of throughput.
        var q=new QueuePressure();
        for(int i=0;i<2;i++)q.Observe(true,83,11,1000);
        float initial=q.Cap;
        foreach(var (real,busy) in new[]{(53,7),(70,6),(68,0),(81,1)})
            q.Observe(true,real,busy,1000);
        if(q.Cap!=initial)throw new Exception("isolated pressure votes");
        q.Observe(true,78,3,1000);
        if(q.Cap>=initial||q.Cap<initial*.95f)throw new Exception("intermittent pressure requires a small step");
        float reduced=q.Cap;
        for(int i=0;i<6;i++)q.Observe(true,70,i%2==0?6:0,1000);
        if(q.Cap!=reduced)throw new Exception("intermittent pressure compounded too quickly");
        for(int i=0;i<60;i++)q.Observe(true,70,i%2==0?6:0,1000);
        if(q.Cap<initial*.85f)throw new Exception("intermittent pressure bypassed floor");
        q.Reset();
        for(int i=0;i<2;i++)q.Observe(true,83,11,1000);
        for(int i=0;i<24;i++)q.Observe(true,78,i%3==2?0:3,1000,i%3==2);
        if(q.Cap!=initial)throw new Exception("UI fallback retained pressure votes");
        Console.WriteLine("PASS #16 short backpressure, sustained load, intermittent rejects and pause");
    }

    private static void CheckCudaRetirement(){
        var policy=new OutputCongestion();
        long now=90000;
        policy.Start(now-5000);
        CongestionAction Feed(int offered=24,int real=14,int busy=10,int shown=56,double ms=98,
            int gpu=35,int factor=2,bool active=true,int missed=-1)=>
            policy.Observe(now+=1000,1000,active,offered,real,shown,busy,missed<0?busy:missed,
                .43,ms,cudaMultiplier:factor,gpu:gpu);
        for(int i=0;i<6;i++){
            if(Feed()!=0||Feed(14,14,0,28)!=0||Feed(factor:0)!=0||Feed(ms:15)!=0||
                Feed(factor:4,gpu:99)!=0||Feed(busy:1,missed:10)!=0||Feed(active:false)!=0||
                Feed(29,30,0,120,1.08,41,4)!=0)throw new Exception("CUDA false positive");
        }
        if(policy.SuspectCuda)throw new Exception("single slow input poisoned CUDA session");
        // Dec 19, 22:29:33: a fast Present, then queue protection capped input at 24.
        if(Feed(77,14,63,56,128.28,47)!=0||Feed(24,14,11,56,88.1,20)!=0||
           !policy.SuspectCuda||Feed(ms:84)!=CongestionAction.Drain)throw new Exception("missed stale CUDA state");
        foreach(var expected in new[]{CongestionAction.Rebuild,CongestionAction.Original}){
            policy.Start(now);
            for(int i=1;i<9;i++)if(Feed()!=0)throw new Exception("early CUDA retry");
            if(Feed()!=expected)throw new Exception("unbounded CUDA retry");
            if(expected==CongestionAction.Rebuild){
                policy.Rebuilt(now);
                policy.NewSession();
                if(policy.SuspectCuda)throw new Exception("new swap chain inherited congestion");
            }
        }
        policy=new OutputCongestion();
        policy.Start(now-5000);
        if(Feed(shown:28)!=0||Feed(shown:28)!=0||Feed(shown:28)!=CongestionAction.Drain)
            throw new Exception("low GPU CUDA stall with consistent counters");
        Console.WriteLine("PASS CUDA timeout replay, bounded recovery, fresh session and low-rate exclusions");
    }

    internal static void Run(){
        CheckCudaRetirement();
        CheckFrameBudget();
        CheckIssue16();
        ReplayFsr();
        CheckOriginalThroughput();
        CheckFocusAndUi();
        CheckQueueRecovery();
        CheckVideoBudget();
        CheckIssue13();
        // Relative log times, offered frames, rounded submits/s, skips, busy skips, mean Present ms.
        // Two separate slow intervals, then the first samples after returning to the foreground.
        (int time,int inputs,int submitted,int missed,int busy,int present)[] replay=[
            (957,21,12,13,13,71),(1949,18,14,12,12,119),(2991,17,4,14,14,358),
            (3995,18,14,11,11,129),(4990,17,12,11,11,119),(5999,17,6,14,14,281),
            (7012,18,14,12,12,129),(8006,16,12,9,9,118),(9048,17,10,12,12,141),
            (10071,16,12,10,10,108),(11063,15,14,10,10,105),(12135,16,9,11,11,151),
            (13127,16,12,10,10,127),(14172,16,10,9,9,83),(15180,20,32,5,5,37),
            (155165,36,72,0,0,0),(156164,35,62,3,3,0),(157175,19,12,14,14,152),
            (158198,20,10,14,14,152),(159226,18,12,12,12,124),(160254,18,14,12,12,103),
            (161281,18,12,13,13,127),(162315,20,12,12,12,109),(163328,19,14,13,13,112),
            (164389,19,10,15,15,175),(165394,19,12,12,12,120),(166447,20,11,13,13,115),
            (167466,19,14,13,13,111),(168490,19,10,15,15,177),(169502,18,12,10,10,57),
            (170521,19,12,13,13,145),(171567,19,10,14,14,146),(172568,19,12,13,13,107),
            (173571,18,14,11,11,105),(174597,20,12,14,14,135),(175619,19,10,14,14,140),
            (176630,19,12,13,13,96),(177670,19,14,12,12,104),(178681,19,10,15,15,162),
            (179732,18,11,13,13,124),(180759,19,12,11,11,99),(181786,18,14,12,12,103),
            (182829,19,10,14,14,166),(183876,18,15,10,10,69),(184932,19,11,13,13,132),
            (185962,20,10,14,14,150),(187000,19,11,13,13,120),(188019,19,14,12,12,105),
            (189053,20,10,16,16,175),(190068,18,12,13,13,126),(191099,20,12,12,12,109),
            (192100,19,14,13,13,110),(193114,19,10,15,15,169),(194119,19,8,13,13,106),
            (195134,19,14,12,12,110),(213344,43,28,28,28,34),(214360,39,75,1,1,0),
            (215368,41,82,0,0,1),
        ];
        foreach(var (first,end) in new[]{(0,15),(15,55),(55,58)}){
            var policy=new OutputCongestion();
            long time=100000;
            policy.Start(first==15?time-10000:time);
            var actions=new List<CongestionAction>();
            for(int i=first;i<end;i++){
                var row=replay[i];
                long ms=i==first?1000:row.time-replay[i-1].time;
                time+=ms;
                long submitted=(long)Math.Round(row.submitted*ms/1000.0);
                var action=policy.Observe(time,ms,true,row.inputs,submitted/2,submitted,
                    row.busy,row.missed,row.present,0);
                if(action==CongestionAction.None)continue;
                if(actions.Count==0&&i!=first+4)throw new Exception("unexpected recovery time "+i);
                actions.Add(action);
                if(action==CongestionAction.Original)break;
                policy.Start(time);
            }
            if(first==55?actions.Count!=0:actions.FirstOrDefault()!=CongestionAction.Drain)throw new Exception("congestion replay");
            if(first==15&&!actions.SequenceEqual(new[]{CongestionAction.Drain,CongestionAction.Rebuild,CongestionAction.Original}))
                throw new Exception("unbounded recovery");
            Console.WriteLine($"PASS congestion replay {first}..{end-1}: {string.Join(",",actions)}");
        }
        var guard=new OutputCongestion();
        long now=90000;
        guard.Start(now);
        CongestionAction Sample(bool eligible=true,int busy=13,int submits=12,double present=120,int ms=1000,bool nv=true)
            =>guard.Observe(now+=ms,ms,eligible,19,submits/2,submits,busy,13,nv?present:null,nv?15:250);
        for(int i=0;i<10;++i){
            if(Sample()!=0||Sample()!=0||Sample(false)!=0||Sample(busy:1)!=0||Sample(submits:38)!=0||
                Sample(present:2)!=0||Sample(ms:3000)!=0)throw new Exception("false recovery");
        }
        if(Sample(nv:false)!=0||Sample(nv:false)!=0||Sample(nv:false)!=CongestionAction.Drain)throw new Exception("non-NV recovery");
        for(int i=0;i<70;i++)if(Sample(submits:38)!=0)throw new Exception("stable session");
        if(Sample()!=0||Sample()!=0||Sample()!=CongestionAction.Drain)throw new Exception("recovery cooldown");
        Console.WriteLine("PASS congestion exclusions, worker latency fallback and rearm");
    }

    static void CheckQueueRecovery(){
        static QueuePressure Congested(){
            var q=new QueuePressure();
            q.Observe(true,14,10,1000,false,99,86,10);
            q.Observe(true,14,10,1000,false,100,90,10);
            if(q.Cap!=24)throw new Exception("missing queue floor");
            return q;
        }
        var q=Congested();
        // CUDA XeFG x2, 01:48:53 and 01:48:54. Only the first two
        // observations precede the new policy's first rate change.
        q.Observe(true,24,0,999,false,36,1.19f);
        if(q.Cap!=24)throw new Exception("single idle sample");
        q.Observe(true,24,0,1001,false,37,1.26f);
        if(Math.Abs(q.Cap-28.8f)>.01f||q.Limit(25)!=25)throw new Exception("headroom or manual limit");
        // Closed loop simulation: original completion follows each new cap.
        for(int i=2;i<12;i++)q.Observe(true,(int)Math.Round(q.Cap),0,1000,false,40,1.2f);
        if(q.Cap is <60 or >72)throw new Exception("prolonged pacing floor");
        q=Congested();
        for(int i=0;i<10;i++)q.Observe(true,24,0,1000,false,99,40);
        if(q.Cap!=24)throw new Exception("saturated worker");
        q.Observe(true,24,0,1000,false,36,1);
        q.Observe(true,24,0,1000,true,36,1);
        q.Observe(true,24,0,1000,false,36,1);
        q.ChangeFocus(true,10000,true,0);
        q.ChangeFocus(false,11000,true,0);
        q.Observe(true,24,0,1000,false,36,1);
        q.Observe(true,24,0,1000,false,36,1,1);
        if(q.Cap!=24)throw new Exception("guard, resume or missed input counted as spare");
        q.Observe(true,24,0,1000,false,74,2);
        q.Observe(true,24,0,1000,false,74,2);
        if(Math.Abs(q.Cap-26.4f)>.01f)throw new Exception("moderate load probe");
        q.Observe(true,16,10,1000,false,99,50,10);
        q.Observe(true,16,10,1000,false,99,50,10);
        for(int i=0;i<3;i++)q.Observe(true,24,0,1000,false,40,1);
        if(q.Cap!=24)throw new Exception("repeated failed queue probe");
        for(int i=0;i<9;i++)q.Observe(true,(int)Math.Round(q.Cap),0,1000,false,40,1);
        if(q.Cap<30)throw new Exception("queue probe not rearmed");
        q=Congested();
        for(int i=0;i<2;i++)q.Observe(true,24,0,1000,false,75,2);
        for(int i=0;i<10;i++)q.Observe(true,14,10,1000,false,99,90,10);
        for(int i=0;i<2;i++)q.Observe(true,24,0,1000,false,36,1);
        if(q.Cap<28)throw new Exception("probe cooldown frozen while busy");
        Console.WriteLine("PASS queue headroom, saturation, cooldown, focus, UI and manual caps");
    }

    static void CheckIssue13(){
        var b=new VideoBudget();
        long clock=10000;
        bool Sample(int used,int capacity,bool foreground=true,int interval=1000){
            ulong u=(ulong)used<<20,c=(ulong)capacity<<20;
            b.Observe(clock+=interval,u,c,true);
            return b.ReadyToResume(clock,u,c,2560,1440,foreground);
        }
        Sample(4160,4283);Sample(4203,4283);Sample(4223,4283);
        if(!b.Blocked)throw new Exception("#13 missed second client pressure");
        for(int i=0;i<20;i++)if(Sample(3978,4992))throw new Exception("#13 premature resume");
        if(b.Blocked)throw new Exception("#13 manual retry still blocked");
        for(int i=0;i<4;i++)if(Sample(3827,7181))throw new Exception("#13 short relief");
        if(Sample(3827,7181,false)||Sample(0,0)||Sample(3827,7181)||Sample(3827,7181,interval:3000))
            throw new Exception("#13 stale memory samples");
        for(int i=1;i<=4;i++)if(Sample(3827,7181)!=(i==4))throw new Exception("#13 foreground resume");
        b.Exhausted(clock);
        if(Sample(3827,7181))throw new Exception("#13 re-entry into blocked state");

        CudaMultiplierRecovery m=default;
        bool Tick(int requested=4,int applied=4,int limit=4,int real=29,int hits=29,int factor=2,
                  bool eligible=true,bool safe=true,int ms=1000,int? attempts=null)=>
            m.Observe(requested,applied,limit,eligible,safe,ms,real,(ulong)(attempts??real),(ulong)hits<<(16*(factor-1)));
        for(int i=0;i<5;i++){
            if(Tick(requested:0)||Tick(applied:2)||Tick(limit:2)||Tick(eligible:false)||Tick(ms:2000)||
               Tick(attempts:12)||Tick(hits:20)||Tick(factor:4)||Tick(real:6,hits:6)||m.Observed!=0)
                throw new Exception("#13 adaptive, limited, mixed, busy or low-rate window triggered");
        }
        if(m.Observe(4,4,4,true,true,1000,30,30,15UL|(15UL<<32))||m.Observed!=0)
            throw new Exception("#13 x1/x3 mix looked like a fixed x2");
        if(Tick()||Tick()||m.Observed!=0||Tick()||m.Observed!=2||Tick(safe:false)||!Tick())
            throw new Exception("#13 30 FPS control, stable x2 and delayed re-arm");
        m.Hold();
        for(int i=0;i<90;i++)if(Tick(real:88,hits:88))throw new Exception("#13 repeated SDK restart");
        if(m.Observed!=2||Tick(factor:4)||m.Observed!=0)throw new Exception("#13 stale rate");
        m=default;
        for(int i=1;i<=4;i++)if(Tick(3,3,4,67,67)!=(i==4))throw new Exception("#13 fixed x3");
        Console.WriteLine("PASS #13 VRAM re-entry, fixed CUDA multiplier discrepancy and bounded retry");
    }

    static void CheckVideoBudget(){
        var lights=new VideoBudget();
        long time=10000;
        void Light(int used,int total=6500)=>lights.ObserveLighting(time+=1000,(ulong)used<<20,(ulong)total<<20);
        Light(5800);
        if(lights.LightLevel!=0)throw new Exception("brief memory rise");
        Light(5900);
        if(lights.LightLevel!=1)throw new Exception("missing early light budget");
        Light(7200);
        if(lights.LightLevel!=2||lights.Blocked||lights.Level!=0)throw new Exception("lighting-only 4K budget");
        for(int i=0;i<30;i++)Light(5400);
        if(lights.LightLevel!=2)throw new Exception("no memory headroom");
        for(int i=0;i<20;i++)Light(4800);
        if(lights.LightLevel!=1)throw new Exception("staged light recovery");
        for(int i=0;i<20;i++)Light(4700);
        if(lights.LightLevel!=0)throw new Exception("stale light ceiling");
        Light(6400,6300);
        Light(0,0);
        if(lights.LightLevel!=2)throw new Exception("single missing memory sample");
        for(int i=0;i<16;i++)Light(0,0);
        if(lights.LightLevel!=0)throw new Exception("permanent limit after lost adapter");
        Light(6150,6500);
        if(lights.LightLevel!=0)throw new Exception("non-streamline light guard tripped early at 94.6%");
        lights.ObserveLighting(time+=1000,6150UL<<20,6500UL<<20,streamline:true);
        if(lights.LightLevel!=2||lights.Blocked||lights.Level!=0)throw new Exception("streamline light guard did not preempt 0x27");
        Console.WriteLine("PASS: lighting VRAM guard without generation, hysteresis and lost adapter");
        var b=new VideoBudget();
        long now=100000;
        void Sample(int used,int budget=10000)=>b.Observe(now+=1000,(ulong)used,(ulong)budget);
        // RTX 5080 report. The snapshot and the NR warning were not a
        // continuous trace. Test them separately, then hold synthetic loads.
        Sample(14395,14634);
        if(!b.AvoidRebuild||b.Blocked||b.Width(3840)!=0)throw new Exception("memory spike");
        Sample(8100);
        for(int i=0;i<3;i++)Sample(9300);
        if(b.Width(3840)!=2560||b.Blocked)throw new Exception("soft NR cap");
        Sample(14860,14678);
        if(b.Width(3840)!=1920||!b.AvoidRebuild||b.Blocked)throw new Exception("NR budget guard");
        for(int i=0;i<4;i++)Sample(10100);
        if(!b.Blocked)throw new Exception("no fallback");
        for(int i=0;i<9;i++)Sample(8000);
        if(!b.Blocked)throw new Exception("memory cooldown");
        Sample(8000);
        if(b.Blocked||b.Width(3840)!=1920)throw new Exception("memory rearm");
        for(int i=0;i<10;i++)Sample(8000);
        if(b.Width(3840)!=2560)throw new Exception("early full resolution");
        for(int i=0;i<20;i++)Sample(8000);
        if(b.Width(3840)!=0||b.AvoidRebuild)throw new Exception("NR cap stuck");
        for(int i=0;i<6;i++){Sample(10100);now+=5000;}
        if(b.Blocked)throw new Exception("missing samples counted as continuous");
        b.Exhausted(now);
        if(!b.Blocked||b.Width(3840)!=1920)throw new Exception("SDK warning ignored");
        for(int i=0;i<16;i++)Sample(0,0);
        if(b.Blocked||b.Width(3840)!=0)throw new Exception("missing adapter latched");
        Console.WriteLine("PASS RTX 5080 budget samples, staged NR limits, memory cooldown and missing telemetry");
        // RTX 5060 report a73a475b: replay measured snapshots separately
        // from synthetic sustained pressure. Values in the log are MiB.
        var nv=new VideoBudget();
        void Nv(int used,int limit,bool active=true)=>nv.Observe(now+=1000,(ulong)used<<20,(ulong)limit<<20,active);
        Nv(5849,6157);
        now+=33000;
        Nv(6238,6173);
        if(nv.Blocked)throw new Exception("sparse snapshots counted as continuous pressure");
        Nv(6284,6260);
        if(!nv.Blocked)throw new Exception("Streamline waited five over-budget samples");
        for(int i=0;i<10;i++)Nv(4835,7127,false);
        if(nv.Blocked)throw new Exception("VRAM did not recover");
        for(int i=0;i<5;i++)Nv(15400,16000);
        for(int i=0;i<4;i++)Nv(5849,6157,false);
        Nv(5849,6157);Nv(5849,6157);
        if(nv.Blocked)throw new Exception("false reserve trip");
        Nv(5849,6157);
        if(!nv.Blocked)throw new Exception("no headroom for Streamline Off");
        Console.WriteLine("PASS RTX 5060 Streamline reserve, transient pressure, other engines and rearm");
    }

    static void CheckFocusAndUi(){
        var queue=new QueuePressure();
        void Seed(int accepted){
            queue.Reset();
            for(int i=0;i<2;i++)queue.Observe(true,accepted,12,1000);
        }
        // 21:33:35.207 -> 21:33:39.214. The pre-pause cap was 30.4 FPS.
        Seed(31);
        float before=queue.Cap;
        for(int i=0;i<3;i++){
            queue.ChangeFocus(true,10000+i*5000,true,0);
            queue.ChangeFocus(false,14007+i*5000,true,0);
            if(!queue.Resuming||queue.Limit(0)!=before||queue.Limit(28)!=28)throw new Exception("lost resume cap");
        }
        // Replay the logged first window even if pacing failed to prevent it.
        queue.Observe(true,21,21,1005);
        if(queue.Resuming||queue.Cap!=24)throw new Exception("late foreground backoff");
        for(int i=0;i<4;i++)queue.Observe(true,24,0,1000);
        if(Math.Abs(queue.Cap-24.96f)>.01f)throw new Exception("resume cap stuck");
        foreach(var (elapsed,eligible,area) in new[]{(60001,true,0),(4007,false,0),(4007,true,13000)}){
            Seed(31);
            queue.ChangeFocus(true,10000,true,0);
            if(queue.ChangeFocus(false,10000+elapsed,eligible,area)||queue.Limit(0)!=0||queue.Resuming)
                throw new Exception("stale resume cap");
        }
        queue.Observe(true,21,21,1005);
        if(queue.Cap!=0)throw new Exception("premature normal backoff");
        queue.Reset();
        for(int i=0;i<2;i++)queue.Gpu.Observe(true,40,1000,99,24);
        queue.ChangeFocus(true,10000,true,0);
        queue.ChangeFocus(false,14007,true,0);
        if(Math.Abs(queue.Limit(0)-37.6f)>.01f)throw new Exception("lost GPU reserve");
        // 21:34:46..55. Accepted HUD counts include both partial windows.
        int[] accepted=[38,38,37,38,39,39,39,40,41,33];
        int previous=0;
        Seed(38);
        before=queue.Cap;
        for(int i=0;i<accepted.Length;i++){
            int status=i==9?0:16;
            bool hold=QueuePressure.UiWindow(previous,status,false);
            queue.Observe(true,accepted[i],i==9?8:0,1000,hold);
            if(!hold||queue.Cap!=before)throw new Exception("raised cap while UI protected");
            previous=status;
        }
        if(QueuePressure.UiWindow(0,15,false)||!QueuePressure.UiWindow(0,0,true))
            throw new Exception("UI fallback window classification");
        queue.Observe(true,29,12,1008);
        if(queue.Cap>=29)throw new Exception("UI exit ignored real queue pressure");
        Console.WriteLine("PASS foreground cap, severe resume pressure, expiry, area change and UI passthrough");
    }

    static void ReplayFsr(){
        // 0.16.4, 21:20:53..21:21:17. The old log gives accepted inputs
        // (HUD denominator), not realCount. Also replay a one-frame offset.
        (int ms,int accepted,int busy,int fps,double worker)[] trace=[
            (1048,8,8,15,195.79),(1016,8,7,14,245.75),(1035,7,9,16,251.01),
            (1048,6,6,11,283.33),(1058,8,7,13,234.47),(1019,6,8,12,282.80),
            (1040,7,6,13,287.92),(1019,7,7,14,284.78),(1010,4,5,10,283.18),
            (1011,8,6,14,215.36),(1033,7,8,14,227.62),(1053,7,8,13,252.38),
            (1050,7,8,13,224.15),(996,6,6,12,260.51),(1038,6,7,12,305.82),
            (1035,7,6,14,311.21),(989,6,6,12,322.14),(1012,6,7,12,307.02),
            (1019,6,7,12,305.33),(1008,7,6,14,303.00),(1000,6,7,12,300.67),
            (1011,6,7,12,301.80),(1003,7,6,14,302.10),(1020,7,7,14,284.37),
            (1000,7,7,14,272.62)
        ];
        foreach(int offset in new[]{0,1,-1}){
            var policy=new OutputCongestion();
            long now=90000;
            policy.Start(now-7000);
            var actions=new List<CongestionAction>();
            for(int i=0;i<trace.Length;i++){
                var r=trace[i];
                var action=policy.Observe(now+=r.ms,r.ms,true,r.accepted+r.busy,r.accepted+offset,
                    (long)Math.Round(r.fps*r.ms/1000.0),r.busy,r.busy,null,r.worker);
                if(action==CongestionAction.None)continue;
                if(actions.Count==0 && i!=2)throw new Exception("FSR recovery time");
                actions.Add(action);
                if(action==CongestionAction.Original)break;
                policy.Start(now);
            }
            if(!actions.SequenceEqual(new[]{CongestionAction.Drain,CongestionAction.Rebuild,CongestionAction.Original}))
                throw new Exception("FSR sustained queue rejects "+offset);
        }
        Console.WriteLine("PASS FSR 25-window replay with completion skew: Drain,Rebuild,Original");
    }

    static void CheckOriginalThroughput(){
        var queue=new QueuePressure();
        queue.Observe(true,6,7,1000);
        if(queue.Cap!=0)throw new Exception("early low-rate cap");
        queue.Observe(true,7,6,1000);
        if(queue.Cap!=24 || queue.Limit(20)!=20)throw new Exception("lost queue floor or manual cap");
        foreach(int factor in new[]{2,3,4}){
            // AMD and Intel provide worker timing. Streamline (including
            // CUDA XeFG) can stall in either Present or input retirement.
            foreach(var (present,worker) in new (double?,double)[]{(null,110),(65,5),(2,200)}){
                var policy=new OutputCongestion();
                long now=90000;
                policy.Start(now-5000);
                for(int i=1;i<=3;i++){
                    var result=policy.Observe(now+=1000,1000,true,14,7,7*factor,7,7,present,worker);
                    if(result!=(i==3?CongestionAction.Drain:CongestionAction.None))throw new Exception("masked x"+factor);
                }
            }
        }
        var guard=new OutputCongestion();
        long time=90000;
        guard.Start(time-5000);
        for(int i=0;i<10;i++){
            // Two bad samples interrupted by pause/loading, missing inputs,
            // fast processing, high throughput, or missing timing data.
            foreach(var (eligible,offered,completed,busy,missed,delay) in new[]{
                (false,14,7,7,7,250),(true,14,7,2,7,250),(true,14,7,7,7,32),
                (true,60,30,30,30,120),(true,8,8,0,0,300),(true,14,7,7,7,0)}){
                if(guard.Observe(time+=1000,1000,true,14,7,28,7,7,null,250)!=0 ||
                   guard.Observe(time+=1000,1000,true,14,7,28,7,7,null,250)!=0 ||
                   guard.Observe(time+=1000,1000,eligible,offered,completed,completed*4,busy,missed,null,delay)!=0)
                    throw new Exception("false masked recovery");
            }
        }
        CongestionAction LowRate(int ms=1000)=>guard.Observe(time+=ms,ms,true,8,4,16,4,4,null,240);
        if(LowRate()!=0 || LowRate()!=0 || LowRate(3000)!=0 ||
           LowRate()!=0 || LowRate()!=0 || LowRate()!=CongestionAction.Drain)
            throw new Exception("low input rate and gap");
        guard.Start(time);
        for(int i=0;i<8;i++)if(LowRate()!=0)throw new Exception("early recovery retry");
        if(LowRate()!=CongestionAction.Rebuild)throw new Exception("missing bounded retry");
        guard.Rebuilt(time);
        guard.Start(time);
        for(int i=0;i<70;i++)
            if(guard.Observe(time+=1000,1000,true,40,40,120,0,0,2,18)!=0)
                throw new Exception("escalated after healthy resume");
        if(LowRate()!=0 || LowRate()!=0 || LowRate()!=CongestionAction.Drain)
            throw new Exception("masked recovery failed to rearm");
        var manual=new OutputCongestion();
        manual.Start(time-5000);
        for(int i=1;i<=4;i++){
            bool pending=i%2==1;
            var action=manual.Observe(time+=1000,1000,true,13,pending?6:7,pending?12:14,
                pending?7:6,pending?7:6,null,300,stopPending:pending);
            if(action!=(i==4?CongestionAction.Drain:CongestionAction.None))
                throw new Exception("alternating manual stop priority");
        }
        Console.WriteLine("PASS x2/x3/x4 original-frame pressure, NV timing and false positives");
    }
}
