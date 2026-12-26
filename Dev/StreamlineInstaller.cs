using System.IO.Compression;
using System.Security.Cryptography;

namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration
{
    internal readonly StreamlineInstaller Streamline=new(dir);
    internal readonly StreamlineInstaller OptionalFg=new(Path.Combine(dir,"Compatibility")){CacheRoot=dir};
    internal bool HasOptionalFg=>AdapterReady&&Rtx&&ModernGpu(AdapterName)&&!IsAdaGaming(AdapterName);
    internal StreamlineInstaller Installer(bool cuda)=>ModernGpu(AdapterName)&&
        WantsCompat(cuda?OutputMode.CudaFlip:OutputMode.DlssFlip)?OptionalFg:Streamline;
    internal StreamlineInstaller PrimaryFg=>Installer(false);
    internal void CheckStreamline(){
        if(!AdapterReady||!Rtx)return;
        PrimaryFg.Check(WantsCompat(OutputMode.DlssFlip));
        if(HasOptionalFg)OptionalFg.Check(true);
    }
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
    internal record Asset(string Name,string Hash,string? ThirdParty=null){
        internal string Entry=>ThirdParty?.Replace('\\','/')??"bin/x64/"+Name;
    }
    private const string Official="https://github.com/NVIDIA-RTX/Streamline/releases/download/v2.14.16/streamline-sdk-v2.14.16.zip";
    private const string Legacy="https://github.com/sdli1995/dlssg_for_sm86/releases/download/0.4.3-bugfix2/dlssg-release-0.4.3-bugfix2-x64.zip";
    internal string? CacheRoot { get; init; }
    private static readonly HttpClient Client=new(){Timeout=TimeSpan.FromMinutes(15)};
    internal volatile bool Busy,Checked,Installed,Installing,CudaInstalled;
    internal bool Ready(bool cuda)=>cuda?CudaInstalled:Installed;
    internal bool Compatible {get;private set;}
    internal volatile string Status="待检查";
    internal string Description=>Installed?(Compatible?"DLSSG · 兼容包":"DLSSG · NVIDIA Streamline"):Compatible?"DLSSG · 兼容包（按需约 11 MiB）":"DLSSG · NVIDIA Streamline（按需约 5 MiB）";
    internal string CudaDescription=>CudaInstalled?"XeFG · CUDA":Installed?"XeFG · 补装 CUDA 内核（约 17 MiB）":"XeFG · CUDA 兼容包（按需约 28 MiB）";
    internal static string Folder(string root,bool legacy){
        var path=Path.Combine(root,"DLSSG");
        return !legacy&&(Directory.Exists(Path.Combine(path,"official"))||Directory.Exists(Path.Combine(path,"sm86")))
            ?Path.Combine(path,"official"):path;
    }
    internal string DirectoryFor(bool compatible)=>Folder(dir,compatible);
    internal void Check(bool legacy){
        if(Busy)return;
        Compatible=legacy;
        Run(false);
    }
    internal void Install()=>Run(true);
    internal void InstallCuda()=>Run(true,true);
    private static bool Valid(string path,string hash){
        if(!File.Exists(path))return false;
        using var file=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file))==hash;
    }
    private void Run(bool install,bool cuda=false){
        if(Busy)return;
        Busy=true;
        Installing=install;
        Status="正在校验…";
        _=Task.Run(async()=>{
            try{
                var folder=Folder(dir,Compatible);
                var assets=FrameGeneration.StreamlineFiles(Compatible).ToArray();
                var missing=assets.Where(a=>!Valid(Path.Combine(folder,a.Name),a.Hash)).ToArray();
                bool Kernel(Asset a)=>a.Entry.EndsWith("/xefg_kernels.dll",StringComparison.Ordinal);
                Installed=!missing.Any(a=>!Kernel(a));
                CudaInstalled=Compatible&&missing.Length==0;
                var required=missing.Where(a=>cuda||!Kernel(a)).ToArray();
                if(required.Length!=0){
                    if(!install){
                        Status=assets.Any(a=>File.Exists(Path.Combine(folder,a.Name)))?"需要修复":"未安装";
                        return;
                    }
                    await Repair(folder,required);
                    foreach(var asset in required)
                        if(!Valid(Path.Combine(folder,asset.Name),asset.Hash))throw new IOException("安装校验失败 · "+asset.Name);
                    Installed=true;
                    CudaInstalled=Compatible&&(cuda||!missing.Any(Kernel));
                }
                Status=install?"已校验 · 请重启游戏":"已校验";
            }catch(Exception ex){
                if(!cuda)Installed=false;
                CudaInstalled=false;
                Status="检查或安装失败 · "+ex.Message;
            }
            finally{Installing=false;Checked=true;Busy=false;}
        });
    }
    // Search only known layouts. Matching base names do not guarantee that
    // NVIDIA and compatibility payloads are interchangeable.
    internal static Asset[] StageCached(string root,string stage,Asset[] missing){
        var primary=Path.Combine(root,"DLSSG");
        string[] folders=[primary,Path.Combine(primary,"official"),Path.Combine(root,"Compatibility","DLSSG")];
        var download=new List<Asset>();
        foreach(var asset in missing){
            string[] names=Path.GetFileName(asset.Name)=="nvngx_dlssg.dll"
                ?[@"sm86\dlssg_sm86\runtime\nvngx_dlssg.dll","nvngx_dlssg.dll"]:[asset.Name];
            var source=folders.SelectMany(dir=>names.Select(name=>Path.Combine(dir,name)))
                .FirstOrDefault(file=>Valid(file,asset.Hash));
            if(source==null){download.Add(asset);continue;}
            var dest=Path.Combine(stage,asset.Name);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(source,dest);
            if(!Valid(dest,asset.Hash))throw new IOException("本地缓存校验失败 · "+asset.Name);
        }
        return download.ToArray();
    }

    private async Task Repair(string folder,Asset[] missing){
        var stage=Path.Combine(dir,".streamline-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try{
            var download=StageCached(CacheRoot??dir,stage,missing);
            foreach(var group in download.GroupBy(a=>a.ThirdParty!=null)){
                using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(15));
                var assets=group.ToArray();
                if(await RuntimeSlices.Fetch(Client,group.Key?Legacy:Official,group.Key,stage,assets,
                    message=>Status=message,timeout.Token))continue;
                // Some mirrors ignore ranges. Discard partial staging files only.
                foreach(var asset in assets)File.Delete(Path.Combine(stage,asset.Name));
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
        Status="不支持分段下载，改用完整包 · "+title;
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
            string name=asset.Entry;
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
        foreach(var (_,backup) in applied){
            if(backup==null)continue;
            try{File.Delete(backup);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
}
