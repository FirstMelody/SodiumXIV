using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace FramePerfect;

internal sealed class Presentation(string root, Action<string> log) : IDisposable
{
    private readonly CancellationTokenSource cancel = new();
    internal volatile string Report = "采样时保持游戏前台，关闭遮挡窗口。仅统计主交换链。";
    internal volatile bool Busy;
    internal volatile string Support = "将在采样时查询当前显示器的硬件能力";
    private const string Tool = @"C:\Program Files\AMD\CNext\CNext\PresentMon-x64.exe";
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    internal void Start(int pid,nuint output=0)
    {
        if (Busy) return;
        Busy = true;
        var ct = cancel.Token;
        Report = "正在启动 PresentMon…";
        _ = Task.Run(async () =>
        {
            try { await Capture(pid,ct,output); }
            catch (OperationCanceledException) { Report = "已取消"; }
            catch (Exception e) { Report = "采样失败 · " + e.Message; }
            finally { Busy = false; }
        });
    }

    private async Task Capture(int pid,CancellationToken ct,nuint output)
    {
        try
        {
            using var game=Process.GetProcessById(pid);
            Support=OutputSupport.Read(game.MainWindowHandle);
            log(Support);
        }
        catch(Exception e) { Support="显示器查询失败 · "+e.Message; }
        if (!File.Exists(Tool)) throw new FileNotFoundException("未找到 AMD PresentMon");
        if(!string.Equals(DllUpdater.VerifySignature(Tool,true),"Advanced Micro Devices",StringComparison.Ordinal))
            throw new InvalidDataException("PresentMon 签名错误");
        Directory.CreateDirectory(root);
        var id = Guid.NewGuid().ToString("N");
        var csv = Path.Combine(root,id+".csv");
        var info = new ProcessStartInfo(Tool) { UseShellExecute=false, CreateNoWindow=true,
            WorkingDirectory=Path.GetDirectoryName(Tool)! };
        foreach (var arg in new[]{"-process_id",pid.ToString(),"-output_file",csv,"-session_name","FPCN"+id,
            "-timed","12","-terminate_after_timed","-no_top"}) info.ArgumentList.Add(arg);
        ct.ThrowIfCancellationRequested();
        using var proc=Process.Start(info) ?? throw new IOException("PresentMon 启动失败");
        var clock=Stopwatch.StartNew();
        var focus = new List<(double t,bool active)>();
        while (!proc.HasExited && clock.Elapsed.TotalSeconds < 22)
        {
            GetWindowThreadProcessId(GetForegroundWindow(),out uint owner);
            var t=clock.Elapsed.TotalSeconds;
            focus.Add((t,owner==pid));
            Report=$"采样中 · 剩余 {Math.Max(0,12-(int)t)} 秒 · "+(owner==pid?"游戏前台":"请切回游戏");
            await Task.Delay(50,ct);
        }
        if (!proc.HasExited) throw new TimeoutException("PresentMon 未按时结束");
        if (!File.Exists(csv) || proc.ExitCode!=0) throw new IOException($"PresentMon 没有生成有效记录（{proc.ExitCode}）");
        var intervals=new List<(double from,double to)>();
        double from=-1;
        foreach(var point in focus.Append((t:clock.Elapsed.TotalSeconds,active:false)))
        {
            if(point.active && from<0) from=point.t;
            if(!point.active && from>=0)
            {
                if(point.t-from>1) intervals.Add((from+.4,point.t-.4));
                from=-1;
            }
        }
        var result=Analyze(File.ReadLines(csv),pid,t=>intervals.Any(i=>i.from<=t && t<=i.to),output);
        var last=Path.Combine(root,"last.csv");
        File.Move(csv,last,true);
        Report=result;
        log($"PresentMon {result} | {last}");
    }

    internal static string Analyze(IEnumerable<string> lines,int pid,Func<double,bool> active,nuint output=0)
    {
        using var it=lines.GetEnumerator();
        if(!it.MoveNext()) throw new InvalidDataException("记录为空");
        var h=it.Current.TrimStart('\uFEFF').Split(',');
        int Col(string n) => Array.IndexOf(h,n) is int i && i>=0 ? i : throw new InvalidDataException("缺少列 "+n);
        int id=Col("ProcessID"), mode=Col("PresentMode"), chain=Col("SwapChainAddress"), time=Col("TimeInSeconds"),
            dropped=Col("Dropped"), ms=Col("msBetweenPresents");
        var rows=new List<(string chain,string mode,bool drop,double ms)>();
        while(it.MoveNext())
        {
            var a=it.Current.Split(',');
            if(a.Length!=h.Length || a[id]!=pid.ToString() ||
               !double.TryParse(a[time],CultureInfo.InvariantCulture,out var t) || !active(t) ||
               !double.TryParse(a[ms],CultureInfo.InvariantCulture,out var dt) || !double.IsFinite(dt) || dt<=0) continue;
            if(output!=0){
                var s=a[chain].AsSpan();
                if(s.StartsWith("0x",StringComparison.OrdinalIgnoreCase))s=s[2..];
                if(!ulong.TryParse(s,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var addr)||addr!=output)continue;
            }
            rows.Add((a[chain],a[mode],a[dropped]=="1",dt));
        }
        var main=rows.GroupBy(f=>f.chain).OrderByDescending(g=>g.Count()).FirstOrDefault();
        if(main==null || main.Count()<20) return "有效前台帧不足，请保持游戏前台重新采样。";
        var shown=main.Where(f=>!f.drop).ToArray();
        if(shown.Length==0) return "没有可用的显示帧。";
        var modes=shown.GroupBy(f=>f.mode).OrderByDescending(g=>g.Count());
        var flip=shown.Count(f=>f.mode.Contains("Independent Flip",StringComparison.OrdinalIgnoreCase));
        var times=main.Select(f=>f.ms).Order().ToArray();
        var p99=times[(int)Math.Ceiling(times.Length*.99)-1];
        return (output==0?"":"无边框 Flip 输出 · ")+$"前台提交 {times.Length} 帧 · {1000/times.Average():F1} FPS · P99 帧间隔 {p99:F2} ms · 未显示 {times.Length-shown.Length} 帧\n"+
               $"Independent Flip 占已显示帧 {100.0*flip/shown.Length:F1}%\n"+
               string.Join("\n",modes.Select(g=>$"{g.Key}   {g.Count()} 帧"));
    }

    public void Dispose() { cancel.Cancel(); cancel.Dispose(); }
}
