using System.IO.Compression;
using System.Security.Cryptography;

namespace FramePerfect;

internal static class NrInstaller
{
    internal enum Variant { Unknown, Native, Fp16 }
    internal const string Model="nvngx_dlssnr.dll", Host="SodiumNR.dll", Marker="standalone.enabled";
    internal record Asset(string Name,int Size,string Hash,string Version,string Url);
    internal sealed record Pack(Asset Bridge,Asset Native,Asset NativeArchive,Asset Fp16,Asset Notices);
    internal static Asset Native=>RuntimeCatalog.Bundled.Nr.Native;
    internal static Asset NativeArchive=>RuntimeCatalog.Bundled.Nr.NativeArchive;
    internal static Asset Fp16=>RuntimeCatalog.Bundled.Nr.Fp16;
    internal static readonly Asset Shipped=new(Host,2271232,"8FA275F18DE48B7384981679C5173BC9AB8F469E0E41DF53717944F99B950BB1","0.17.1","");
    internal static readonly Asset LegacyBridge=new(Host,2200064,"0C5D748FAECF24686533490A8C3E16635CAFA2DB687D3D3D8FC15070CA7E4683","0.16.2","");
    static readonly Asset LegacyNative=new("nvngx_dlssnr-native-310.8.0.dll",165840496,"E16BCF15E16E13F527491CDF7845B2FE6521A738D8F7C9C721866A8496E1FC8E","310.8.0","");
    const string Defaults="""
        [SodiumNR]
        ConfigVersion=7
        DX11Source=native
        NeuralUplift=0
        NRHookPoint=1
        NRFollowInputRes=1
        NRResolutionScale=1
        NRRenderPasses=1
        NRUpscaledPasses=0
        NRPresentPasses=0
        NRPasses=1
        NRCostMeter=1
        NRRuntimePath=nvngx_dlssnr.dll
        """;

