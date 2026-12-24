using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace FramePerfect;

// Keep the upstream archives paired. Only an explicit, backed-up upgrade
// may replace an existing renderer, using unmodified official bytes.
internal sealed partial class LightwardenSetup(string game,string configDirectory,bool useControls=true,RuntimeCatalog.LightRelease? release=null)
{
    // Pin a relocated launcher root once. Both the plugin and the post-exit
    // helper then use the same physical backup and inventory directories.
    // Never resolve a link inside pluginConfigs, installedPlugins or the game.
    readonly string sodium=LauncherConfig(configDirectory);
    static string LauncherConfig(string path){
        var plugin=new DirectoryInfo(path);
        var configs=plugin.Parent;
        if(configs?.Parent is not {} launcher||
           !plugin.Name.Equals("SodiumXIV",StringComparison.OrdinalIgnoreCase)||
           !configs.Name.Equals("pluginConfigs",StringComparison.OrdinalIgnoreCase)||
           !(launcher.Name.Equals("XIVLauncherCN",StringComparison.OrdinalIgnoreCase)||
             launcher.Name.Equals("XIVLauncher",StringComparison.OrdinalIgnoreCase)))return path;
        try{
            if(launcher.Exists&&launcher.LinkTarget!=null&&
               launcher.ResolveLinkTarget(true) is DirectoryInfo {Exists:true} target)
                return Path.Combine(target.FullName,configs.Name,plugin.Name);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException){
            // Keep the original path so Safe can reject an unresolved link.
        }
        return path;
    }
    internal RuntimeCatalog.LightRelease Target {get;}=release??RuntimeCatalog.Bundled.Light;
    internal string Version=>Target.Version;
    private Dictionary<string,string> Pinned=>Target.Hashes;
    internal Package Render=>Target.Render;
    internal Package Plugin=>Target.Plugin;
    internal const string Repo="https://raw.githubusercontent.com/hbyunjoe/FFXIV-Lightwarden/main/repo.json";
    const string ShaderDir="reshade-shaders/Shaders/", TextureDir="reshade-shaders/Textures/";
    static readonly string[] Resources=LightInventory.Resources;
    static readonly string[] PluginFiles=LightInventory.Addon;
    // Keep the previous bundled renderer usable until the player accepts an upgrade.
    static readonly Dictionary<string,string> PreviousHashes=new(){
        ["Lightwarden.addon64"]="FA8DEB58652DA6CC1A568B7E3D00D1E29328C6209E0562D000EC2FC35CC30D5E",
        ["Lightwarden_Bloom.fx"]="3DF012D43AB7A10136A3BA09F6D56639A7E8DC49B26DF7B3167FC4158ACA9B1C",
        ["Lightwarden_Diffusion.fx"]="F5F66FCB6A2FFCA9A359FAEF9A5DE0343D31195148C3DA5FCF0E5A26E7841F98",
        ["Lightwarden_DoF.fx"]="61A5DBDD4A9E31196B44708680C624E149DCACF022C258F4CD743D6F210B5C2E",
        ["Lightwarden_Finish.fx"]="86E751BAD14A6C2587CDCCEF753AD3B40B948BD496B76A2517467881CD9DEBDC",
        ["Lightwarden_Grade.fx"]="ED5359B8693ACCB676831C6A0866CC2F7187887D23F70418E7B218AE5D0DF8B4",
        ["Lightwarden_Halation.fx"]="F59A0267869BBE5E9A120A7EC906A4D908C7CEA25367D29CA28D6C31D4BDA5DF",
        ["Lightwarden_Lens.fx"]="658BD7601EEDF63BB4B334AA54FB455A5A1F448514879F758089BD89576CF68A",
        ["Lightwarden_LensFlare.fx"]="B7A1384DBC401D902CACE377CEC8869BFC9437A2A5B6F10E731B21587A2097D2",
        ["Lightwarden_Light.fx"]="A866D4339CE75B88332A6BAA20D02B7C3C49A127ED10479E00884FFCD636BBC8",
        ["Lightwarden_MotionBlur.fx"]="71D9D996802ACA6B919CDE07EF76BC98C53FDA879D175638B3A77586611CF61C",
        ["Lightwarden_Tonemap.fx"]="39BAB12E94CFEE97E3BED921B9E706F7924BBA7890B2BC9549C5FFBB72CB0D66",
        ["Lightwarden_LensDirt.png"]="18E832051EF7B41C2B4E320ED1FCDAD1FB4E088308E730EE4C4E09E97565677E",
        ["Lightwarden_LUT.png"]="02BD3225565CB8EC9AD0AF70B773E87155C0332BCB47E352BF92EEDCDCC3C575",
    };
    internal sealed record Package(string Url,int Size,string Hash);
    internal static readonly Package Header=new("https://raw.githubusercontent.com/crosire/reshade-shaders/fd0022170615ce0d8162d219bff07232fa6dd84f/Shaders/ReShade.fxh",4250,"6DABFBBAF968C3871905D2EA17F96572FF7B1CEC01310B5D0E5252B66B30174F");

