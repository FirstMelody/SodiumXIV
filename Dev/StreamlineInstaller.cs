using System.IO.Compression;
using System.Security.Cryptography;

namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration
{
    internal readonly StreamlineInstaller Streamline=new(dir);
    internal static IEnumerable<StreamlineInstaller.Asset> StreamlineFiles(bool legacy)
    {
        foreach(var (name,hash) in DlssFiles)yield return new(name,hash);
        if(!legacy){
            yield return new("nvngx_dlssg.dll",OfficialNvngxHash);
            yield break;
        }
        foreach(var (name,hash) in Sm86Files)yield return new(@"sm86\"+name,hash,name);
        yield return new("nvngx_dlssg.dll",Sm86NvngxHash,@"dlssg_sm86\runtime\nvngx_dlssg.dll");
        const string kernel=@"dlssg_sm86\xefg\xefg_kernels.dll";
        yield return new(@"sm86\"+kernel,XefgKernelHash,kernel);
    }
}

internal sealed class StreamlineInstaller(string dir)
{
    internal record Asset(string Name,string Hash,string? ThirdParty=null);
    private const string Official="https://github.com/NVIDIA-RTX/Streamline/releases/download/v2.14.16/streamline-sdk-v2.14.16.zip";
    private const string Legacy="https://github.com/sdli1995/dlssg_for_sm86/releases/download/0.4.3-bugfix2/dlssg-release-0.4.3-bugfix2-x64.zip";
    private static readonly HttpClient Client=new(){Timeout=TimeSpan.FromMinutes(15)};
    internal volatile bool Busy,Checked,Installed,Installing;
    internal bool Compatible {get;private set;}
    internal volatile string Status="待检查";
    internal string Description=>Compatible?"DLSS FG + CUDA XeFG · 第三方兼容包（最多 402 MiB）":"DLSS FG · NVIDIA Streamline 2.14.16（263 MiB）";
    internal static string Folder(string root,bool legacy){
        var path=Path.Combine(root,"DLSSG");
        return !legacy&&(Directory.Exists(Path.Combine(path,"official"))||Directory.Exists(Path.Combine(path,"sm86")))
            ?Path.Combine(path,"official"):path;
    }
    internal void Check(bool legacy){
        if(Busy)return;
        Compatible=legacy;
        Run(false);
    }
    internal void Install()=>Run(true);
    private static bool Valid(string path,string hash){
        if(!File.Exists(path))return false;
        using var file=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file))==hash;
    }
    private void Run(bool install){
        if(Busy)return;
        Busy=true;
        Installing=install;
        Status="正在校验…";
        _=Task.Run(async()=>{
            try{
                var folder=Folder(dir,Compatible);
                var assets=FrameGeneration.StreamlineFiles(Compatible).ToArray();
                var missing=assets.Where(a=>!Valid(Path.Combine(folder,a.Name),a.Hash)).ToArray();
                if(missing.Length!=0){
                    Installed=false;
                    if(!install){Status=$"缺失或校验失败 · {missing[0].Name}";return;}
                    await Repair(folder,missing);
                }
                if(install){
                    foreach(var asset in assets)
                        if(!Valid(Path.Combine(folder,asset.Name),asset.Hash))throw new IOException("安装校验失败 · "+asset.Name);
                }
                Installed=true;
                Status=install?"已校验 · 请完全重启游戏":"已校验";
            }catch(Exception ex){Installed=false;Status="检查或安装失败 · "+ex.Message;}
            finally{Installing=false;Checked=true;Busy=false;}
        });
    }
    private async Task Repair(string folder,Asset[] missing){
        var stage=Path.Combine(dir,".streamline-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try{
            foreach(var group in missing.GroupBy(a=>a.ThirdParty!=null)){
                var zip=Path.Combine(stage,"runtime.zip");
                await Download(group.Key,zip);
                Extract(zip,stage,group);
                File.Delete(zip);
            }
            Commit(folder,stage,missing);
        }finally{
            try{Directory.Delete(stage,true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    private async Task Download(bool thirdParty,string zip){
        string title=thirdParty?"兼容包":"Streamline";
        Status="正在连接 · "+title;
        using var request=new HttpRequestMessage(HttpMethod.Get,thirdParty?Legacy:Official);
        request.Headers.UserAgent.ParseAdd("SodiumXIV-Dalamud-plugin");
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(15));
        var token=timeout.Token;
        using var response=await Client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
        response.EnsureSuccessStatusCode();
        using var input=await response.Content.ReadAsStreamAsync(token);
        using var output=File.Create(zip);
        var buffer=new byte[131072];
        long total=0;
        int mb=0;
        for(int n;(n=await input.ReadAsync(buffer,token))>0;){
            total+=n;
            if(total>320L*1024*1024)throw new IOException("运行库下载大小异常");
            await output.WriteAsync(buffer.AsMemory(0,n),token);
            if(total>>20>mb){mb=(int)(total>>20);Status=$"{title} · 已下载 {mb} MiB";}
        }
        Status="正在校验 · "+title;
    }
    internal static void Extract(string zip,string stage,IEnumerable<Asset> files){
        using var archive=ZipFile.OpenRead(zip);
        foreach(var asset in files){
            string name=asset.ThirdParty?.Replace('\\','/')??"bin/x64/"+asset.Name;
            var entry=archive.GetEntry(name)??throw new IOException("压缩包缺失 · "+name);
            if(entry.Length>128L*1024*1024)throw new IOException("文件大小异常 · "+name);
            string dest=Path.Combine(stage,asset.Name);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest);
            if(!Valid(dest,asset.Hash))throw new IOException("文件校验失败 · "+name);
        }
    }
    internal static void Commit(string folder,string stage,Asset[] files){
        var applied=new Stack<(string Path,string? Backup)>();
        try{
            foreach(var file in files){
                var dest=Path.Combine(folder,file.Name);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                string? backup=null;
                if(File.Exists(dest)){
                    backup=dest+"."+Guid.NewGuid().ToString("N")+".bak";
                    File.Replace(Path.Combine(stage,file.Name),dest,backup);
                }else File.Move(Path.Combine(stage,file.Name),dest);
                applied.Push((dest,backup));
            }
        }catch{
            foreach(var (dest,backup) in applied){
                if(backup!=null)File.Move(backup,dest,true);
                else File.Delete(dest);
            }
            throw;
        }
    }
}
