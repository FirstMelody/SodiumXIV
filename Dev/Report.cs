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
    private bool inGPose;

    private string DisplayStatus()=>SwapChainStatus.Read()+"\n"+string.Join("  ", DisplayOptions.Select(n=>n+"="+(config.System.TryGetUInt(n,out var val)?val.ToString():"?")));

    private readonly record struct Sample(long Time,int Count,float Mean,float P95,float P99,float Max,
        OutputMode Active,OutputMode Requested,bool InWorld,bool Paused,bool Behind,bool Nr,
        float Limit,float QueueCap,float GpuCap,float Ratio,int Gpu,bool Board,bool GPose,int Relief,bool OriginalOnly,
        int UsedMiB,int BudgetMiB,int LightMemory);
    private readonly Sample[] timeline=new Sample[30];
    private long nextSample,lastSequence;
    private int cursor;
    private void SampleDiagnostics()
    {
        long now=Environment.TickCount64;
        if(now<nextSample)return;
        nextSample=now+1000;
        if(fg is not {} gen||pacing is not {HookOk:true} timing)return;
        var history=timing.History;
        var sequence=history.Sequence;
        Span<float> times=stackalloc float[512];
        float mean=0,p95=0,p99=0,max=0;
        int count=sequence==lastSequence?0:history.Read(times,out mean,out p95,out p99);
        lastSequence=sequence;
        foreach(float ms in times[..count])max=Math.Max(max,ms);
        var gpu=gpuLoad.Peek(gen.AdapterLuid);
        var memory=gen.RecentMemory(now);
        var sample=new Sample(now,count,mean,p95,p99,max,gen.ActiveMode,gen.SelectedMode,gen.InWorld,gen.Paused,
            gen.GenerationBehind,nrRouted,gen.Limiter.Current,gen.QueueCap,gen.GpuCap,gen.Limiter.SubmissionRatio,
            gpu?.Percent??-1,gpu?.Board??false,inGPose,gen.Relief,gen.OriginalOnly,memory.Used,memory.Budget,gen.LightingMemory);
        lock(timeline){
            timeline[cursor]=sample;
            cursor=(cursor+1)%timeline.Length;
        }
    }

    private string RecentPerformance()
    {
        var csv=new StringBuilder("age_ms,samples,original_fps,mean_ms,p95_ms,p99_ms,max_ms,active,requested,in_world,paused,behind,nr,limit_fps,queue_cap_fps,gpu_cap_fps,submission_ratio,gpu_percent,gpu_source,gpose,relief_level,fg_bypass,vram_used_mib,vram_budget_mib,lw_memory_level\n");
        lock(timeline){
            long now=Environment.TickCount64;
            for(int i=0;i<timeline.Length;i++){
                var s=timeline[(cursor+i)%timeline.Length];
                if(s.Time==0||now-s.Time>30000)continue;
                string source=s.Gpu<0?"NA":s.Board?"NVML":"PDH";
                csv.AppendLine(FormattableString.Invariant($"{now-s.Time},{s.Count},{(s.Mean>0?1000/s.Mean:0):F2},{s.Mean:F3},{s.P95:F3},{s.P99:F3},{s.Max:F3},{s.Active},{s.Requested},{s.InWorld},{s.Paused},{s.Behind},{s.Nr},{s.Limit:F2},{s.QueueCap:F2},{s.GpuCap:F2},{s.Ratio:F2},{s.Gpu},{source},{s.GPose},{s.Relief},{s.OriginalOnly},{s.UsedMiB},{s.BudgetMiB},{s.LightMemory}"));
            }
        }
        return csv.ToString();
    }

    private string DiagnosticSummary()=>$"SodiumXIV {BuildVersion}\n游戏目录 {original}\n首次备份 {saved}\n{modules}\n{chainInfo}\n{fg?.FlipStatus}\n{fg?.ComboStatus}\n{fg?.ScheduleStats}\n{fg?.LayerStatus}\n{fg?.TailReport}\n{hideWatch.Report}\n{fg?.HudReport}\n{fg?.UiStatusText}\n{fg?.UiSampleText}\n{fg?.XeLLDiagnostic}\n{fg?.AdapterName} · {gpuText} {gpuHint}\n{LwReport()}\n超分路由 · {fg?.RouteReason}\n{fg?.XeStatus} · {fg?.XeFrames} 帧\n{inputInfo}\nFSR FG {fg?.Status}\n{presentation.Support}\n{presentation.Report}\n{message}\n{error}";

    private void DrawReportActions()
    {
        if(ImGui.Button("复制诊断"))ImGui.SetClipboardText(DiagnosticArchive.Redact(DiagnosticSummary()));
        ImGui.SameLine();
        if(Volatile.Read(ref exporting)==0){
            if(ImGui.Button("导出诊断包"))StartReport();
            if(ImGui.IsItemHovered())ImGui.SetTooltip("打包日志与配置（仅存本机）");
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
        ReadLightwardenPlugin();
        lwLive=LightwardenLive();
        if(fg?.AdapterReady==true){
            try{inputInfo=FrameInputs.Read();}catch(Exception){ /* Keep the last sample. */ }
            try{chainInfo=DisplayStatus();}catch(Exception){ /* Device transition. */ }
        }
        var root=Path.GetDirectoryName(log.FilePath)!;
        var times=new float[512];
        int n=0;
        float mean=0,p95=0,p99=0;
        if(pacing!=null)n=pacing.History.Read(times,out mean,out p95,out p99);
        Array.Resize(ref times,n);
        var outputWindow=fg?.ActiveMode switch{
            null=>"未知", OutputMode.Fsr or OutputMode.Native=>"游戏原窗口",_=>"独立 Flip 窗口"
        };
        var xe=SavedXe;
        string xeScale=xe.Mode==0?"跟随游戏":$"{xe.Ratio:P1} · 锁定 {xe.Locked}";
        string? xeInput=fg?.SpatialGameInput==true?"补帧输入为游戏 FSR":
            fg?.WaitingForXeScene==true?FrameGeneration.XeSceneWaitLabel:fg?.XeDimensions;
        var report=new StringBuilder()
            .AppendLine($"SodiumXIV {BuildVersion} · {DateTimeOffset.Now:O}")
            .AppendLine($"{Environment.OSVersion} · {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription} · Dalamud {typeof(Dalamud.Plugin.IDalamudPluginInterface).Assembly.GetName().Version}")
            .AppendLine($"本进程加载过 {LoadedVersions} · Streamline 宿主待重启更新 {fg?.HostOutdated} · DLSS 缩放档位返回全分辨率 {dlss?.ScaleForced} · 输出降级 {(fg?.FallbackNote is {Length:>0} note?note:"无")}")
            .AppendLine($"DLSS Hook {dlss?.HooksOk} · Present Hook {pacing?.HookOk} · {pacing?.WaitStatus}")
            .AppendLine($"ReShade 深度自动校正 · {dlss?.Depth?.Status??"未连接外部控制组件"} {controllerUpdate}".TrimEnd())
            .AppendLine($"Lightwarden 运动模糊校正 · {dlss?.Depth?.MotionStatus??"未连接外部控制组件"}")
            .AppendLine($"原始帧样本 {n} · 平均 {mean:F2} ms · P95 {p95:F2} ms · P99 {p99:F2} ms")
            .AppendLine($"保存 {OutputSettings.SavedMode(quality)} · 请求 {fg?.SelectedMode} · 当前引擎 {fg?.ActiveMode} · 角色已入场 {fg?.InWorld} · GPose {inGPose} · 正在切换 {fg?.Changing} · 后台暂停 {fg?.Paused} · 独占全屏 {fg?.ExclusiveOutput}")
            .AppendLine($"FSR FG 兼容模式 · 设置 {!quality.PreferFlip} · 当前输出 {outputWindow} · 原窗口补帧 {fg?.ActiveMode==OutputMode.Fsr}")
            .AppendLine(fg?.ColorReport)
            .AppendLine($"世界辅助线采集配对 {fg?.GuidePairs}")
            .AppendLine($"卫月多视口曾启用 {viewportLookup!=null} · DXGI 快速识别 {(viewportLookup is {IsCompletedSuccessfully:true,Result:{} lookup}?lookup.Hits.ToString():"未启用")}")
            .AppendLine($"Acrylic {fg?.AcrylicLoaded} {acrylicNameplates?.Report} · CleanWindow {cleanWindow.LoadedVersion?.ToString()??"未加载"} · 需更新 {cleanWindow.NeedsUpdate}")
            .AppendLine($"过载保护 {quality.BalanceFsrQueue} · 档位 {fg?.Relief} · 光照显存保护 {fg?.LightingMemory} · 临时仅原帧 {fg?.OriginalOnly} · 允许降分辨率 NR {quality.AllowNrRelief} / 动态 DLSS {quality.AllowDynamicRelief}")
            .AppendLine($"NR {nrRouted} · 配置 {nrProfile} · 独立版 {standalone!=null} · {standaloneError} {standalone?.Failure}")
            .AppendLine($"外置 NR 桥 · {(FrameGeneration.ExternalNrBridge is {Length:>0} bridge?bridge:"未加载")}")
            .AppendLine($"DLSS SR · {standalone?.SrLabel??srWait}")
            .AppendLine($"{fg?.SrName??"XeSS"} · 模式 {xe.Mode} · 比例 {xeScale} · CAS {xe.Sharpness:P0} · {xeInput}")
            .AppendLine($"NR 工作尺寸 {snapshot.WorkW}×{snapshot.WorkH} · 目标 {snapshot.TargetW}×{snapshot.TargetH} · 交付 {snapshot.Delivered} · 跳过 {snapshot.Skipped} · 模型 {snapshot.ModelUs} us")
            .AppendLine($"{qualityInfo} · {fg?.DlssError} · {fg?.LatencyStats} · {pacing?.ReflexState}")
            .AppendLine($"NVIDIA DLSS FG 倍率配置 · {fg?.FrameProfile?.Detail??"未检测"} · 插件设置 {quality.FgMultiplier}（0 为自适应）")
            .AppendLine($"{fg?.ComboHud} · {fg?.Rate} · {fg?.UiStatusText}")
            .AppendLine($"后台原帧限制 {quality.LimitBackground} · 上限 {quality.BackgroundLimit} FPS · 当前后台限速 {fg?.Limiter.Background} · 服务器信息栏 {quality.ShowDtr}")
            .AppendLine($"原帧上限 {fg?.Limiter.Current:F1} · 队列保护 {fg?.QueueCap:F1} · GPU 保护 {fg?.GpuCap:F1} · 提交倍率估计 {fg?.Limiter.SubmissionRatio:F2}")
            .AppendLine("timeline.csv · age_ms 为导出前毫秒数，GPU 或显存 -1 表示无近期读数，NVML 为整卡，PDH 为进程。上限 0 表示未限制。原帧与提交倍率不能代表实际显示帧率。")
            .AppendLine(DiagnosticSummary());
        if(fg?.BindingReport is {} binding)report.AppendLine(binding);
        if(log.Failure is {} failure)report.AppendLine("日志写入失败 · "+failure);
        using(var process=Process.GetCurrentProcess())
            report.AppendLine($"游戏进程 · 私有内存 {process.PrivateMemorySize64>>20} MiB · 托管堆 {GC.GetTotalMemory(false)>>20} MiB · 句柄 {process.HandleCount}");
        var nrResources=standalone?.ResourceState??StandaloneBridge.StopState;
        if(nrResources.Length>0)report.AppendLine($"NR 资源 · {nrResources}");
        if(fg is {} generation){
            var libs=generation.Runtimes;
            foreach(var bundle in new[]{libs.Fsr,libs.FsrSr,libs.XeSr,libs.Intel})
                report.AppendLine($"{bundle.Description} · {string.Join(", ",bundle.Versions)} · {bundle.Status}");
            report.AppendLine(generation.BudgetStatus);
            report.AppendLine(generation.OutputResources());
            if(generation.FsrInputReport.Length!=0)report.AppendLine(generation.FsrInputReport);
            if(generation.Rtx)report.AppendLine($"DLSSG 运行库 {generation.PrimaryFg.Status} · CUDA XeFG 运行库 {generation.Installer(true).Status} · CUDA 内核 {generation.Installer(true).CudaInstalled}");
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
        var recent=RecentPerformance();
        long renderLuid=fg is {AdapterReady:true} adapter?adapter.AdapterLuid:0;
        return Task.Run(()=>{
            if(renderLuid!=0){
                try{
                    using var game=Process.GetCurrentProcess();
                    report.AppendLine(OutputSupport.Read(game.MainWindowHandle,renderLuid));
                }catch(Exception e){report.AppendLine($"显示器信息读取失败 · {e.GetType().Name}");}
            }
            return DiagnosticArchive.Create(root,report.ToString(),settings.ToString(),plugins,times,recent,token,AppContextGameDir());
        },token);
    }

    private void RevealReport(string path)
    {
        if(!File.Exists(path)){reportStatus="找不到诊断包，请重新导出。";return;}
        try{
            var explorer=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
            using var process=Process.Start(new ProcessStartInfo(explorer,$"/select,\"{path}\""){UseShellExecute=false});
            reportStatus="已生成 "+Path.GetFileName(path);
        }catch(Exception){reportStatus="已保存，请复制路径";}
    }
}