    internal enum Host { ReShade, OfferSodiumLight, SodiumLight }
    static readonly string[] HostFiles=LightInventory.Host;
    static readonly string[] OtherHosts=["d3d11.dll","ReShade64.dll","GShade64.dll","GShade.ini","d3d9.dll","dinput8.dll"];
    static readonly string[] Proxies=[..OtherHosts,..HostFiles,"SodiumLight.log"];
    internal const string Controller="SodiumLightControl.addon64";
    const string LegacyControl="4B8FDCC363FE439025D8CA3D8D6AC3EAEEF75385B24998EA56C2DAD5420E0D65";
    const string GroupsControl="65EC6B11FFDC012BF54ABEA4A00603430AEBA8787212D3EC4CCD9C6B2B714399";
    const string ReleaseControl167="90678FBF74AD434A69D592898BFE17B8B7476B2A5068C8105813EB6D795BB08C";
    const string DevControl167="082DE7FF0F68CC98926D1A2BFAFF8A8B75F7CEAEDD27228589852FDD9D5DDFAC";
    static bool PreviousControl(string hash)=>hash is LegacyControl or GroupsControl or ReleaseControl167 or DevControl167;
    static readonly bool Bundled=typeof(LightwardenSetup).Assembly.GetManifestResourceInfo("SodiumLight.zip")!=null;
    static readonly string Payload=Bundled?"SodiumLight.zip":"SodiumLight.Controls.zip";
    internal bool BuiltIn {get;}=useControls&&typeof(LightwardenSetup).Assembly.GetManifestResourceInfo(Payload)!=null;
    internal void StageController(Action<string,string,string,string> queue){
        using var guard=LockChanges();
        if(Inspect().Newer)return;
        var current=Path.Combine(game,Controller);
        CheckPath(game,current);
        var oldHash=LightInventory.Hash(current);
        if(!PreviousControl(oldHash)||oldHash==EmbeddedHashes.Value[Controller])
            throw new IOException("控制组件版本未知，已保留原文件");
        var backup=Directory.CreateDirectory(Path.Combine(Backups,DateTime.Now.ToString("yyyyMMdd-HHmmss-ffff"))).FullName;
        var next=Path.Combine(backup,"controller.new");
        using var stream=typeof(LightwardenSetup).Assembly.GetManifestResourceStream(Payload)!;
        using var zip=new ZipArchive(stream);
        zip.GetEntry(Controller)!.ExtractToFile(next);
        queue(game,backup,oldHash,LightInventory.Hash(next));
    }
    internal void AddControls(){
        if(!BuiltIn)throw new InvalidOperationException("缺少内置控制组件");
        using var guard=LockChanges();
        var status=Inspect();
        if(status.Block!=""||!status.CanAddControls)throw new IOException("安装环境已变化，请重新检测");
        using var renderer=File.OpenRead(Path.Combine(game,"Lightwarden.addon64"));
        if(Convert.ToHexString(SHA256.HashData(renderer))!=Pinned["Lightwarden.addon64"])
            throw new IOException($"请先确认光照渲染组件为官方 {Version}");
        using var stream=typeof(LightwardenSetup).Assembly.GetManifestResourceStream(Payload)!;
        using var zip=new ZipArchive(stream);
        var dest=Path.Combine(game,Controller);
        CheckPath(game,dest);
        var temp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            zip.GetEntry(Controller)!.ExtractToFile(temp);
            File.Move(temp,dest);
            try{
                var inventory=Inventory();
                inventory.Track(Controller,true,EmbeddedHashes.Value[Controller]);
                inventory.Save();
            }catch{File.Delete(dest);throw;}
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    static bool ActiveInjector(){
        if(!OperatingSystem.IsWindows())return false;
        using var process=System.Diagnostics.Process.GetCurrentProcess();
        foreach(System.Diagnostics.ProcessModule module in process.Modules){
            using(module){
                var name=module.ModuleName;
                if(name.Contains("reshade",StringComparison.OrdinalIgnoreCase)||name.Contains("gshade",StringComparison.OrdinalIgnoreCase))return true;
                if((name.Equals("dxgi.dll",StringComparison.OrdinalIgnoreCase)||name.Equals("d3d11.dll",StringComparison.OrdinalIgnoreCase))&&
                    !string.Equals(Path.GetDirectoryName(module.FileName),Environment.SystemDirectory,StringComparison.OrdinalIgnoreCase))return true;
            }
        }
        return false;
    }
    Host DetectHost(LightwardenHost live,out string conflict){
        conflict="";
        if(live.Multiple)conflict="存在多个特效宿主，请退出游戏后只保留一个";
        else if(live.Limited)conflict="当前 ReShade 可能缺少完整附加组件支持，请改用 Full Add-On Support 版并重启";
        else if(live.Forwarding&&live.External=="")conflict="SodiumLight 已让位但未找到活动宿主，请检查游戏目录中的代理和 SodiumLightApi.dll，然后重启游戏";
        if(live.External!=""||live.Forwarding||live.Multiple)return Host.ReShade;
        var proxy=Path.Combine(game,"dxgi.dll");
        if(File.Exists(proxy)&&System.Diagnostics.FileVersionInfo.GetVersionInfo(proxy).ProductName=="SodiumLight"){
            var other=OtherHosts.FirstOrDefault(name=>Path.Exists(Path.Combine(game,name)));
            if(other!=null)conflict=$"发现 {other} 与 SodiumLight 并存，请先检查重复加载";
            else if((live.Route==-2||!File.Exists(Path.Combine(game,"SodiumLightApi.dll")))&&!CanRestoreHostFile("SodiumLightApi.dll")||
                (BuiltIn&&System.Diagnostics.FileVersionInfo.GetVersionInfo(proxy).FilePrivatePart<3))
                conflict="SodiumLight 为旧版或接口库缺失，请退出游戏后更新专用宿主";
            return Host.SodiumLight;
        }
        if(!Bundled)return Host.ReShade;
        bool external=live.Route!=-1||!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RESHADE_BASE_PATH_OVERRIDE"))||ActiveInjector();
        // The host rewrites its INIs and log. A previous uninstall may have
        // deliberately left these files in place to preserve player settings.
        var existing=Proxies.FirstOrDefault(name=>Path.Exists(Path.Combine(game,name))&&!KeepHostConfig(name));
        // ReShade.ini survives removal of the proxy. Offer an explicit private
        // host install only when nothing could already be hosting the effects.
        if(File.Exists(Path.Combine(game,"ReShade.ini"))&&(!BuiltIn||external||existing!=null))return Host.ReShade;
        if(!external&&CanRestoreHostFile("dxgi.dll")&&!OtherHosts.Any(name=>Path.Exists(Path.Combine(game,name))))return Host.SodiumLight;
        if(existing!=null)conflict="保留已有 "+existing+"，不会安装第二个宿主";
        else if(external)
            conflict="检测到外部 ReShade 环境，已阻止重复安装";
        else return Host.OfferSodiumLight;
        return Host.ReShade;
    }
    bool CanRestoreHostFile(string name){
        if(!BuiltIn||!Bundled||File.Exists(Path.Combine(game,name)))return false;
        if(Inventory().Owns(name))return true;
        string proxy=Path.Combine(game,"dxgi.dll");
        return name!="dxgi.dll"&&File.Exists(proxy)&&CachedHash(proxy)==EmbeddedHashes.Value["dxgi.dll"];
    }
    bool KeepHostConfig(string name){
        if(name=="SodiumLight.log")return true;
        if(name is not ("SodiumLight.ini" or "SodiumLightPreset.ini"))return false;
        var ini=Path.Combine(game,"SodiumLight.ini");
        if(!File.Exists(ini))return name=="SodiumLightPreset.ini"&&File.Exists(Path.Combine(game,"SodiumLight.log"));
        try{
            var text=Read(ini);
            return ReShadeSettings.ReShade(text)==text;
        }catch(InvalidDataException){return false;}
    }
    string Ini(Host mode)=>Path.Combine(game,mode==Host.ReShade?"ReShade.ini":"SodiumLight.ini");
    string Standard=>Path.Combine(game,ShaderDir+"ReShade.fxh");
    string Configs=>Directory.GetParent(sodium)!.FullName;
    string Profile=>Path.Combine(Configs,"Lightwarden.json");
    string Installed=>Path.Combine(Directory.GetParent(Configs)!.FullName,"installedPlugins");
    string Managed=>Path.Combine(Installed,"Lightwarden");
    internal string Backups=>Path.Combine(sodium,"LightwardenBackup");
    internal string LastResult(){
        if(!Directory.Exists(Backups))return "";
        var last=Directory.EnumerateDirectories(Backups).OrderDescending(StringComparer.Ordinal)
            .Select(d=>Path.Combine(d,"setup.log")).FirstOrDefault(File.Exists);
        if(last==null||new FileInfo(last).Length>2048)return "";
        var result=Read(last);
        return result=="等待退出"&&!File.Exists(Path.Combine(Backups,"pending.lock"))?"上次配置未完成，请重试":result;
    }
    static readonly UTF8Encoding Utf8=new(false,true);
    static string Read(string file)=>Utf8.GetString(File.ReadAllBytes(file)).TrimStart('\uFEFF');
    static bool IsLink(string path)=>(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0;
    static void CheckPath(string root,string path)
    {
        var relative=Path.GetRelativePath(root,path);
        if(Path.IsPathRooted(relative)||relative.StartsWith(".."))throw new IOException("目标超出安装目录");
        foreach(var part in relative.Split(Path.DirectorySeparatorChar)){
            root=Path.Combine(root,part);
            if(new FileInfo(root).LinkTarget!=null||((Directory.Exists(root)||File.Exists(root))&&IsLink(root)))
                throw new IOException($"不会通过链接写入 {part}");
        }
    }

    internal sealed record Status(int Files,bool Standard,bool Configured,string Block,string Warning,Host Mode,LightwardenHost Live,bool MissingControls){
        internal string LocalVersion {get;init;}="";
        internal string RendererHash {get;init;}="";
        internal bool Newer {get;init;}
        internal string AddonHint {get;init;}="";
        internal bool IncompleteHost {get;init;}
        internal string Invalid {get;init;}="";
        internal LightUpgrade? Upgrade {get;init;}
        internal bool VersionUpgrade=>Upgrade!=null&&OlderRenderer;
        internal bool OlderRenderer {get;init;}
        internal bool HostUpgrade {get;init;}
        internal bool OldController {get;init;}
        internal bool InstalledThisSession {get;init;}
        internal bool CanAddControls=>!Newer&&Upgrade==null&&Invalid==""&&MissingControls&&Files==Resources.Length&&Standard&&Mode!=Host.OfferSodiumLight;
        internal bool Installed=>!Newer&&!IncompleteHost&&Invalid==""&&!MissingControls&&Files==Resources.Length&&Standard&&Mode!=Host.OfferSodiumLight;
        internal bool NeedsHost=>!Newer&&Mode==Host.OfferSodiumLight&&Files==Resources.Length&&Invalid==""&&Block=="";
        internal bool CanRepairAddons=>Installed&&AddonHint!=""&&Block=="";
        internal bool Complete=>Installed&&Configured&&Block==""&&Warning=="";
        internal string Guidance(bool pending,bool unloaded){
            if(Newer)return "";
            if(Block!="")return Block;
            if(CanAddControls&&(Configured||pending))return "请先补齐控制组件";
            if(pending)return "请完整退出游戏后重启";
            if(NeedsHost)return "未检测到特效宿主 · 可补装 SodiumLight";
            if(AddonHint!="")return AddonHint;
            if(!Complete)return "请安装或修复组件";
            if(!unloaded)return "";
            if(InstalledThisSession)return "请完整退出游戏后重启";
            if(Mode==Host.ReShade&&Live.External=="")return "ReShade 未加载 · 请检查宿主安装";
            if(Mode==Host.SodiumLight&&Live.Route!=1)return "SodiumLight 未加载 · 请重启游戏";
            return "光照组件未加载 · 请运行 /sodium report";
        }
        public override string ToString()=>$"{Live.Description} · {(Mode==Host.ReShade?"ReShade 配置":Mode==Host.SodiumLight?"SodiumLight 配置":"可安装 SodiumLight")} · 资源 {Files}/{Resources.Length} · ReShade.fxh {(Standard?"已安装":"缺失")} · 深度与路径 {(Configured?"已配置":"待配置")}";
    }

    private string? rendererId,rendererVersion;
    string? LocalRenderer(string path,string hash){
        if(hash==Pinned["Lightwarden.addon64"])return Version;
        if(hash==PreviousHashes["Lightwarden.addon64"])return "1.208.4";
        lock(memo){
            if(rendererId!=hash){
                rendererVersion=RuntimeCatalog.RendererVersion(path);
                rendererId=hash;
            }
            return rendererVersion;
        }
    }

    internal Status Inspect(LightwardenHost? snapshot=null){
        int files=Resources.Count(name=>File.Exists(Path.Combine(game,name)));
        string block="",warning="";
        var live=snapshot??LightwardenHost.Capture();
        var mode=DetectHost(live,out var collision);
        var path=Ini(mode);
        var ini=File.Exists(path)?Read(path):"";
        var configured=ini.Length>0&&ReShadeSettings.ReShade(ini)==ini;
        string hint="";
        if(collision!="")block=collision;
        else if(mode==Host.SodiumLight&&((!configured&&!CanRestoreHostFile("SodiumLight.ini"))||
            (!File.Exists(Path.Combine(game,"SodiumLightPreset.ini"))&&!CanRestoreHostFile("SodiumLightPreset.ini"))))
            block="专用宿主的预设或深度配置不完整，请退出游戏后恢复 SodiumLight 配置";
        else if(mode==Host.ReShade&&ini.Length==0)block=live.External!=""?"外部宿主已加载，未找到游戏目录的 ReShade.ini，请检查其配置路径":"请先安装并启动支持完整附加组件的 ReShade";
        else if(ini.Length>0){
            try{
                hint=ReShadeAddons.Check(game,ini,mode!=Host.ReShade,BuiltIn||File.Exists(Path.Combine(game,Controller))).Hint;
                configured&=hint=="";
            }catch(InvalidDataException e){block=e.Message;}
        }
        var renderer=Path.Combine(game,"Lightwarden.addon64");
        var hash=File.Exists(renderer)?CachedHash(renderer):"";
        var local=hash==""?null:LocalRenderer(renderer,hash);
        string? managed=null;
        if(Directory.Exists(Managed)){
            foreach(var dir in Directory.EnumerateDirectories(Managed)){
                if(!File.Exists(Path.Combine(dir,"Lightwarden.dll")))continue;
                var v=Path.GetFileName(dir);
                if(!RuntimeCatalog.Numeric(v,out _)){block="卫月端 Lightwarden 版本未知，已保留";continue;}
                if(managed==null||RuntimeCatalog.Newer(v,managed))managed=v;
            }
        }
        if(RuntimeCatalog.Newer(local,Version)||RuntimeCatalog.Newer(managed,Version))
            return new(files,File.Exists(Standard),configured,collision,"",mode,live,false){
                Newer=true,LocalVersion=RuntimeCatalog.Newer(local,Version)?local!:managed!
            };
        if(RuntimeCatalog.Older(managed,Version))
            block=$"卫月端 Lightwarden {managed} · 请更新至 {Version} 或卸载独立插件";
        if(!BuiltIn&&File.Exists(Profile))LightwardenConfig.Profile(Read(Profile),out warning);
        var controller=Path.Combine(game,Controller);
        var controlHash=BuiltIn&&File.Exists(controller)?CachedHash(controller):"";
        var hashes=hash==PreviousHashes["Lightwarden.addon64"]?PreviousHashes:
            hash==RuntimeCatalog.Bundled.Light.Hashes["Lightwarden.addon64"]?RuntimeCatalog.Bundled.Light.Hashes:Pinned;
        string invalid=Integrity(mode,hashes);
        bool prior=RuntimeCatalog.Older(local,Version);
        bool olderHost=OlderHost(mode);
        return new(files,File.Exists(Standard),configured,block,warning,mode,live,BuiltIn&&!File.Exists(controller)){
            LocalVersion=local??"",RendererHash=hashes["Lightwarden.addon64"],OlderRenderer=prior,
            Upgrade=block==""&&((prior||olderHost)&&invalid==""||Resources.Contains(invalid)||invalid=="ReShade.fxh")?PlanUpgrade(mode):null,
            HostUpgrade=olderHost&&!prior&&invalid=="",
            AddonHint=hint,
            IncompleteHost=mode==Host.SodiumLight&&HostFiles.Any(name=>name!="SodiumLight-Notices.txt"&&!File.Exists(Path.Combine(game,name))),
            Invalid=invalid,
            OldController=(controlHash==LegacyControl||controlHash==GroupsControl||
                mode==Host.SodiumLight&&PreviousControl(controlHash))&&
                controlHash!=EmbeddedHashes.Value[Controller],
            InstalledThisSession=BuiltIn&&(mode==Host.SodiumLight&&File.GetCreationTimeUtc(Path.Combine(game,"dxgi.dll"))>=Started||
                File.GetCreationTimeUtc(controller)>=Started||
                File.GetCreationTimeUtc(Path.Combine(game,"Lightwarden.addon64"))>=Started)
        };
    }

    static readonly DateTime Started=ProcessStart();
    static DateTime ProcessStart(){
        using var process=System.Diagnostics.Process.GetCurrentProcess();
        return process.StartTime.ToUniversalTime();
    }

    async Task<byte[]> Fetch(HttpClient http,Package package,CancellationToken ct){
        foreach(var folder in new[]{game,sodium,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads")}){
            var file=new FileInfo(Path.Combine(folder,Path.GetFileName(package.Url)));
            if(!file.Exists||file.Length!=package.Size||file.LinkTarget!=null)continue;
            var local=await File.ReadAllBytesAsync(file.FullName,ct);
            if(Convert.ToHexString(SHA256.HashData(local))==package.Hash)return local;
        }
        using var response=await http.GetAsync(package.Url,HttpCompletionOption.ResponseHeadersRead,ct);
        response.EnsureSuccessStatusCode();
        if(response.Content.Headers.ContentLength is long size&&size!=package.Size)throw new InvalidDataException("下载长度不符");
        using var stream=await response.Content.ReadAsStreamAsync(ct);
        var bytes=new byte[package.Size];
        await stream.ReadExactlyAsync(bytes,ct);
        if(await stream.ReadAsync(new byte[1],ct)!=0||Convert.ToHexString(SHA256.HashData(bytes))!=package.Hash)
            throw new InvalidDataException("官方文件 SHA-256 校验失败");
        return bytes;
    }

    async Task Unpack(HttpClient http,Package package,string prefix,string[] names,string stage,CancellationToken ct){
        using var zip=new ZipArchive(new MemoryStream(await Fetch(http,package,ct)));
        foreach(var name in names){
            ct.ThrowIfCancellationRequested();
            var entry=zip.GetEntry(prefix+name)??throw new InvalidDataException("缺少 "+name);
            var target=Path.Combine(stage,name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target);
        }
    }

    internal async Task Install(HttpClient http,bool knownPlugin,Func<bool> loaded,Action<string> progress,Action<string,string> configure,CancellationToken cancellation,Host approved=Host.ReShade)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var ct=timeout.Token;
        using var guard=LockChanges();
        if(!File.Exists(Path.Combine(game,"ffxiv_dx11.exe")))throw new IOException("未找到游戏目录");
        ForgetHashes();
        var inventory=Inventory();
        var prior=Inventory();
        var status=Inspect();
        if(status.Newer)return;
        if(status.Block!="")throw new InvalidOperationException(status.Block);
        if(status.Mode!=approved)throw new IOException("宿主发生变化，请重新确认安装方式");
        if(status.Warning!=""&&loaded())throw new IOException("请先在卫月中停用 Lightwarden，再应用兼容配置");
        bool installPlugin=!BuiltIn&&!knownPlugin&&(!Directory.Exists(Managed)||!Directory.EnumerateFileSystemEntries(Managed).Any());
        if(installPlugin&&(!Directory.Exists(Installed)||!Path.GetFileName(Configs).Equals("pluginConfigs",StringComparison.OrdinalIgnoreCase)))
            throw new IOException("未识别卫月安装目录，请先通过卫月安装 Lightwarden");
        string stage=Path.Combine(sodium,"lw-"+Guid.NewGuid().ToString("N"));
        var render=Path.Combine(stage,"resources");
        var plugin=Path.Combine(stage,"control");
        bool pluginMoved=false;
        var created=new List<string>();
        var restored=new List<(string file,string copy)>();
        var backup=Path.Combine(Backups,DateTime.Now.ToString("yyyyMMdd-HHmmss-ffff"));
        void Change(string file,Func<string,string> transform){
            var old=Read(file);
            var next=transform(old);
            if(next==old)return;
            Directory.CreateDirectory(backup);
            var copy=Path.Combine(backup,Path.GetFileName(file));
            var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                File.WriteAllText(temp,next,Utf8);
                if(old!=Read(file))throw new IOException("配置刚刚发生变化，请重试");
                File.Copy(file,copy);
                File.Replace(temp,file,null);
                restored.Add((file,copy));
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
        try{
            progress("正在校验本地资源…");
            Directory.CreateDirectory(Path.Combine(render,ShaderDir));
            var names=new List<string>();
            foreach(var name in Resources){
                var file=Path.Combine(game,name);
                CheckPath(game,file);
                if(!File.Exists(file))names.Add(name);
                else if(LightInventory.Hash(file)!=Pinned[Path.GetFileName(name)])
                    throw new IOException("保留不同版本 · "+name);
            }
            if(names.Count!=0){
                progress($"复用 {Resources.Length-names.Count}/14 · 正在补齐资源…");
                await Unpack(http,Render,"Lightwarden-"+Version+"/game folder/",names.ToArray(),render,ct);
            }
            if(!File.Exists(Standard)){
                progress("正在补齐 ReShade.fxh…");
                File.WriteAllBytes(Path.Combine(render,ShaderDir+"ReShade.fxh"),await Fetch(http,Header,ct));
                names.Add(ShaderDir+"ReShade.fxh");
            }
            if(BuiltIn||approved==Host.OfferSodiumLight){
                using var payload=typeof(LightwardenSetup).Assembly.GetManifestResourceStream(Payload)
                    ??throw new IOException("缺少专用宿主");
                using var zip=new ZipArchive(payload);
                var add=approved==Host.OfferSodiumLight?HostFiles.Where(name=>!File.Exists(Path.Combine(game,name))||!KeepHostConfig(name)).ToList():new List<string>();
                if(approved==Host.SodiumLight)
                    add.AddRange(HostFiles.Where(file=>!File.Exists(Path.Combine(game,file))));
                if(BuiltIn&&!File.Exists(Path.Combine(game,Controller)))add.Insert(0,Controller);
                foreach(var file in add){
                    var entry=zip.GetEntry(file)??throw new InvalidDataException("缺少 "+file);
                    entry.ExtractToFile(Path.Combine(render,file));
                    names.Add(file);
                }
            }
            if(installPlugin){
                progress("正在校验官方卫月插件…");
                await Unpack(http,Plugin,"",PluginFiles,plugin,ct);
                var manifest=Path.Combine(plugin,"Lightwarden.json");
                var json=JsonNode.Parse(Read(manifest))!.AsObject();
                if(json["AssemblyVersion"]?.GetValue<string>()!=Version)throw new InvalidDataException("卫月插件版本不符");
                json["InstalledFromUrl"]=Repo;
                json["WorkingPluginId"]=Guid.NewGuid();
                File.WriteAllText(manifest,json.ToJsonString(),Utf8);
            }
            progress("正在检查冲突并备份配置…");
            ct.ThrowIfCancellationRequested();
            var current=Inspect();
            if(current.Newer)throw new IOException("本地版本已变化，已保留");
            if(current.Block!="")throw new IOException(current.Block);
            if(current.Warning!=""&&loaded())throw new IOException("请先在卫月中停用 Lightwarden，再应用兼容配置");
            if(current.Mode!=approved)throw new IOException("宿主发生变化，已取消安装");
            if(current.Invalid!="")throw new IOException("保留不同版本 · "+current.Invalid);
            CheckPath(game,Ini(approved));
            CheckPath(Configs,Profile);
            if(installPlugin){
                CheckPath(Installed,Managed);
                if((Directory.Exists(Managed)&&Directory.EnumerateFileSystemEntries(Managed).Any())||loaded())
                    throw new IOException("插件列表发生变化，请刷新");
            }
            foreach(var name in names){
                var dest=Path.Combine(game,name);
                CheckPath(game,dest);
                if(!File.Exists(dest))continue;
                using var a=File.OpenRead(dest);
                using var b=File.OpenRead(Path.Combine(render,name));
                if(!SHA256.HashData(a).SequenceEqual(SHA256.HashData(b)))
                    throw new IOException($"保留现有 {name}，与官方 {Version} 不同，请先统一版本");
            }
            ct.ThrowIfCancellationRequested();
            foreach(var name in names){
                var dest=Path.Combine(game,name);
                if(approved==Host.OfferSodiumLight&&HostFiles.Contains(name)){
                    if(Path.Exists(dest))throw new IOException("保留现有 "+name);
                }else if(File.Exists(dest))continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                var temp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
                try{
                    File.Copy(Path.Combine(render,name),temp);
                    File.Move(temp,dest);
                    created.Add(dest);
                }finally{if(File.Exists(temp))File.Delete(temp);}
            }
            if(current.Warning!=""){
                if(loaded())throw new IOException("请先停用 Lightwarden");
                Change(Profile,s=>LightwardenConfig.Profile(s,out _));
            }
            if(installPlugin){
                Directory.CreateDirectory(Managed);
                Directory.Move(plugin,Path.Combine(Managed,Version));
                pluginMoved=true;
            }
            foreach(var name in Resources.Concat(names).Distinct()){
                var expected=Pinned.GetValueOrDefault(Path.GetFileName(name))??(name==ShaderDir+"ReShade.fxh"?Header.Hash:EmbeddedHashes.Value[name]);
                inventory.Track(name,created.Contains(Path.Combine(game,name)),expected);
            }
            if(BuiltIn&&!names.Contains(Controller))inventory.Track(Controller);
            if(File.Exists(Standard)&&!names.Contains(ShaderDir+"ReShade.fxh"))inventory.Track(ShaderDir+"ReShade.fxh");
            if(approved==Host.ReShade){
                foreach(var name in new[]{"ReShade.ini","dxgi.dll","d3d11.dll","ReShade64.dll"})
                    if(File.Exists(Path.Combine(game,name)))inventory.Track(name);
            }
            if(pluginMoved)inventory.TrackPlugin(Version);
            foreach(var change in restored)inventory.Changed(LightInventory.Profile,File.ReadAllBytes(change.copy));
            inventory.Save();
            if((approved==Host.ReShade&&!current.Configured)||current.AddonHint!=""){
                try{configure(game,backup);}
                catch{prior.Save();throw;}
            }
        }catch(Exception error){
            var failures=new List<Exception>();
            if(pluginMoved){
                try{Directory.Move(Path.Combine(Managed,Version),plugin);}catch(Exception ex){failures.Add(ex);}
            }
            foreach(var (file,copy) in restored.AsEnumerable().Reverse()){
                try{File.Copy(copy,file,true);}catch(Exception ex){failures.Add(ex);}
            }
            foreach(var path in created.AsEnumerable().Reverse()){
                try{File.Delete(path);}catch(Exception ex){failures.Add(ex);}
            }
            if(failures.Count!=0)throw new AggregateException("未能完整回滚，请检查备份",failures.Prepend(error));
            throw;
        }finally{
            try{if(Directory.Exists(stage))Directory.Delete(stage,true);}
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
}
