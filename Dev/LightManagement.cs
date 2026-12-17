using System.IO.Compression;
using System.Security.Cryptography;

namespace FramePerfect;

internal sealed partial class LightwardenSetup
{
    internal LightInventory Inventory()=>new(game,Backups);
    internal sealed record Management(bool Registered,int Created,int Borrowed,bool Reno,bool Paused,bool HasReShade,bool Legacy,string Drift,string Repairable);
    internal Management ManagementState(){
        var inventory=Inventory();
        bool Exists(string name)=>File.Exists(Path.Combine(game,name));
        var drift="";
        foreach(var name in new[]{"dxgi.dll","d3d11.dll","ReShade64.dll"}.Concat(LightInventory.Reno)){
            var expected=inventory.Expected(name);
            var path=Path.Combine(game,name+(inventory.Paused&&LightInventory.Reno.Contains(name)?LightInventory.Disabled:""));
            if(expected!=""&&(!File.Exists(path)||CachedHash(path)!=expected)){drift=name+" 已变更";break;}
        }
        var repairable=Resources.FirstOrDefault(name=>name!="Lightwarden.addon64"&&inventory.Owns(name)&&Exists(name)&&
            CachedHash(Path.Combine(game,name))!=Pinned[Path.GetFileName(name)])??"";
        return new(inventory.Exists,inventory.Created,inventory.Borrowed,LightInventory.Reno.Any(Exists),inventory.Paused,
            Exists("ReShade.ini"),LegacyFiles().Any(name=>!inventory.Owns(name)),drift,repairable);
    }
    // Hash only on background scans. All writes re-open and verify files independently.
    readonly Dictionary<string,(long size,long time,string hash)> memo=new();
    string CachedHash(string path){
        var info=new FileInfo(path);
        long length=info.Length,time=info.LastWriteTimeUtc.Ticks;
        lock(memo){
            if(memo.TryGetValue(path,out var value)&&value.size==length&&value.time==time)return value.hash;
            string hash=LightInventory.Hash(path);
            memo[path]=(length,time,hash);
            return hash;
        }
    }
    internal void ForgetHashes(){lock(memo)memo.Clear();}
    static readonly Lazy<Dictionary<string,string>> EmbeddedHashes=new(LoadHashes);
    static Dictionary<string,string> LoadHashes(){
        var result=new Dictionary<string,string>();
        using var stream=typeof(LightwardenSetup).Assembly.GetManifestResourceStream(Payload);
        if(stream==null)return result;
        using var zip=new ZipArchive(stream);
        foreach(var file in HostFiles.Append(Controller)){
            if(zip.GetEntry(file) is not {} entry)continue;
            using var data=entry.Open();
            result[file]=Convert.ToHexString(SHA256.HashData(data));
        }
        return result;
    }
    // The same DX11 host may have a different PE timestamp on another build
    // machine. Accept known preview binaries or an unmodified managed install.
    static bool Preview(string name,string hash)=>name switch{
        "dxgi.dll"=>hash=="2968C7885BA8DB36DECCDA81DABEB7F1FA50B1A0D3836A463C688AD9961DA9BD",
        "SodiumLightApi.dll"=>hash=="B33383A847884307B728D6076858C753003A2CBB74B80660A6EFCE5EAF516F45",
        Controller=>PreviousControl(hash),
        _=>false
    };
    IEnumerable<string> LegacyFiles(){
        foreach(var name in new[]{Controller,"SodiumLightApi.dll","dxgi.dll","SodiumLight-Notices.txt"}){
            var path=Path.Combine(game,name);
            if(!File.Exists(path)||!EmbeddedHashes.Value.TryGetValue(name,out var expected))continue;
            var hash=CachedHash(path);
            if(hash==expected||Preview(name,hash))yield return name;
        }
    }
    FileStream LockChanges(){
        var guard=new FileStream(Path.Combine(sodium,"lightwarden.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
        try{
            Directory.CreateDirectory(Backups);
            using var pending=new FileStream(Path.Combine(Backups,"pending.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
            return guard;
        }catch{guard.Dispose();throw;}
    }
    string NextBackup()=>Directory.CreateDirectory(Path.Combine(Backups,DateTime.Now.ToString("yyyyMMdd-HHmmss-ffff"))).FullName;
    internal void Manage(string action,Action<string,string,string> queue){
        using var guard=LockChanges();
        if(!File.Exists(Path.Combine(game,"ffxiv_dx11.exe")))throw new IOException("游戏目录无效");
        var inventory=Inventory();
        if(action=="remove"||action=="resume"){
            if(action=="resume"&&File.Exists(Path.Combine(game,"Lightwarden.addon64")))
                throw new IOException("请先移走 Lightwarden，或卸载并解除管理");
            if(!inventory.Exists||action=="resume"&&!inventory.Paused)throw new IOException("没有可恢复的记录");
            queue(game,NextBackup(),action);
            return;
        }
        if(action is "configure" or "addons"){
            var status=Inspect();
            bool allowed=action=="addons"?status.CanRepairAddons:status.Mode==Host.ReShade&&status.AddonHint=="";
            if(!allowed||status.Block!=""||status.Configured)
                throw new IOException("请重新检查光照配置");
            CheckPath(game,Ini(status.Mode));
            queue(game,NextBackup(),action=="configure"?"settings":status.Mode==Host.SodiumLight?"sodium":"configure");
            return;
        }
        if(action=="pause"||action=="adopt"){
            foreach(var name in LightInventory.Reno)
                if(File.Exists(Path.Combine(game,name)))inventory.Track(name);
            if(action=="pause"){
                inventory.Save();
                queue(game,NextBackup(),action);
                return;
            }
        }
        if(action=="adopt"){
            foreach(var name in Resources.Append(ShaderDir+"ReShade.fxh").Append(Controller).Concat(HostFiles)
                .Concat(new[]{"ReShade.ini","d3d11.dll","ReShade64.dll"}))
                if(File.Exists(Path.Combine(game,name)))inventory.Track(name);
        }else if(action=="legacy"){
            ForgetHashes();
            foreach(var name in LegacyFiles())inventory.Track(name,true,CachedHash(Path.Combine(game,name)));
        }else throw new InvalidOperationException();
        inventory.Save();
    }
    // Never replace a borrowed file. Explicit repair keeps the entire edited
    // shader/texture in the dated backup, even when the edit looks like damage.
    internal async Task RepairAsset(string name,HttpClient http,CancellationToken ct){
        using var guard=LockChanges();
        var inventory=Inventory();
        if(!Resources.Contains(name)||name=="Lightwarden.addon64"||!inventory.Owns(name))
            throw new IOException("仅可修复托管的着色器和纹理");
        string target=Path.Combine(game,name);
        CheckPath(game,target);
        string expected=Pinned[Path.GetFileName(name)];
        string before=LightInventory.Hash(target);
        if(before==expected||inventory.Expected(name)!=expected)throw new IOException("文件版本已变化");
        var backup=NextBackup();
        var tmp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using var zip=new ZipArchive(new MemoryStream(await Fetch(http,Render,ct)));
            var entry=zip.GetEntry("Lightwarden-"+Version+"/game folder/"+name)??throw new IOException("资源缺失");
            entry.ExtractToFile(tmp);
            File.Copy(target,Path.Combine(backup,Path.GetFileName(name)));
            ct.ThrowIfCancellationRequested();
            CheckPath(game,target);
            if(LightInventory.Hash(tmp)!=expected||LightInventory.Hash(target)!=before)throw new IOException("文件校验失败");
            File.Replace(tmp,target,null);
            ForgetHashes();
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    string Integrity(Host mode){
        foreach(var name in Resources){
            string path=Path.Combine(game,name);
            if(File.Exists(path)&&CachedHash(path)!=Pinned[Path.GetFileName(name)])return name;
        }
        if(BuiltIn){
            foreach(var name in new[]{Controller,"SodiumLightApi.dll","dxgi.dll"}){
                if(name!=Controller&&mode!=Host.SodiumLight)continue;
                string path=Path.Combine(game,name);
                if(!File.Exists(path)||!EmbeddedHashes.Value.TryGetValue(name,out var hash))continue;
                string actual=CachedHash(path);
                if(hash==actual||Preview(name,actual))continue;
                var inventory=Inventory();
                if(!inventory.Owns(name)||inventory.Expected(name)!=actual)return name;
            }
        }
        if(File.Exists(Standard)&&CachedHash(Standard)!=Header.Hash)return "ReShade.fxh";
        return "";
    }
}
