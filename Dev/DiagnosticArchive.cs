using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace FramePerfect;

// The game thread supplies a snapshot. Only read the plugin's own named logs.
// Never recurse into a player's configuration folder or include Dalamud chat.
internal static class DiagnosticArchive
{
    private static readonly Regex Sensitive=new(
        @"(?i)(?:[a-z]:[\\/]|\\\\|https?://|(?:authorization|cookie|token|password|api[_-]?key)\s*[:=])[^\r\n]*",
        RegexOptions.NonBacktracking);
    private static readonly Regex Email=new(@"[\w.+-]+@[\w.-]+\.\w+",RegexOptions.NonBacktracking);

    private static readonly Regex HostEvent=new(
        @"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d(?:\.\d+)? (?:[+-]\d\d:\d\d )?\[(?:INF|WRN|ERR|FTL)\] (?:\[LocalPlugin\] [^\r\n]*\bSodiumXIV\b|\[SodiumXIV\] |(?:\[[\w.]+\] )?SodiumXIV is leaking \d+ hooks!)",
        RegexOptions.NonBacktracking|RegexOptions.CultureInvariant);
    internal static string Redact(string text)
    {
        text=Email.Replace(Sensitive.Replace(text,"[已隐藏]"),"[邮箱]");
        foreach(var name in new[]{Environment.UserName,Environment.MachineName})
            if(name.Length>=3)text=text.Replace(name,"[本机]",StringComparison.OrdinalIgnoreCase);
        return text;
    }

    internal static string Create(string root,string report,string settings,string plugins,float[] times,CancellationToken token)
    {
        var folder=Path.Combine(root,"Diagnostics");
        Directory.CreateDirectory(folder);
        var name="SodiumXIV-"+DateTime.Now.ToString("yyyyMMdd-HHmmss",CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N")[..8]+".zip";
        string path=Path.Combine(folder,name),temp=path+".tmp";
        try{
            using(var zip=ZipFile.Open(temp,ZipArchiveMode.Create)){
                void Add(string file,string text){
                    token.ThrowIfCancellationRequested();
                    using var writer=new StreamWriter(zip.CreateEntry(file,CompressionLevel.Fastest).Open(),new UTF8Encoding(false));
                    writer.Write(Redact(text));
                }
                var status=new StringBuilder(report);
                Add("settings.txt",settings);
                Add("plugins.txt",plugins);
                var csv=new StringBuilder("sample,original_frame_ms\n");
                for(int i=0;i<times.Length;i++)
                    csv.AppendLine(FormattableString.Invariant($"{i+1},{times[i]:F4}"));
                Add("frames.csv",csv.ToString());
                void Tail(string source,string entry,int limit,bool filterHost=false){
                    token.ThrowIfCancellationRequested();
                    string content;
                    try{
                        var file=Path.Combine(root,source);
                        if(!File.Exists(file))return;
                        if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)return;
                        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                        long length=stream.Length;
                        int take=(int)Math.Min(length,limit);
                        stream.Position=length-take;
                        var bytes=new byte[take];
                        stream.ReadExactly(bytes);
                        content=Encoding.UTF8.GetString(bytes);
                        if(length>take){
                            int newline=content.IndexOf('\n');
                            content=newline<0?"":content[(newline+1)..];
                            status.AppendLine($"{entry} · 仅读取末尾 {limit/1024} KiB");
                        }
                    }catch(Exception e) when(e is IOException or UnauthorizedAccessException){
                        status.AppendLine($"{entry} · 无法读取 ({e.GetType().Name})");
                        return;
                    }
                    if(filterHost){
                        using var reader=new StringReader(content);
                        var hits=new Queue<string>();
                        while(reader.ReadLine() is {} line){
                            if(line.Length>2048||!HostEvent.IsMatch(line))continue;
                            if(hits.Count==200)hits.Dequeue();
                            hits.Enqueue(line);
                        }
                        if(hits.Count==0)return;
                        content=string.Join(Environment.NewLine,hits);
                    }
                    Add(entry,content);
                }
                Tail("startup.log","startup.log",1024*1024);
                if(Directory.GetParent(root)?.Name.Equals("pluginConfigs",StringComparison.OrdinalIgnoreCase)==true)
                    Tail("../../dalamud.log","dalamud-sodium.log",2*1024*1024,true);
                Tail("SodiumNR/SodiumNR.log","SodiumNR.log",256*1024);
                Tail("DLSSG/SodiumDlssg.log","SodiumDlssg.log",256*1024);
                status.AppendLine("已加载的图形模块");
                try{
                    using var process=Process.GetCurrentProcess();
                    status.AppendLine($"进程私有内存 {process.PrivateMemorySize64/1048576} MiB · 句柄 {process.HandleCount} · 线程 {process.Threads.Count}");
                    foreach(ProcessModule module in process.Modules){
                        var key=module.ModuleName.ToLowerInvariant();
                        if(key is "nvwgf2umx.dll" or "atidxx64.dll" or "amdxx64.dll" or "igd10iumd64.dll" or
                            "nvngx_dlss.dll" or "nvngx_dlssnr.dll" or "nvngx_dlssg.dll" or "sodiumnr.dll" or
                            "sodiumdlssg.dll" or "renodx-dlss5.addon64" or "reshade64.dll" or "dxgi.dll" or
                            "d3d11.dll" or "d3d12.dll" or "sl.interposer.dll" or "sl.dlss_g.dll" or
                            "amd_fidelityfx_framegeneration_dx12.dll" or "libxess.dll" or "libxess_fg.dll" or "libxell.dll")
                            status.AppendLine($"{key} · {module.FileVersionInfo.FileVersion}");
                    }
                }catch(Exception e){status.AppendLine($"模块枚举未完成 ({e.GetType().Name})");}
                Add("report.txt",status.ToString());
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp,path);
            return path;
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
