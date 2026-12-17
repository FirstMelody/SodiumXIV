using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace FramePerfect;

// The game thread supplies a snapshot. Only read explicitly named files.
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
    internal static string Redact(string text,bool addonConfig=false)
    {
        text=Sensitive.Replace(text,"[已隐藏]");
        // ReShade uses Name@File.addon64 for disabled add-ons.
        text=addonConfig?Email.Replace(text,m=>m.Value.EndsWith(".addon64",StringComparison.OrdinalIgnoreCase)||
            m.Value.EndsWith(".addon",StringComparison.OrdinalIgnoreCase)?m.Value:"[邮箱]"):Email.Replace(text,"[邮箱]");
        foreach(var name in new[]{Environment.UserName,Environment.MachineName})
            if(name.Length>=3)text=text.Replace(name,"[本机]",StringComparison.OrdinalIgnoreCase);
        return text;
    }

    internal static string Create(string root,string report,string settings,string plugins,float[] times,string timeline,CancellationToken token,string? game=null)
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
                    writer.Write(Redact(text,file.EndsWith(".addons.ini",StringComparison.Ordinal)));
                }
                var status=new StringBuilder(report);
                Add("settings.txt",settings);
                Add("plugins.txt",plugins);
                var csv=new StringBuilder("sample,original_frame_ms\n");
                for(int i=0;i<times.Length;i++)
                    csv.AppendLine(FormattableString.Invariant($"{i+1},{times[i]:F4}"));
                Add("frames.csv",csv.ToString());
                Add("timeline.csv",timeline);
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
                // A restart after a crash can rotate the last session out of startup.log.
                Tail("startup.log.old","startup.previous.log",256*1024);
                if(Directory.GetParent(root)?.Name.Equals("pluginConfigs",StringComparison.OrdinalIgnoreCase)==true)
                    Tail("../../dalamud.log","dalamud-sodium.log",2*1024*1024,true);
                Tail("SodiumNR/SodiumNR.log","SodiumNR.log",256*1024);
                Tail("DLSSG/SodiumDlssg.log","SodiumDlssg.log",256*1024);
                if(!string.IsNullOrEmpty(game))LightDiagnostics.Collect(game,status,Add,token);
                ModuleInventory.SystemInfo(status);
                using var process=Process.GetCurrentProcess();
                Add("modules.txt",ModuleInventory.Read(process,root,status,token));
                Add("report.txt",status.ToString());
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp,path);
            return path;
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
