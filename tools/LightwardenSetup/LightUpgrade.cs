#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FramePerfect;

// Both processes use the same allowlist. The helper receives the digest of
// the approved plan over its command line, never trusts paths in the archive.
internal sealed class LightUpgrade
{
    internal const string Prefix="upgrade-";
    internal readonly bool Dedicated;
    internal readonly List<(string Name,string Before,string After)> Files=new();
    internal LightUpgrade(bool dedicated){Dedicated=dedicated;}
    internal string[] Replacements=>Files.Where(f=>f.Before!=""&&f.Before!=f.After).Select(f=>f.Name).ToArray();
    internal string[] Additions=>Files.Where(f=>f.Before=="").Select(f=>f.Name).ToArray();
    internal string Plan=>(Dedicated?"SodiumLight":"ReShade")+"\n"+
        string.Join("\n",Files.Select(f=>f.Name+"|"+f.Before+"|"+f.After));

    internal string Save(string backup){
        var data=Encoding.UTF8.GetBytes(Plan);
        File.WriteAllBytes(Path.Combine(backup,"upgrade.plan"),data);
        return Prefix+LightInventory.Digest(data);
    }
    static LightUpgrade Read(string backup,string action){
        string path=Path.Combine(backup,"upgrade.plan");
        LightInventory.Safe(path);
        var data=File.ReadAllBytes(path);
        if(action!=Prefix+LightInventory.Digest(data))throw new InvalidDataException("升级清单校验失败");
        var lines=Encoding.UTF8.GetString(data).Split('\n');
        var plan=new LightUpgrade(lines[0]=="SodiumLight");
        var allowed=new HashSet<string>(LightInventory.Resources){LightInventory.Header,LightInventory.Control};
        if(plan.Dedicated)allowed.UnionWith(LightInventory.Host);
        foreach(var line in lines.Skip(1)){
            var fields=line.Split('|');
            if(fields.Length!=3||!allowed.Remove(fields[0])||fields[2].Length!=64||
                (fields[1]!=""&&(fields[1].Length!=64||LightInventory.Host.Except(LightInventory.HostBinaries).Contains(fields[0]))))
                throw new InvalidDataException("升级条目无效");
            plan.Files.Add((fields[0],fields[1],fields[2]));
        }
        if(allowed.Overlaps(LightInventory.Resources)||allowed.Contains(LightInventory.Header))
            throw new InvalidDataException("光照资源清单不完整");
        return plan;
    }

    static void Expect(string path,string expected){
        LightInventory.Safe(path);
        if(Directory.Exists(path)||(File.Exists(path)?LightInventory.Hash(path):"")!=expected)
            throw new IOException("文件已变化 · "+Path.GetFileName(path));
    }
    static void Publish(string source,string path,string before,string after){
        LightInventory.Safe(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.Copy(source,temp);
            Expect(temp,after);
            Expect(path,before);
            if(before=="")File.Move(temp,path);
            else File.Replace(temp,path,null);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    internal static void ApplyController(string game,string backup,string before,string after){
        var inventory=new LightInventory(game,Directory.GetParent(backup)!.FullName);
        var path=Path.Combine(game,LightInventory.Control);
        var source=Path.Combine(backup,"controller.new");
        var original=Path.Combine(backup,"controller.old");
        var tracked=inventory.Expected(LightInventory.Control);
        if(before.Length!=64||after.Length!=64||before==after||tracked!=""&&tracked!=before)
            throw new IOException("控制组件记录已变化");
        Expect(source,after);
        Expect(path,before);
        LightInventory.Safe(original);
        // Another game client can still have the image mapped.
        using(File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){}
        File.Copy(path,original);
        Expect(original,before);
        Publish(source,path,before,after);
        try{
            Expect(path,after);
            inventory.UpdatedControl(before,after);
        }catch{
            Publish(original,path,after,before);
            throw;
        }
    }

    internal static void Apply(string game,string backup,string action){
        var plan=Read(backup,action);
        var inventory=new LightInventory(game,Directory.GetParent(backup)!.FullName);
        string Staged(string name)=>Path.Combine(backup,"new",name);
        string Original(string name)=>Path.Combine(backup,"previous",name);
        // Verify reused files too. A different client or installer could have
        // changed the set while the game was shutting down.
        foreach(var f in plan.Files){
            var path=Path.Combine(game,f.Name);
            Expect(path,f.Before);
            if(f.Before==f.After)continue;
            Expect(Staged(f.Name),f.After);
            if(f.Before=="")continue;
            var original=Original(f.Name);
            LightInventory.Safe(original);
            Directory.CreateDirectory(Path.GetDirectoryName(original)!);
            File.Copy(path,original);
            Expect(original,f.Before);
        }
        var undo=new Stack<Action>();
        try{
            foreach(var f in plan.Files){
                if(f.Before==f.After)continue;
                var path=Path.Combine(game,f.Name);
                Publish(Staged(f.Name),path,f.Before,f.After);
                undo.Push(()=>{
                    if(f.Before==""){Expect(path,f.After);File.Delete(path);}
                    else Publish(Original(f.Name),path,f.After,f.Before);
                });
            }
            foreach(var f in plan.Files){
                Expect(Path.Combine(game,f.Name),f.After);
                if(f.Before!=""&&f.Before!=f.After)inventory.Upgraded(f.Name,f.Before,f.After,backup);
                else inventory.Track(f.Name,f.Before=="",f.After);
            }
            // Commit configuration and inventory together as the final step.
            ReShadeSettings.Apply(game,backup,plan.Dedicated,transaction:inventory);
        }catch(Exception error){
            var failures=new List<Exception>();
            while(undo.Count>0)try{undo.Pop()();}catch(Exception ex){failures.Add(ex);}
            if(failures.Count!=0){
                failures.Insert(0,error);
                throw new AggregateException("升级回滚未完成，请检查备份",failures);
            }
            throw;
        }
    }
    internal static void CleanStage(string backup){
        foreach(var name in LightInventory.Resources.Concat(LightInventory.Host).Concat(new[]{LightInventory.Header,LightInventory.Control})){
            var file=Path.Combine(backup,"new",name);
            try{LightInventory.Safe(file);File.Delete(file);}
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
}