    internal static Variant Select(string adapter){
        int i=adapter.IndexOf("GeForce RTX ",StringComparison.OrdinalIgnoreCase);
        if(i<0)return Variant.Unknown;
        var model=adapter.AsSpan(i+12);
        if(model.Length<4||model[..4].ContainsAnyExceptInRange('0','9')||
            (model.Length>4&&char.IsAsciiDigit(model[4])))return Variant.Unknown;
        return model[..2] switch{"50"=>Variant.Native,"40" or "30" or "20"=>Variant.Fp16,_=>Variant.Unknown};
    }
    internal enum State { Missing, Checking, Ready, Local, Repair, Error, NativeUpgrade, Newer, Update }
    internal readonly record struct Inspection(State State,string Message,Variant ModelType=Variant.Unknown,string BridgeVersion="",string ModelVersion=""){
        internal bool Loadable=>State is State.Ready or State.Local;
    }
    internal readonly record struct Stamp(long Size,long Modified){
        internal static Stamp Read(string path){
            var file=new FileInfo(path);
            return file.Exists?new(file.Length,file.LastWriteTimeUtc.Ticks):new(-1,0);
        }
    }
    internal readonly record struct Files(Stamp MarkerFile,Stamp BridgeFile,Stamp ModelFile){
        internal bool Empty=>MarkerFile.Size<0&&BridgeFile.Size<0&&ModelFile.Size<0;
        internal static Files Read(string dir)=>new(Stamp.Read(Path.Combine(dir,Marker)),
            Stamp.Read(Path.Combine(dir,Host)),Stamp.Read(Path.Combine(dir,Model)));
    }
    internal static bool MarkerValid(string file)=>new FileInfo(file).Length is >0 and <=16&&File.ReadAllText(file).Trim()=="1";
    // Hash the large model only on the background worker, once per file change.
    // StageSodiumNR.ps1 also supports a locally compiled development bridge.
    internal static Inspection Inspect(string dir,bool development=false,Pack? catalog=null,bool migrate=false){
        var pack=catalog??RuntimeCatalog.Bundled.Nr;
        try{
            var files=Files.Read(dir);
            if(files.Empty)return new(State.Missing,"未安装");
            string host=Path.Combine(dir,Host),model=Path.Combine(dir,Model);
            string? hv=files.BridgeFile.Size>0?RuntimeCatalog.FileNumber(host,"SodiumNR"):null;
            string? mv=files.ModelFile.Size>0?RuntimeCatalog.FileNumber(model,"NVIDIA DLSSNR"):null;
            // A higher file version vetoes replacement. Only a trusted digest
            // below can grant load permission to an unsigned file.
            var modelTarget=ModelTarget(model,mv,pack);
            if(RuntimeCatalog.Newer(hv,pack.Bridge.Version)||RuntimeCatalog.Newer(mv,modelTarget))
                return new(State.Newer,"保留本地新版",Variant.Unknown,hv??"",mv??"");
            if(files.MarkerFile.Size<=0||!MarkerValid(Path.Combine(dir,Marker)))
                return new(State.Repair,"独立版启用标记缺失或无效");
            if(files.BridgeFile.Size<=0)return new(State.Repair,Host+" 缺失或为空");
            if(files.ModelFile.Size<=0)return new(State.Repair,Model+" 缺失或为空");
            bool legacy=Valid(host,LegacyBridge);
            bool local=!legacy&&!Valid(host,pack.Bridge)&&!Valid(host,Shipped);
            if(local&&(!development||files.BridgeFile.Size==pack.Bridge.Size||!IsLocalBridge(host))){
                if(RuntimeCatalog.Older(hv,pack.Bridge.Version))
                    return new(State.Update,"桥接库可升级至 "+pack.Bridge.Version,Variant.Unknown,hv!,mv??"");
                return new(State.Repair,Host+" 已损坏或与发布版本不同");
            }
            bool legacyModel=Valid(model,LegacyNative);
            var variant=legacyModel||Valid(model,pack.Native)?Variant.Native:Valid(model,pack.Fp16)?Variant.Fp16:Variant.Unknown;
            if(variant==Variant.Unknown){
                if(RuntimeCatalog.Older(mv,modelTarget))
                    return new(State.Update,"模型可更新",Variant.Unknown,hv??"",mv!);
                return new(State.Repair,Model+" 大小或 SHA-256 不匹配");
            }
            if(legacy&&migrate){
                UpgradeLegacy(dir,host);
                hv=Shipped.Version;
                legacy=false;
            }
            if(legacy||!local&&RuntimeCatalog.Older(hv,pack.Bridge.Version))
                return new(State.Update,"桥接库可升级至 "+pack.Bridge.Version,variant,hv??LegacyBridge.Version,mv??"");
            if(legacyModel)
                return new(State.NativeUpgrade,$"已校验 NVIDIA 原版 310.8.0，可升级至 {pack.Native.Version}",Variant.Native,hv??"","310.8.0");
            return new(local?State.Local:State.Ready,local?"本地开发桥 · 模型已校验":"已校验",variant,hv??"开发版",mv??"");
        }catch(Exception e){return new(State.Error,"校验失败 · "+e.Message);}
    }
    // The two model streams may advance independently. The PE certificate
    // table only selects a comparison baseline. It does not establish trust.
    private static string ModelTarget(string path,string? version,Pack pack){
        if(version==null||pack.Native.Version==pack.Fp16.Version)return pack.Native.Version;
        try{
            using var file=File.OpenRead(path);
            using var pe=new System.Reflection.PortableExecutable.PEReader(file);
            return pe.PEHeaders.PEHeader?.CertificateTableDirectory.Size>0?pack.Native.Version:pack.Fp16.Version;
        }catch(BadImageFormatException){return pack.Native.Version;}
    }

