using System.Text;
using System.Text.RegularExpressions;

namespace FramePerfect;

internal static class LightDiagnostics
{
    const int Window=256*1024;
    // ReShade puts the loader error after the quoted path. Retain the
    // filename and error before general path redaction drops the line tail.
    static readonly Regex AddonPath=new(
        @"(?i)'(?:[a-z]:[\\/]|\\\\)[^'\r\n]*[\\/]([^\\/'\r\n]+\.addon(?:64)?)'",
        RegexOptions.NonBacktracking);

    internal static void Collect(string game,StringBuilder report,Action<string,string> add,CancellationToken token){
        report.AppendLine("光照宿主 · 游戏目录");
        var proxies=new[]{"dxgi.dll","d3d11.dll","ReShade64.dll","GShade64.dll","dinput8.dll","d3d9.dll","SodiumLightApi.dll"}
            .Where(name=>File.Exists(Path.Combine(game,name))).ToArray();
        report.AppendLine("宿主或代理候选 · "+(proxies.Length==0?"未找到":string.Join("、",proxies)));
        if(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RESHADE_BASE_PATH_OVERRIDE")))
            report.AppendLine("已设置 RESHADE_BASE_PATH_OVERRIDE · 日志位置可能不同");
        foreach(string host in new[]{"ReShade","SodiumLight"}){
            Capture(host,true);
            Capture(host,false);
        }

        void Capture(string host,bool log){
            token.ThrowIfCancellationRequested();
            string name=host+(log?".log":".ini");
            string file=Path.Combine(game,name);
            string content,summary;
            try{
                if((File.GetAttributes(file)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0){
                    report.AppendLine(name+" · 跳过链接或目录");
                    return;
                }
                using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                long length=stream.Length;
                summary=$"{name} · {length} 字节 · 修改 {File.GetLastWriteTimeUtc(file):O}";
                if(length==0){report.AppendLine(summary+" · 空文件");return;}
                if(!log&&length>2*Window){report.AppendLine(summary+" · 配置过大，已跳过");return;}
                string Read(int count){
                    var bytes=new byte[count];
                    stream.ReadExactly(bytes);
                    return Encoding.UTF8.GetString(bytes);
                }
                if(length>2*Window){
                    var first=Read(Window);
                    stream.Position=length-Window;
                    var last=Read(Window);
                    // Drop partial lines at both cuts, including partial paths or credentials.
                    int cut=last.IndexOf('\n');
                    content=first[..(first.LastIndexOf('\n')+1)]+"[中间内容已省略]\n"+(cut<0?"":last[(cut+1)..]);
                    summary+=" · 仅取首尾各 256 KiB";
                }else content=Read((int)length);
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException){
                report.AppendLine(name+(e is FileNotFoundException or DirectoryNotFoundException?" · 未找到":$" · 无法读取 ({e.GetType().Name})"));
                return;
            }
            if(log)add(name,AddonPath.Replace(content,"'[目录]/$1'"));
            else{
                var excerpt=new StringBuilder();
                bool active=false;
                using var lines=new StringReader(content);
                while(lines.ReadLine() is {} raw){
                    var line=raw.TrimStart('\uFEFF').Trim();
                    if(line.StartsWith('[')){
                        active=line=="[ADDON]";
                        if(active)excerpt.AppendLine(line);
                    }
                    if(!active)continue;
                    int eq=line.IndexOf('=');
                    if(eq<0)continue;
                    switch(line[..eq].Trim()){
                        case "DisabledAddons":excerpt.AppendLine(line);break;
                        case "AddonPath":
                            var path=line[(eq+1)..].Trim();
                            excerpt.AppendLine("AddonPath="+(path is "" or "." or ".\\" or "./"?path:"[自定义目录]"));
                            break;
                    }
                }
                if(excerpt.Length==0)summary+=" · 无 [ADDON] 节";
                else add(host+".addons.ini",excerpt.ToString());
            }
            report.AppendLine(summary);
        }
    }
}
