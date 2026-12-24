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
        bool controller=args.Length==6;
        var log=Path.Combine(backup,controller?"controller.log":"setup.log");
        try{
            int pid=int.Parse(args[0]);
            var backups=Directory.GetParent(backup).FullName;
            var pending=Path.Combine(backups,"pending.lock");
            FileStream Lock(string path){
                LightInventory.Safe(path);
                return new FileStream(path,FileMode.OpenOrCreate,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
            }
            // Waiting for an automatic update must not lock the management UI.
            // An explicit install, upgrade or removal owns pending.lock first.
            using var guard=Lock(controller?LightInventory.ControllerLock(backups,pid):pending);
            using(var game=Process.GetProcessById(pid)){
                if(game.StartTime.ToUniversalTime().Ticks!=long.Parse(args[1]))return 3;
                Directory.CreateDirectory(backup);
                File.WriteAllText(log,"等待退出");
                Console.Out.WriteLine("ready");
                Console.Out.Flush();
                game.WaitForExit();
            }
            if(controller&&File.Exists(pending)){
                File.WriteAllText(log,"已让位给手动操作");
                return 0;
            }
            using var commit=controller?Lock(pending):null;
            using var mutation=Lock(Path.Combine(Directory.GetParent(backups).FullName,"lightwarden.lock"));
            if(controller){
                LightUpgrade.ApplyController(args[2],backup,args[4],args[5]);
                File.WriteAllText(log,"控制组件已更新");
                return 0;
            }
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
            ReShadeSettings.Apply(args[2],backup);
            File.WriteAllText(log,"已合并 ReShade 配置");
            return 0;
        }catch(Exception e){
            try{File.WriteAllText(log,"配置失败 · "+e.Message);}catch{}
            return 1;
        }
    }
}