    private static void Extract(string file,Asset asset){
        using var source=typeof(NrInstaller).Assembly.GetManifestResourceStream(asset.Name)??throw new IOException("缺少内置 "+asset.Name);
        using(var dest=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))source.CopyTo(dest);
        if(!Valid(file,asset))throw new InvalidDataException(asset.Name+" 内置文件校验失败");
    }
    // The v0.16.2 bridge only writes preferences on Stop. Migrate that exact
    // build before it can load, with no network request or model/INI changes.
    static void UpgradeLegacy(string dir,string file){
        using var guard=new FileStream(Path.Combine(dir,".install.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
        var tmp=Path.Combine(dir,Guid.NewGuid().ToString("N")+".tmp");
        try{
            Extract(tmp,Shipped);
            if(new FileInfo(file).LinkTarget!=null||!Valid(file,LegacyBridge))throw new IOException("NR 桥接库已变化，请重新校验");
            var backup=Directory.CreateDirectory(Path.Combine(dir,"backup-"+Guid.NewGuid().ToString("N"))).FullName;
            File.Replace(tmp,file,Path.Combine(backup,Host));
        }finally{File.Delete(tmp);}
    }
    private static bool IsLocalBridge(string file){
        try{
            using var stream=File.OpenRead(file);
            using var pe=new System.Reflection.PortableExecutable.PEReader(stream);
            return pe.PEHeaders.IsDll&&pe.PEHeaders.CoffHeader.Machine==System.Reflection.PortableExecutable.Machine.Amd64;
        }catch(BadImageFormatException){return false;}
    }
    internal static bool Installed(string dir)=>Inspect(dir).Loadable;

    static async Task Download(HttpClient http,Asset asset,string file,Action<string> progress,CancellationToken ct){
        progress("正在连接 GitHub · "+asset.Name);
        using var response=await http.GetAsync(asset.Url,HttpCompletionOption.ResponseHeadersRead,ct);
        response.EnsureSuccessStatusCode();
        if(response.Content.Headers.ContentLength is long size&&size!=asset.Size)throw new InvalidDataException("下载长度不符 · "+asset.Name);
        using var input=await response.Content.ReadAsStreamAsync(ct);
        using var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[131072];
        int total=0,last=-1;
        while(true){
            int n=await input.ReadAsync(buffer,ct);
            if(n==0)break;
            total+=n;
            if(total>asset.Size)throw new InvalidDataException("下载超出预期大小 · "+asset.Name);
            hash.AppendData(buffer,0,n);
            output.Write(buffer,0,n);
            int percent=(int)(100L*total/asset.Size);
            if(percent!=last){progress($"下载 {asset.Name} · {percent}%");last=percent;}
        }
        if(total!=asset.Size||Convert.ToHexString(hash.GetHashAndReset())!=asset.Hash)
            throw new InvalidDataException("文件不完整或 SHA-256 不匹配 · "+asset.Name);
    }

    static async Task DownloadNative(HttpClient http,Pack pack,string file,Action<string> progress,CancellationToken ct){
        string archive=file+".zip";
        await Download(http,pack.NativeArchive,archive,progress,ct);
        progress($"正在解压并校验 NVIDIA 原版 {pack.Native.Version}…");
        using var zip=ZipFile.OpenRead(archive);
        var entry=zip.GetEntry(Model);
        if(entry==null||entry.Length!=pack.Native.Size)throw new InvalidDataException("NR 原版压缩包内容不符");
        using(var input=entry.Open())
        using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            await input.CopyToAsync(output,ct);
        if(!Valid(file,pack.Native))throw new InvalidDataException("NR 原版 SHA-256 不匹配");
    }

    static bool Valid(string path,Asset asset){
        using var stream=File.OpenRead(path);
        return stream.Length==asset.Size&&Convert.ToHexString(SHA256.HashData(stream))==asset.Hash;
    }

    // Match StageSodiumNR.ps1 when migrating from a local RenoDX install.
    // These three optional calibration axes are not part of either NR runtime.
    static void ImportDirections(string game,string stage){
        foreach(var name in new[]{"renodx-dlss5.addon64.sodium-disabled","renodx-dlss5.addon64"}){
            string file=Path.Combine(game,name);
            if(!File.Exists(file)||new FileInfo(file).Length!=7991808)continue;
            using var addon=File.OpenRead(file);
            if(Convert.ToHexString(SHA256.HashData(addon))!="79871879324053D49931A9F8C1865FCB83E8146DF4A56B146D7A8A14CC7E70FE")continue;
            byte[] axes=new byte[384];
            for(int i=0;i<32;i++){
                addon.Position=5131108+32*i;
                addon.ReadExactly(axes,i*12,12);
            }
            File.WriteAllBytes(Path.Combine(stage,"directions.bin"),axes);
            return;
        }
    }

    internal static async Task<bool> Install(HttpClient http,string root,string game,Variant variant,bool acceptUnsigned,
        Action<string> progress,Action<string> verifyNvidia,CancellationToken ct,bool repair=false,Pack? catalog=null){
        var pack=catalog??RuntimeCatalog.Bundled.Nr;
        var model=variant switch{
            Variant.Native=>pack.Native,
            Variant.Fp16 when acceptUnsigned=>pack.Fp16,
            Variant.Fp16=>throw new InvalidOperationException("须确认使用未签名 FP16 版"),
            _=>throw new InvalidOperationException("无法选择合适的 NR 版本")
        };
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(root);
        using var guard=new FileStream(Path.Combine(root,".install.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
        progress("正在校验本地 NR 文件…");
        var original=Files.Read(root);
        var bridgePath=Path.Combine(root,Host);
        var modelPath=Path.Combine(root,Model);
        string? mv=original.ModelFile.Size>0?RuntimeCatalog.FileNumber(modelPath,"NVIDIA DLSSNR"):null;
        if(original.BridgeFile.Size>0&&RuntimeCatalog.Newer(RuntimeCatalog.FileNumber(bridgePath,"SodiumNR"),pack.Bridge.Version)||
           RuntimeCatalog.Newer(mv,model.Version)||RuntimeCatalog.Newer(mv,ModelTarget(modelPath,mv,pack)))return false;
        string stage=Directory.CreateDirectory(Path.Combine(root,"install-"+Guid.NewGuid().ToString("N"))).FullName;
        try{
            if(variant==Variant.Fp16&&!File.Exists(Path.Combine(root,"directions.bin")))
                ImportDirections(game,stage);
            var files=new[]{(Host,pack.Bridge),(Model,model),(pack.Notices.Name,pack.Notices)};
            foreach(var (name,asset) in files){
                ct.ThrowIfCancellationRequested();
                string dest=Path.Combine(root,name),temp=Path.Combine(stage,name);
                if(File.Exists(dest)){
                    if(Valid(dest,asset))continue;
                    if(!repair)throw new IOException($"已有不同版本的 {name}，已保留。请使用备份并修复。");
                }
                if((name==Host&&asset.Hash==Shipped.Hash)||
                   (name==pack.Notices.Name&&asset.Hash=="B9099B925B5A673B79A320887112FCF826339EFB9F43F3A15A01110215352588")){
                    Extract(temp,asset);
                    continue;
                }
                var downloads=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
                var local=new[]{game,downloads,root}.SelectMany(dir=>new[]{Path.Combine(dir,name),Path.Combine(dir,asset.Name)})
                    .Distinct(StringComparer.OrdinalIgnoreCase).FirstOrDefault(path=>File.Exists(path)&&new FileInfo(path).LinkTarget==null&&Valid(path,asset));
                if(local!=null){
                    progress("复用本地 "+name);
                    File.Copy(local,temp);
                    if(!Valid(temp,asset))throw new IOException("本地推理库复制校验失败");
                }else if(asset==pack.Native)await DownloadNative(http,pack,temp,progress,ct);
                else await Download(http,asset,temp,progress,ct);
            }
            var staged=Path.Combine(stage,Model);
            if(variant==Variant.Native)verifyNvidia(File.Exists(staged)?staged:Path.Combine(root,Model));
            File.WriteAllText(Path.Combine(stage,"SodiumNR.ini"),Defaults);
            string marker=Path.Combine(root,Marker);
            if(!File.Exists(marker)||!MarkerValid(marker))File.WriteAllText(Path.Combine(stage,Marker),"1");
            ct.ThrowIfCancellationRequested();
            if(Files.Read(root)!=original)throw new IOException("NR 文件在安装期间已变化，已保留本地版本");
            Publish(stage,root,repair);
            return true;
        }finally{Directory.Delete(stage,true);}
    }

    // Backups live outside the temporary directory. A locked file or a failed
    // rename must not leave a partially updated pair of binaries.
    private static void Publish(string stage,string root,bool repair){
        var changes=new Stack<(string File,string? Backup)>();
        string backup=Path.Combine(root,"backup-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]);
        try{
            foreach(string name in new[]{"SodiumNR.ini","directions.bin","SodiumNR-Notices.txt",Host,Model,Marker}){
                string from=Path.Combine(stage,name),to=Path.Combine(root,name);
                if(!File.Exists(from))continue;
                string? saved=null;
                if(File.Exists(to)){
                    if(name is "SodiumNR.ini" or "directions.bin")continue;
                    if(!repair||new FileInfo(to).LinkTarget!=null)throw new IOException("已保留现有文件 · "+name);
                    Directory.CreateDirectory(backup);
                    saved=Path.Combine(backup,name);
                    File.Replace(from,to,saved);
                }else File.Move(from,to);
                changes.Push((to,saved));
            }
        }catch{
            while(changes.TryPop(out var change)){
                if(change.Backup==null)File.Delete(change.File);
                else File.Replace(change.Backup,change.File,null);
            }
            throw;
        }
    }
}
