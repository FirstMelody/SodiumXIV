using System.Diagnostics;
using System.Globalization;
using System.Text;
using Dalamud.Bindings.ImGui;

namespace FramePerfect;

public sealed partial class Plugin
{
    private readonly CancellationTokenSource reportCancel=new();
    private volatile string reportStatus="",reportPath="";
    private int exporting;

    private string DiagnosticSummary()=>$"SodiumXIV {BuildVersion}\n游戏目录 {original}\n首次备份 {saved}\n{modules}\n{chainInfo}\n{fg?.FlipStatus}\n{fg?.ComboStatus}\n{fg?.ScheduleStats}\n{fg?.LayerStatus}\n{fg?.HudReport}\n{fg?.UiStatusText}\n{fg?.UiSampleText}\n{fg?.XeLLDiagnostic}\n{fg?.AdapterName} · {gpuText} {gpuHint}\n超分路由 · {fg?.RouteReason}\n{fg?.XeStatus} · {fg?.XeFrames} 帧\n{inputInfo}\nFSR FG {fg?.Status}\n{presentation.Support}\n{presentation.Report}\n{message}\n{error}";

    private void DrawReportActions()
    {
        if(ImGui.Button("复制诊断"))ImGui.SetClipboardText(DiagnosticArchive.Redact(DiagnosticSummary()));
        ImGui.SameLine();
        if(Volatile.Read(ref exporting)==0){
            if(ImGui.Button("导出诊断包"))StartReport();
            if(ImGui.IsItemHovered())ImGui.SetTooltip("包含已加载插件列表、画面设置、运行状态、最近帧时间和插件日志。导出后打开文件位置，不会自动上传。");
            if(reportPath.Length>0){
                ImGui.SameLine();
                if(ImGui.SmallButton("打开位置"))RevealReport(reportPath);
                ImGui.SameLine();
                if(ImGui.SmallButton("复制路径"))ImGui.SetClipboardText(reportPath);
            }
        }else ImGui.TextColored(Subtle,"正在打包…");
        if(reportStatus.Length>0)ImGui.TextWrapped(reportStatus);
    }

    private async void StartReport()
    {
        if(Volatile.Read(ref shuttingDown)!=0 || Interlocked.Exchange(ref exporting,1)!=0)return;
        reportPath=reportStatus="";
        try{
            var token=reportCancel.Token;
            var path=await CreateReport(token).ConfigureAwait(false);
            if(token.IsCancellationRequested)return;
            reportPath=path;
            RevealReport(path);
        }catch(OperationCanceledException){}catch(Exception ex){
            reportStatus="导出失败 · "+ex.Message;
        }finally{Volatile.Write(ref exporting,0);}
    }

    private string LoadedPlugins()
    {
        static string Cell(string? value){
            if(string.IsNullOrEmpty(value))return "-";
            return new string(value.Take(160).Select(c=>char.IsControl(c)?' ':c).ToArray());
        }
        try{
            var rows=pi.InstalledPlugins.Where(p=>p.IsLoaded)
                .OrderBy(p=>p.InternalName,StringComparer.OrdinalIgnoreCase)
                .Select(p=>$"{Cell(p.Name)}\t{Cell(p.InternalName)}\t{p.Version}").ToArray();
            return $"已加载插件 · {rows.Length}\n显示名\t内部名\t版本\n"+string.Join("\n",rows);
        }catch(Exception e){return "插件列表读取失败 · "+e.GetType().Name;}
    }

