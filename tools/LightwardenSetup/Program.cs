using System;
using System.Diagnostics;
using System.IO;

namespace FramePerfect;

// ReShade writes its cached settings during shutdown. Only merge the five
// approved keys into the final file after the initiating process is gone.
internal static class Program
{
    private static int Main(string[] args){
        if(args.Length!=4&&args.Length!=6)return 2;
        var backup=args[3];
        var log=Path.Combine(backup,"setup.log");
        try{
            using var guard=new FileStream(Path.Combine(Directory.GetParent(backup).FullName,"pending.lock"),
                FileMode.OpenOrCreate,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
            using(var game=Process.GetProcessById(int.Parse(args[0]))){
                if(game.StartTime.ToUniversalTime().Ticks!=long.Parse(args[1]))return 3;
                Directory.CreateDirectory(backup);
                File.WriteAllText(log,"等待退出");
                Console.Out.WriteLine("ready");
                Console.Out.Flush();
                game.WaitForExit();
            }
            if(!File.Exists(Path.Combine(args[2],"Lightwarden.addon64")))throw new IOException("未找到 Lightwarden 附加组件");
            if(args.Length==6){
                var target=Path.Combine(args[2],"SodiumLightControl.addon64");
                var source=Path.Combine(backup,"controller.new");
                var temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
                string Hash(string path){
                    using var hash=System.Security.Cryptography.SHA256.Create();
                    using var file=File.OpenRead(path);
                    return BitConverter.ToString(hash.ComputeHash(file)).Replace("-","");
                }
                try{
                    File.Copy(source,temp);
                    if(Hash(target)!=args[4]||Hash(temp)!=args[5]||(File.GetAttributes(target)&FileAttributes.ReparsePoint)!=0)
                        throw new IOException("控制组件已更改");
                    File.Copy(target,Path.Combine(backup,"controller.old"));
                    File.Replace(temp,target,null);
                }finally{if(File.Exists(temp))File.Delete(temp);}
                File.WriteAllText(log,"控制组件已更新");
                return 0;
            }
            ReShadeSettings.Apply(args[2],backup);
            File.WriteAllText(log,"已合并 ReShade 配置");
            return 0;
        }catch(Exception e){
            try{File.WriteAllText(log,"配置失败 · "+e.Message);}catch{}
            return 1;
        }
    }
}
