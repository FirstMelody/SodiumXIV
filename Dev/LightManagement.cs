using System.IO.Compression;
using System.Security.Cryptography;

namespace FramePerfect;

internal sealed partial class LightwardenSetup
{
    internal LightInventory Inventory()=>new(game,Backups);
    internal sealed record Management(bool Registered,int Created,int Borrowed,int Restorable,bool Reno,bool Paused,bool HasReShade,bool Legacy,string Drift,string Repairable);
    internal Management ManagementState(Status? status=null){
        var inventory=Inventory();
        bool Exists(string name)=>File.Exists(Path.Combine(game,name));
        var drift="";
        foreach(var name in new[]{"dxgi.dll","d3d11.dll","ReShade64.dll"}.Concat(LightInventory.Reno)){
            var expected=inventory.Expected(name);
            var path=Path.Combine(game,name+(inventory.Paused&&LightInventory.Reno.Contains(name)?LightInventory.Disabled:""));
            if(expected!=""&&(!File.Exists(path)||CachedHash(path)!=expected)){drift=name+" 已变更";break;}
        }
        status??=Inspect();
        var repairable=status.Newer||RuntimeCatalog.Older(status.LocalVersion,Version)?"":Resources.FirstOrDefault(name=>name!="Lightwarden.addon64"&&inventory.Owns(name)&&Exists(name)&&
            CachedHash(Path.Combine(game,name))!=Pinned[Path.GetFileName(name)])??"";
        return new(inventory.Exists,inventory.Created,inventory.Borrowed,inventory.Restorable,LightInventory.Reno.Any(Exists),inventory.Paused,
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
        "dxgi.dll"=>hash is "2968C7885BA8DB36DECCDA81DABEB7F1FA50B1A0D3836A463C688AD9961DA9BD"
            or "7E4109D5EDCD140842027D6D0AB54A1B6BE18477CD8203A9772F6CEA3F4624A4",
        "SodiumLightApi.dll"=>hash is "B33383A847884307B728D6076858C753003A2CBB74B80660A6EFCE5EAF516F45"
            or "C1BD97AB51F896006C37D606C2F186047191BABAD619129616F54BAADE284C3E",
        Controller=>PreviousControl(hash)||hash=="8624AF83671325FBDA9983C3CFB5DB53AEC11C4DA202E2C2406C6081D7A22855",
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
        string lockFile=Path.Combine(sodium,"lightwarden.lock");
        LightInventory.Safe(lockFile);
        LightInventory.Safe(Path.Combine(Backups,"pending.lock"));
        var guard=new FileStream(lockFile,FileMode.OpenOrCreate,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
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
    // VERSION_BUILD of the bundled host, see SodiumLight/prepare.py.
    internal const int HostBuild=4;
    // Only called for a dxgi.dll that DetectHost identified as SodiumLight.
    bool OlderHost(Host mode)=>BuiltIn&&Bundled&&mode==Host.SodiumLight&&
        File.Exists(Path.Combine(game,"dxgi.dll"))&&
        System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(game,"dxgi.dll")).FilePrivatePart<HostBuild;
    LightUpgrade PlanUpgrade(Host mode){
        var plan=new LightUpgrade(mode!=Host.ReShade);
        void Add(string name,string expected){
            var file=Path.Combine(game,name);
            CheckPath(game,file);
            string before=File.Exists(file)?CachedHash(file):"";
            // Keep the exact accepted bytes in the plan. The helper still
            // verifies the raw hash again after the game exits.
            if(name==LightInventory.Header&&before!=""&&MatchesHeader(before))expected=before;
            plan.Files.Add((name,before,expected));
        }
        foreach(var name in Resources)Add(name,Pinned[Path.GetFileName(name)]);
        Add(LightInventory.Header,Header.Hash);
        if(BuiltIn){
            var control=Path.Combine(game,Controller);
            // Integrity has already excluded unknown controllers. Preserve a
            // previously managed build unless it is a known upgrade source.
            var current=File.Exists(control)?CachedHash(control):"";
            Add(Controller,current==""||PreviousControl(current)?EmbeddedHashes.Value[Controller]:current);
        }
        if(plan.Dedicated){
            // Integrity has already excluded unknown host files.
            bool replace=OlderHost(mode);
            foreach(var name in HostFiles)
                if(!File.Exists(Path.Combine(game,name))||replace&&LightInventory.HostBinaries.Contains(name))
                    Add(name,EmbeddedHashes.Value[name]);
        }
        return plan;
    }
    internal async Task StageUpgrade(Status approved,HttpClient http,Action<string> progress,
        Action<string,string,string> queue,CancellationToken cancellation){
        using var guard=LockChanges();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var ct=timeout.Token;
        var plan=approved.Upgrade??throw new IOException("请重新检测光照组件");
        void Verify(){
            ForgetHashes();
            var status=Inspect();
            if(!File.Exists(Path.Combine(game,"ffxiv_dx11.exe"))||status.Mode!=approved.Mode||
                status.Upgrade?.Plan!=plan.Plan||status.AddonHint!=approved.AddonHint)
                throw new IOException("光照组件已变化，请重新检测");
        }
        ct.ThrowIfCancellationRequested();
        Verify();
        var backup=NextBackup();
        var stage=Path.Combine(backup,"new");
        LightInventory.Safe(stage);
        Directory.CreateDirectory(stage);
        try{
            var changed=plan.Files.Where(f=>f.Before!=f.After).ToArray();
            var render=changed.Select(f=>f.Name).Where(Resources.Contains).ToArray();
            if(render.Length>0){
                progress($"复用 {Resources.Length-render.Length}/{Resources.Length} · 正在校验官方渲染包…");
                await Unpack(http,Render,"Lightwarden-"+Version+"/game folder/",render,stage,ct);
            }
            foreach(var f in changed){
                ct.ThrowIfCancellationRequested();
                var path=Path.Combine(stage,f.Name);
                if(f.Name==LightInventory.Header){
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllBytes(path,await Fetch(http,Header,ct));
                }else if(!Resources.Contains(f.Name)){
                    using var payload=typeof(LightwardenSetup).Assembly.GetManifestResourceStream(Payload)
                        ??throw new IOException("缺少内置光照组件");
                    using var zip=new ZipArchive(payload);
                    var entry=zip.GetEntry(f.Name)??throw new IOException("缺少 "+f.Name);
                    entry.ExtractToFile(path);
                }
                if(LightInventory.Hash(path)!=f.After)throw new IOException("升级文件校验失败 · "+f.Name);
            }
            Verify();
            ct.ThrowIfCancellationRequested();
            queue(game,backup,plan.Save(backup));
        }catch{LightUpgrade.CleanStage(backup);throw;}
    }
    // Normal repair never replaces a borrowed file. It keeps the entire edited
    // shader/texture in the dated backup, even when the edit looks like damage.
    internal async Task RepairAsset(string name,HttpClient http,CancellationToken ct){
        using var guard=LockChanges();
        var inventory=Inventory();
        var status=Inspect();
        if(status.Newer)return;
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
            ForgetHashes();
            if(Inspect().Newer)return;
            File.Replace(tmp,target,null);
            ForgetHashes();
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    // ReShade.fxh is shared with other installers. Accept UTF-8 BOM and
    // CRLF only here, without relaxing verification of downloaded files.
    string? equivalentHeader;
    bool MatchesHeader(string hash){
        if(hash==Header.Hash||hash==equivalentHeader)return true;
        if(new FileInfo(Standard).Length>2L*Header.Size+3)return false;
        byte[] bytes=File.ReadAllBytes(Standard);
        if(LightInventory.Digest(bytes)!=hash)return false;
        int used=0;
        for(int i=bytes.AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble)?3:0;i<bytes.Length;i++){
            if(bytes[i]=='\r'&&i+1<bytes.Length&&bytes[i+1]=='\n')continue;
            bytes[used++]=bytes[i];
        }
        if(used!=Header.Size||Convert.ToHexString(SHA256.HashData(bytes.AsSpan(0,used)))!=Header.Hash)return false;
        equivalentHeader=hash;
        return true;
    }
    string Integrity(Host mode,Dictionary<string,string> hashes){
        if(BuiltIn){
            foreach(var name in new[]{Controller,"SodiumLightApi.dll","dxgi.dll"}){
                if(name!=Controller&&mode!=Host.SodiumLight)continue;
                string path=Path.Combine(game,name);
                if(!File.Exists(path)||!EmbeddedHashes.Value.TryGetValue(name,out var hash))continue;
                string actual=CachedHash(path);
                if(hash==actual||Preview(name,actual))continue;
                var inventory=Inventory();
                if(!inventory.Manages(name)||inventory.Expected(name)!=actual)return name;
            }
        }
        foreach(var name in Resources){
            string path=Path.Combine(game,name);
            if(File.Exists(path)&&CachedHash(path)!=hashes[Path.GetFileName(name)])return name;
        }
        if(File.Exists(Standard)&&!MatchesHeader(CachedHash(Standard)))return "ReShade.fxh";
        return "";
    }
}