    private Task<string> CreateReport(CancellationToken token)
    {
        // Snapshot Dalamud state before switching to a worker.
        var plugins=LoadedPlugins();
        if(fg?.AdapterReady==true){
            try{inputInfo=FrameInputs.Read();}catch(Exception){ /* Keep the last sample. */ }
            if(chainInfo.Length==0)try{chainInfo=SwapChainStatus.Read();}catch(Exception){ /* Device transition. */ }
        }
        var root=Path.GetDirectoryName(log.FilePath)!;
        var times=new float[512];
        int n=0;
        float mean=0,p95=0,p99=0;
        if(pacing!=null)n=pacing.History.Read(times,out mean,out p95,out p99);
        Array.Resize(ref times,n);
        var report=new StringBuilder()
            .AppendLine($"SodiumXIV {BuildVersion} · {DateTimeOffset.Now:O}")
            .AppendLine($"{Environment.OSVersion} · {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription} · Dalamud {typeof(Dalamud.Plugin.IDalamudPluginInterface).Assembly.GetName().Version}")
            .AppendLine($"DLSS Hook {dlss?.HooksOk} · Present Hook {pacing?.HookOk} · {pacing?.WaitStatus}")
            .AppendLine($"原始帧样本 {n} · 平均 {mean:F2} ms · P95 {p95:F2} ms · P99 {p99:F2} ms")
            .AppendLine($"输出 {fg?.SelectedMode} · 正在切换 {fg?.Changing} · 后台暂停 {fg?.Paused} · 独占全屏 {fg?.ExclusiveOutput}")
            .AppendLine($"ChillFrame {fg?.ExternalPacing} · Acrylic {fg?.AcrylicLoaded} · CleanWindow 过滤 {cleanWindow?.Attached==true} · 冲突 {fg?.CaptureConflict}")
            .AppendLine($"NR {nrRouted} · 配置 {nrProfile} · 独立版 {standalone!=null} · {standaloneError} {standalone?.Failure}")
            .AppendLine($"NR 工作尺寸 {snapshot.WorkW}×{snapshot.WorkH} · 目标 {snapshot.TargetW}×{snapshot.TargetH} · 交付 {snapshot.Delivered} · 跳过 {snapshot.Skipped} · 模型 {snapshot.ModelUs} us")
            .AppendLine($"{qualityInfo} · {fg?.DlssError} · {fg?.LatencyStats} · {pacing?.ReflexState}")
            .AppendLine($"{fg?.ComboHud} · {fg?.Rate} · {fg?.UiStatusText}")
            .AppendLine(DiagnosticSummary());
        if(fg is {} generation){
            var libs=generation.Runtimes;
            foreach(var bundle in new[]{libs.Fsr,libs.XeSr,libs.Intel})
                report.AppendLine($"{bundle.Description} · {string.Join(", ",bundle.Versions)} · {bundle.Status}");
            if(generation.Rtx)report.AppendLine($"Streamline {generation.PrimaryFg.Status} · CUDA {generation.Installer(true).CudaInstalled}");
        }
        // Only scalar graphics preferences. No config files, paths or arbitrary strings.
        var settings=new StringBuilder();
        foreach(var prop in typeof(Configuration).GetProperties()){
            var type=prop.PropertyType;
            if(prop.CanRead&&(type.IsEnum||type.IsPrimitive))
                settings.AppendLine($"{prop.Name}={Convert.ToString(prop.GetValue(quality),CultureInfo.InvariantCulture)}");
        }
        foreach(var item in nrSettings)
            if(item.Key.StartsWith("NR",StringComparison.Ordinal)&&item.Key.All(char.IsAsciiLetterOrDigit))
                settings.AppendLine(FormattableString.Invariant($"{item.Key}={item.Saved}"));
        return Task.Run(()=>DiagnosticArchive.Create(root,report.ToString(),settings.ToString(),plugins,times,token),token);
    }

    private void RevealReport(string path)
    {
        if(!File.Exists(path)){reportStatus="找不到诊断包，请重新导出。";return;}
        try{
            var explorer=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
            using var process=Process.Start(new ProcessStartInfo(explorer,$"/select,\"{path}\""){UseShellExecute=false});
            reportStatus="已生成 "+Path.GetFileName(path)+"，请检查后手动发送给开发者。";
        }catch(Exception){reportStatus="诊断包已保存，无法打开资源管理器，请复制路径。";}
    }
}
