using System.Security.Cryptography;

namespace FramePerfect;

internal static class NativeAssets
{
    // A development directory may still contain large files from older builds.
    // Only deploy plugin-owned bridges, writing each pointer last.
    internal static void Ensure(string configDir,string pluginDir,Action<string> log){
        foreach(var folder in new[]{"Streamline","FSR","XeSS"}){
            var source=Path.Combine(pluginDir,folder);
            var target=Path.Combine(configDir,folder);
            var shipped=Path.Combine(source,"bridge.sha256");
            if(!File.Exists(shipped))continue;
            try{
                var hash=File.ReadAllText(shipped).Trim();
                if(hash.Length!=64||!hash.All(Uri.IsHexDigit))throw new InvalidDataException("桥接清单无效");
                Directory.CreateDirectory(target);
                var native=Path.Combine(target,hash+".dll");
                var pointer=Path.Combine(target,"bridge.sha256");
                if(!File.Exists(native)||Digest(native)!=hash){
                    var from=Path.Combine(source,hash+".dll");
                    if(Digest(from)!=hash)throw new InvalidDataException("桥接校验失败");
                    Replace(from,native);
                }
                if(File.Exists(pointer)&&File.ReadAllText(pointer).Trim()==hash)continue;
                Replace(shipped,pointer);
                log($"已部署 {folder} 桥接文件");
            }catch(Exception e){log($"{folder} 桥接文件部署失败 · {e.Message}");}
        }
        try{
            var source=Path.Combine(pluginDir,"DLSSG","SodiumDlssg.dll");
            if(File.Exists(source)){
                var target=Path.Combine(configDir,"DLSSG");
                Directory.CreateDirectory(target);
                var file=Path.Combine(target,"SodiumDlssg.dll");
                if(!File.Exists(file)||Digest(file)!=Digest(source))Replace(source,file);
            }
        }catch(Exception e){log($"DLSSG 原生后端部署失败 · {e.Message}");}
    }
    private static string Digest(string file){
        using var stream=File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
    private static void Replace(string source,string destination){
        string temp=destination+Guid.NewGuid().ToString("N")+".tmp";
        try{File.Copy(source,temp);File.Move(temp,destination,true);}
        finally{File.Delete(temp);}
    }
}
