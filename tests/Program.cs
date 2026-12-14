using FramePerfect;

static void Check(bool ok,string reason)
{
    if(!ok)throw new InvalidOperationException(reason);
}

var routing=new FrameBoundary();
Check(routing.Update(1,true),"first frame");
for(int i=0;i<10000;i++){
    Check(!routing.Enter(2),"foreign thread");
    bool early=routing.Enter(1);
    Check(early==(i>=8)&&early!=routing.Update(1,true),"one wait per frame");
}
Check(routing.Enter(1)&&!routing.Enter(1)&&!routing.Update(1,true),"skipped update");
Check(routing.Update(1,true)&&!routing.Active,"missing loop");
Check(routing.Update(2,false)&&!routing.Enter(2),"opt out");
for(int i=0;i<9;i++){
    Check(!routing.Enter(2)&&routing.Update(2,true),"re-arm");
}
Check(routing.Enter(2)&&!routing.Update(2,false)&&!routing.Enter(2),"disable after early wait");
Console.WriteLine("PASS early wait pairing, missing ticks, thread changes and opt-out");
var history=new PresentHistory();
var scratch=new float[512];
var fixture=new List<float>();
var random=new Random(17);
for(int i=0;i<5000;i++){
    float ms=random.Next(1,28);
    fixture.Add(ms);
    history.Add(ms);
    if(i%37!=0)continue;
    float sum=0;
    var expected=new List<float>();
    for(int j=i;j>=0&&sum<1000&&expected.Count<512;j--){
        sum+=fixture[j];
        expected.Add(fixture[j]);
    }
    expected.Reverse();
    int n=history.Read(scratch,out float mean,out float p99);
    Check(expected.SequenceEqual(scratch.Take(n)),"sequence");
    Check(Math.Abs(mean-expected.Average())<.001,"mean");
    Check(p99==expected.Order().ElementAt((int)Math.Ceiling(n*.99)-1),"p99");
}
foreach(var invalid in new[]{0f,float.NaN,float.PositiveInfinity,-1f,1000f}){
    history.Add(11);
    history.Add(invalid);
    Check(history.Read(scratch,out _,out _)==0,"gap reset");
}
for(int i=0;i<1025;i++)history.Add(1);
Check(history.Read(scratch,out _,out _)==512,"ring capacity");
Console.WriteLine("PASS rolling history, order, mean, P99 and discontinuities");

var life=new CallbackLifetime();
static void Sample(PresentHistory h,CallbackLifetime callbacks,float[] buffer){
    for(int i=0;i<100000;i++){
        using var lease=callbacks.Enter();
        h.Add(8);
        if(i%30==0)h.Read(buffer,out _,out _);
    }
}
Sample(history,life,scratch);
long start=GC.GetAllocatedBytesForCurrentThread();
Sample(history,life,scratch);
long allocated=GC.GetAllocatedBytesForCurrentThread()-start;
Check(allocated==0,"allocations: "+allocated);
Console.WriteLine($"PASS 100000 samples including callback leases and 3334 HUD reads: {allocated} B allocated");

for(int i=0;i<200;i++){
    var owner=new CallbackLifetime();
    int disposed=0;
    var leases=Enumerable.Range(0,16).Select(_=>owner.Enter()).ToArray();
    owner.Close(()=>Interlocked.Increment(ref disposed));
    Check(disposed==0,"premature cleanup");
    Parallel.ForEach(leases,lease=>lease.Dispose());
    owner.Close(()=>Interlocked.Increment(ref disposed));
    Check(disposed==1,"cleanup count");
}
Console.WriteLine("PASS concurrent callback teardown, 200 rounds");

var directory=Directory.CreateTempSubdirectory("sodium-tests-");
try{
    using(var file=new FileLog(directory.FullName)){
        Parallel.For(0,1000,i=>file.Enqueue($"record-{i}"));
        file.Warn("tail");
    }
    string[] lines=File.ReadAllLines(Path.Combine(directory.FullName,"startup.log"));
    Check(lines.Length==1001&&lines[^1].EndsWith("tail"),"shutdown drain");
    Check(lines.Take(1000).Select(l=>l.Split("record-")[1]).Distinct().Count()==1000,"lost records");
    using(var failed=new FileLog(Path.Combine(directory.FullName,"startup.log"))){
        failed.Info("cannot write to a file as directory");
        failed.Dispose();
        Check(failed.Failure!=null,"log failure was hidden");
    }
    Console.WriteLine("PASS multi-producer logs, shutdown drain and inaccessible path");
}finally{directory.Delete(true);}

namespace FramePerfect
{
    internal static class Plugin
    {
        internal static StubLog? PluginLog=>null;
    }
    internal sealed class StubLog
    {
        internal void Warning(string message){}
        internal void Error(string message){}
    }
}
