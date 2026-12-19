using System;
using System.Diagnostics;
using System.IO;

namespace FramePerfect;

// ReShade flushes its cached settings on shutdown. Re-read the final INI.
internal static class Program
{
    private static int Main(string[] args){
        if(args.Length!=4&&args.Length!=5&&args.Length!=6)return 2;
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
            var backups=Directory.GetParent(backup).FullName;
            using var mutation=new FileStream(Path.Combine(Directory.GetParent(backups).FullName,"lightwarden.lock"),
                FileMode.OpenOrCreate,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
            var inventory=new LightInventory(args[2],backups);
            if(args.Length==5){
                if(args[4].StartsWith(LightUpgrade.Prefix,StringComparison.Ordinal)){
                    try{LightUpgrade.Apply(args[2],backup,args[4]);}
                    finally{LightUpgrade.CleanStage(backup);}
                    File.WriteAllText(log,"Lightwarden 组件已更新");
                    return 0;
                }
                string result;
                switch(args[4]){
                    case "remove":result=inventory.Remove(backup);break;
                    case "pause":inventory.ToggleReno(true);result="RenoDX 已停用";break;
                    case "resume":inventory.ToggleReno(false);result="RenoDX 已恢复";break;
                    case "sodium":
                    case "settings":
                        ReShadeSettings.Apply(args[2],backup,args[4]=="sodium",args[4]=="settings");
                        result="已修复光照配置";
                        break;
                    default:throw new IOException("未知操作");
                }
                File.WriteAllText(log,result);
                return 0;
            }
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
                    try{inventory.UpdatedControl(args[4],args[5]);}
                    catch{File.Copy(Path.Combine(backup,"controller.old"),target,true);throw;}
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
