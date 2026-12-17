using System;
using System.Diagnostics;
using System.IO;

namespace FramePerfect;

// ReShade writes its cached settings during shutdown. Only merge the five
// approved keys into the final file after the initiating process is gone.
internal static class Program
{
    private static int Main(string[] args){
        if(args.Length!=4)return 2;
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
            ReShadeSettings.Apply(args[2],backup);
            File.WriteAllText(log,"已合并 ReShade 配置");
            return 0;
        }catch(Exception e){
            try{File.WriteAllText(log,"配置失败 · "+e.Message);}catch{}
            return 1;
        }
    }
}
