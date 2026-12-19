using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace FramePerfect;

internal static class ModuleInventory
{
    private static string Cell(string? text)=>string.IsNullOrWhiteSpace(text)?"-":
        new string(text.Take(128).Select(c=>char.IsControl(c)?' ':c).ToArray());

    internal static string Identify(string name,string origin,string metadata)
    {
        name=name.ToLowerInvariant();
        if(DlssSrModule.Candidate(name)&&metadata.Contains("NVIDIA Deep Learning SuperSampling",StringComparison.OrdinalIgnoreCase))return "DLSS SR";
        if(name.EndsWith(".bin")&&metadata.Contains("DLSS-G",StringComparison.OrdinalIgnoreCase))return "DLSS-G";
        if(name=="sodiumlightapi.dll"||metadata.Contains("SodiumLight",StringComparison.OrdinalIgnoreCase))return "SodiumLight";
        if(name.Contains("reshade")||metadata.Contains("reshade",StringComparison.OrdinalIgnoreCase))return "ReShade";
        if(name.Contains("renodx")||name.EndsWith(".addon64")||name.EndsWith(".addon"))return "图形插件";
        if(name is "nvcamera.dll" or "nvcamera64.dll")return "NVIDIA 摄影/滤镜候选";
        if(name.StartsWith("nvspcap")||name is "_nvspcaps64.dll" or "nvspapi64.dll")return "NVIDIA 叠加层/录制候选";
        if(name.StartsWith("rtsshooks")||name.StartsWith("discordhook")||name.StartsWith("gameoverlayrenderer")||
            name.StartsWith("graphics-hook")||name.StartsWith("specialk")||
            name.StartsWith("overwolf")||name.StartsWith("eosoverlay")||name.StartsWith("gamebarpresence"))
            return "叠加层/录制候选";
        if(name is "dxgi.dll" or "d3d11.dll" or "d3d9.dll" or "d3d12.dll" or "dinput8.dll" or "version.dll" or "winmm.dll")
            return origin=="Windows"?"系统组件":"可能的代理";
        if(name.StartsWith("nvngx")||name.StartsWith("sl.")||name.StartsWith("libxe")||name.StartsWith("amd_fidelityfx")||
            name is "sodiumnr.dll" or "sodiumdlssg.dll" or "optiscaler.dll" or "nvwgf2umx.dll" or "atidxx64.dll" or
            "amdxx64.dll" or "igd10iumd64.dll" or "d3d12core.dll" or "nvapi64.dll")return "图形运行库/驱动";
        return "-";
    }

