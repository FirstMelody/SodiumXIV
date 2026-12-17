using System.Security.Cryptography;

namespace FramePerfect;

internal static class NrInstaller
{
    internal enum Variant { Unknown, Native, Fp16 }
    internal const string Model="nvngx_dlssnr.dll", Host="SodiumNR.dll", Marker="standalone.enabled";
    const string Release="https://github.com/FirstMelody/SodiumXIV/releases/download/v0.16.2/";
    internal record Asset(string Name,int Size,string Hash);
    internal static readonly Asset Bridge=new(Host,2200064,"0C5D748FAECF24686533490A8C3E16635CAFA2DB687D3D3D8FC15070CA7E4683");
    internal static readonly Asset Native=new("nvngx_dlssnr-native-310.8.0.dll",165840496,"E16BCF15E16E13F527491CDF7845B2FE6521A738D8F7C9C721866A8496E1FC8E");
    internal static readonly Asset Fp16=new("nvngx_dlssnr-fp16-310.9.16-unsigned.dll",276162560,"CDFA6C1EC784867182164C7836F324F087B5C9F374D0C9FE46F54999FEABF3ED");
    static readonly Asset Notices=new("SodiumNR-Notices.txt",43920,"B9099B925B5A673B79A320887112FCF826339EFB9F43F3A15A01110215352588");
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
    internal static bool Installed(string dir)=>File.Exists(Path.Combine(dir,Marker))&&
        File.Exists(Path.Combine(dir,Host))&&File.Exists(Path.Combine(dir,Model));

    static async Task Download(HttpClient http,Asset asset,string file,Action<string> progress,CancellationToken ct){
        progress("正在连接 GitHub · "+asset.Name);
        using var response=await http.GetAsync(Release+asset.Name,HttpCompletionOption.ResponseHeadersRead,ct);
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

    internal static async Task Install(HttpClient http,string root,string game,Variant variant,bool acceptUnsigned,
        Action<string> progress,Action<string> verifyNvidia,CancellationToken ct){
        var model=variant switch{
            Variant.Native=>Native,
            Variant.Fp16 when acceptUnsigned=>Fp16,
            Variant.Fp16=>throw new InvalidOperationException("须确认使用未签名 FP16 版"),
            _=>throw new InvalidOperationException("无法选择合适的 NR 版本")
        };
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(root);
        using var guard=new FileStream(Path.Combine(root,".install.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
        progress("正在校验本地 NR 文件…");
        string stage=Directory.CreateDirectory(Path.Combine(root,"install-"+Guid.NewGuid().ToString("N"))).FullName;
        try{
            if(variant==Variant.Fp16&&!File.Exists(Path.Combine(root,"directions.bin")))
                ImportDirections(game,stage);
            var files=new[]{(Host,Bridge),(Model,model),(Notices.Name,Notices)};
            foreach(var (name,asset) in files){
                ct.ThrowIfCancellationRequested();
                string dest=Path.Combine(root,name),temp=Path.Combine(stage,name);
                if(File.Exists(dest)){
                    if(!Valid(dest,asset))throw new IOException($"已有不同版本的 {name}，已保留。请退出游戏并备份移走该文件后重试。");
                    continue;
                }
                var downloads=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
                var local=new[]{game,downloads,root}.SelectMany(dir=>new[]{Path.Combine(dir,name),Path.Combine(dir,asset.Name)})
                    .Distinct(StringComparer.OrdinalIgnoreCase).FirstOrDefault(path=>File.Exists(path)&&new FileInfo(path).LinkTarget==null&&Valid(path,asset));
                if(local!=null){
                    progress("复用本地 "+name);
                    File.Copy(local,temp);
                    if(!Valid(temp,asset))throw new IOException("本地推理库复制校验失败");
                }else await Download(http,asset,temp,progress,ct);
            }
            var staged=Path.Combine(stage,Model);
            if(variant==Variant.Native)verifyNvidia(File.Exists(staged)?staged:Path.Combine(root,Model));
            File.WriteAllText(Path.Combine(stage,"SodiumNR.ini"),Defaults);
            File.WriteAllText(Path.Combine(stage,Marker),"1");
            ct.ThrowIfCancellationRequested();
            // Publish only verified files. Never overwrite an existing profile or a running DLL.
            foreach(var name in new[]{"SodiumNR.ini","directions.bin",Notices.Name,Host,Model,Marker}){
                string from=Path.Combine(stage,name),to=Path.Combine(root,name);
                if(!File.Exists(from))continue;
                if((name is "SodiumNR.ini" or Marker)&&File.Exists(to))continue;
                File.Move(from,to);
            }
        }finally{Directory.Delete(stage,true);}
    }
}
