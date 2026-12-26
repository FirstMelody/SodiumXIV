using System.Diagnostics;
using System.Security.Cryptography;

namespace FramePerfect;

internal sealed class LocalRuntime(string game, string directory)
{
    internal string Target => Path.Combine(game,DllUpdater.DllName);
    internal string Original => Path.Combine(directory,"original","nvngx_dlss.dll");
    internal string Version => DllUpdater.FileVersion(Target);
    internal string Saved => DllUpdater.FileVersion(Original);
    internal static string Hash(string path)
    {
        using var s=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(s));
    }
    internal (string Message,bool Replaced) Swap(string source,string expected,bool upgradeOnly=false,Action<string>? log=null)
    {
        Directory.CreateDirectory(directory);
        using var gate = new FileStream(Path.Combine(directory,"swap.lock"), FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        if (!File.Exists(Target) || File.GetAttributes(Target).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("游戏运行库缺失或是链接，已停止");
        if(upgradeOnly&&!DllUpdater.NeedsUpgrade(Version,expected))return ("当前版本无需更新",false);
        var stage=Target+"."+Guid.NewGuid().ToString("N")+".tmp";
        var prior=Target+"."+Guid.NewGuid().ToString("N")+".bak";
        try
        {
            File.Copy(source,stage);
            DllUpdater.VerifySignature(stage);
            DllUpdater.VerifySignature(Target);
            if (string.IsNullOrEmpty(expected) || DllUpdater.FileVersion(stage)!=expected ||
                FileVersionInfo.GetVersionInfo(stage).FileDescription?.Contains("NVIDIA DLSS -",StringComparison.OrdinalIgnoreCase)!=true)
                throw new InvalidDataException("DLSS 文件版本或类型不匹配");
            var next=Hash(stage);
            var current=Hash(Target);
            if(next==current) return ("当前已安装 "+expected,false);
            Directory.CreateDirectory(Path.GetDirectoryName(Original)!);
            var save=File.Exists(Original)? Path.Combine(directory,Version+"-"+current+".dll") : Original;
            if(!File.Exists(save)) File.Copy(Target,save);
            if(Hash(save)!=current || Hash(Target)!=current) throw new IOException("备份校验失败");
            try
            {
                File.Replace(stage,Target,prior);
            }
            catch(Exception e) when((e is IOException or UnauthorizedAccessException) && File.Exists(stage) && File.Exists(Target) && !File.Exists(prior) && Hash(Target)==current)
            {
                File.Move(Target,prior);
                try { File.Move(stage,Target); }
                catch { File.Move(prior,Target); throw; }
            }
            if(Hash(Target)!=next) throw new IOException("安装后校验失败，备份位于 "+save);
            try { File.Delete(prior); }
            catch(Exception e) when (e is IOException or UnauthorizedAccessException) { log?.Invoke("旧 DLSS 文件未清理 · "+Path.GetFileName(prior)); }
            return ("已安装 "+expected,true);
        }
        finally
        {
            if (!File.Exists(Target) && File.Exists(prior)) File.Move(prior,Target);
            if(File.Exists(stage)) File.Delete(stage);
        }
    }
}