    private static string Origin(string path,string game,string root)
    {
        static bool Under(string file,string dir)=>dir.Length>0&&file.StartsWith(
            Path.TrimEndingDirectorySeparator(dir)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
        if(Under(path,root))return "SodiumXIV";
        if(Under(path,game))return Path.GetDirectoryName(path)?.Equals(game,StringComparison.OrdinalIgnoreCase)==true?"游戏目录":"游戏子目录";
        if(Under(path,Environment.GetFolderPath(Environment.SpecialFolder.Windows)))
            return path.Contains(@"\DriverStore\",StringComparison.OrdinalIgnoreCase)?"DriverStore":"Windows";
        if(path.Contains(@"\XIVLauncher",StringComparison.OrdinalIgnoreCase)||path.Contains(@"\Dalamud\",StringComparison.OrdinalIgnoreCase))return "Dalamud/启动器";
        return "其他";
    }

    internal static string Read(Process process,string root,StringBuilder status,CancellationToken token)
    {
        var rows=new List<string>();
        var loaded=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var game="";
        try{
            game=Path.GetDirectoryName(process.MainModule?.FileName)??"";
            status.AppendLine($"进程运行 {(DateTime.Now-process.StartTime).TotalMinutes:F1} 分钟 · 私有内存 {process.PrivateMemorySize64/1048576} MiB · 工作集 {process.WorkingSet64/1048576} MiB · 句柄 {process.HandleCount} · 线程 {process.Threads.Count}");
        }catch(Exception e){status.AppendLine($"进程信息不完整 · {e.GetType().Name}");}
        try{status.AppendLine("特效宿主 · "+LightwardenHost.Capture().Description);}
        catch(Exception e){status.AppendLine("无法读取特效宿主 · "+e.GetType().Name);}
        status.AppendLine("图形相关模块候选（版本信息来自磁盘）");
        int errors=0;
        bool incomplete=false;
        try{
            foreach(ProcessModule module in process.Modules){
                token.ThrowIfCancellationRequested();
                try{
                    string path=module.FileName,name=Path.GetFileName(path),origin=Origin(path,game,root);
                    loaded.Add(path);
                    FileVersionInfo? info=null;
                    try{if(!path.StartsWith(@"\\",StringComparison.Ordinal))info=module.FileVersionInfo;}
                    catch(Exception){errors++;}
                    string original=Cell(Path.GetFileName(info?.OriginalFilename));
                    string label=Identify(name,origin,$"{original} {info?.ProductName} {info?.FileDescription}");
                    string row=$"{Cell(name)}\t{origin}\t{label}\t{Cell(info?.FileVersion)}\t{original}\t{Cell(info?.ProductName)}\t{Cell(info?.CompanyName)}";
                    rows.Add(row);
                    if(label!="-")status.AppendLine(row);
                }catch(Exception){errors++;incomplete=true;}
            }
        }catch(Exception e) when(e is not OperationCanceledException){status.AppendLine($"模块枚举不完整 · {e.GetType().Name}");errors++;incomplete=true;}
        foreach(var name in new[]{"Lightwarden.addon64",LightwardenSetup.Controller}){
            var target=Path.Combine(game,name);
            var state=loaded.Contains(target)?"已加载":loaded.Any(p=>name.Equals(Path.GetFileName(p),StringComparison.OrdinalIgnoreCase))
                ?"已加载（其他目录）":incomplete?"未知（模块枚举不完整）":"未加载";
            var disk=game==""?"未知":File.Exists(target)?"存在":"未找到";
            status.AppendLine($"{name} · 游戏目录 {disk} · {state}");
        }
        foreach(string folder in new[]{"FSR","Streamline","XeSS"}){
            token.ThrowIfCancellationRequested();
            try{status.AppendLine($"{folder} 桥接 · {CheckBridge(Path.Combine(root,folder),loaded)}");}
            catch(Exception e){status.AppendLine($"{folder} 桥接检查失败 · {e.GetType().Name}");}
        }
        rows.Sort(StringComparer.OrdinalIgnoreCase);
        status.AppendLine($"进程模块 {rows.Count} · 读取异常 {errors}");
        return $"本进程可枚举的模块 · {rows.Count} · 读取异常 {errors}。分类仅供定位，无法据此确认注入方式或功能是否启用。\n文件名\t位置类别\t识别提示\t文件版本\t原始文件名\t产品\t厂商\n"+string.Join("\n",rows);
    }

    internal static string CheckBridge(string dir,HashSet<string> loaded)
    {
        var pointer=new FileInfo(Path.Combine(dir,"bridge.sha256"));
        if(!pointer.Exists)return "无清单";
        if(pointer.Length>256||pointer.Attributes.HasFlag(FileAttributes.ReparsePoint)||
            File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))return "跳过异常清单";
        var hash=File.ReadAllText(pointer.FullName).Trim();
        if(hash.Length!=64||!hash.All(Uri.IsHexDigit))return "清单无效";
        var file=new FileInfo(Path.Combine(dir,hash+".dll"));
        if(!file.Exists)return "目标缺失";
        if(file.Length>64*1024*1024||file.Attributes.HasFlag(FileAttributes.ReparsePoint))return "跳过异常文件";
        using var stream=file.OpenRead();
        string check=hash.Equals(Convert.ToHexString(SHA256.HashData(stream)),StringComparison.OrdinalIgnoreCase)?"匹配":"不匹配";
        return $"{hash} · SHA256 {check} · 目标路径已加载 {loaded.Contains(file.FullName)}";
    }

    internal static void SystemInfo(StringBuilder status)
    {
        status.AppendLine($"逻辑处理器 {Environment.ProcessorCount} · 托管堆 {GC.GetTotalMemory(false)/1048576} MiB · GC {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");
        if(!OperatingSystem.IsWindows())return;
        try{
            using var cpu=Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            using var graphics=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers");
            status.AppendLine($"CPU {Cell(cpu?.GetValue("ProcessorNameString") as string)} · HAGS 配置 {graphics?.GetValue("HwSchMode") switch{2=>"开启",1=>"关闭",_=>"系统默认"}}");
        }catch(Exception e){status.AppendLine($"系统配置读取失败 · {e.GetType().Name}");}
    }
}
