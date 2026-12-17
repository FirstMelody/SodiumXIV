namespace FramePerfect;

internal static class CongestionTests
{
    internal static void Run(){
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
                var action=policy.Observe(time,ms,true,row.inputs,(long)Math.Round(row.submitted*ms/1000.0),
                    row.busy,row.missed,row.present,0,true);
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
            =>guard.Observe(now+=ms,ms,eligible,19,submits,busy,13,present,250,nv);
        for(int i=0;i<10;++i){
            if(Sample()!=0||Sample()!=0||Sample(false)!=0||Sample(busy:1)!=0||Sample(submits:38)!=0||
                Sample(present:2)!=0||Sample(ms:3000)!=0)throw new Exception("false recovery");
        }
        if(Sample(nv:false)!=0||Sample(nv:false)!=0||Sample(nv:false)!=CongestionAction.Drain)throw new Exception("non-NV recovery");
        for(int i=0;i<70;i++)if(Sample(submits:38)!=0)throw new Exception("stable session");
        if(Sample()!=0||Sample()!=0||Sample()!=CongestionAction.Drain)throw new Exception("recovery cooldown");
        Console.WriteLine("PASS congestion exclusions, worker latency fallback and rearm");
    }
}
