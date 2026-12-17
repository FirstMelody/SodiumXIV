using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace FramePerfect;

// Keep the two upstream archives paired. Never patch, overwrite or redistribute a vendor binary.
internal sealed class LightwardenSetup(string game,string sodium,bool useControls=true)
{
    internal const string Version="1.208.4";
    internal const string Repo="https://raw.githubusercontent.com/hbyunjoe/FFXIV-Lightwarden/main/repo.json";
    const string Release="https://github.com/hbyunjoe/FFXIV-Lightwarden/releases/download/v"+Version+"/";
    const string ShaderDir="reshade-shaders/Shaders/", TextureDir="reshade-shaders/Textures/";
    static readonly string[] Effects=["Bloom","Diffusion","DoF","Finish","Grade","Halation","Lens","LensFlare","Light","MotionBlur","Tonemap"];
    static readonly string[] Resources=["Lightwarden.addon64",TextureDir+"Lightwarden_LUT.png",TextureDir+"Lightwarden_LensDirt.png",
        ..Effects.Select(name=>ShaderDir+"Lightwarden_"+name+".fx")];
    static readonly string[] PluginFiles=["Lightwarden.dll","Lightwarden.deps.json","Lightwarden.json","LICENSE.txt","NOTICE.txt"];
    internal sealed record Package(string Url,int Size,string Hash);
    internal static readonly Package Render=new(Release+"Lightwarden-"+Version+".zip",45762746,"7F154AC2F76BD31B734D105FCCE148C2F17421E0A66CAF27CEB811BD0A360635");
    internal static readonly Package Plugin=new(Release+"latest.zip",770967,"372B97C8A513209ADBAF7FCDF0DF22645164C7B6EA107B0DF89E7A621A3A6B27");
    internal static readonly Package Header=new("https://raw.githubusercontent.com/crosire/reshade-shaders/fd0022170615ce0d8162d219bff07232fa6dd84f/Shaders/ReShade.fxh",4250,"6DABFBBAF968C3871905D2EA17F96572FF7B1CEC01310B5D0E5252B66B30174F");

    internal enum Host { ReShade, OfferSodiumLight, SodiumLight }
    static readonly string[] HostFiles=["SodiumLight.ini","SodiumLightPreset.ini","SodiumLight-Notices.txt","SodiumLightApi.dll","dxgi.dll"];
    static readonly string[] OtherHosts=["d3d11.dll","ReShade64.dll","GShade64.dll","GShade.ini","d3d9.dll","dinput8.dll"];
    static readonly string[] Proxies=[..OtherHosts,..HostFiles,"SodiumLight.log"];
    internal const string Controller="SodiumLightControl.addon64";
    internal const string PreviousControl="4B8FDCC363FE439025D8CA3D8D6AC3EAEEF75385B24998EA56C2DAD5420E0D65";
    static readonly bool Bundled=typeof(LightwardenSetup).Assembly.GetManifestResourceInfo("SodiumLight.zip")!=null;
    static readonly string Payload=Bundled?"SodiumLight.zip":"SodiumLight.Controls.zip";
    internal bool BuiltIn {get;}=useControls&&typeof(LightwardenSetup).Assembly.GetManifestResourceInfo(Payload)!=null;
    internal void StageController(Action<string,string,string> queue){
        using var guard=new FileStream(Path.Combine(sodium,"lightwarden.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
        var current=Path.Combine(game,Controller);
        CheckPath(game,current);
        if(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(current)))!=PreviousControl)
            throw new IOException("控制组件版本未知，已保留原文件");
        var backup=Directory.CreateDirectory(Path.Combine(Backups,DateTime.Now.ToString("yyyyMMdd-HHmmss-ffff"))).FullName;
        var next=Path.Combine(backup,"controller.new");
        using var stream=typeof(LightwardenSetup).Assembly.GetManifestResourceStream(Payload)!;
        using var zip=new ZipArchive(stream);
        zip.GetEntry(Controller)!.ExtractToFile(next);
        queue(game,backup,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(next))));
    }
    internal void AddControls(){
        if(!BuiltIn)throw new InvalidOperationException("缺少内置控制组件");
        using var guard=new FileStream(Path.Combine(sodium,"lightwarden.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
        var status=Inspect();
        if(status.Block!=""||!status.CanAddControls)throw new IOException("安装环境已变化，请重新检测");
        using var renderer=File.OpenRead(Path.Combine(game,"Lightwarden.addon64"));
        if(Convert.ToHexString(SHA256.HashData(renderer))!=LightLink.RendererHash)
            throw new IOException("请先确认光照渲染组件为官方 1.208.4");
        using var stream=typeof(LightwardenSetup).Assembly.GetManifestResourceStream(Payload)!;
        using var zip=new ZipArchive(stream);
        var dest=Path.Combine(game,Controller);
        CheckPath(game,dest);
        var temp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            zip.GetEntry(Controller)!.ExtractToFile(temp);
            File.Move(temp,dest);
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
            else if(live.Route==-2||!File.Exists(Path.Combine(game,"SodiumLightApi.dll"))||
                (BuiltIn&&System.Diagnostics.FileVersionInfo.GetVersionInfo(proxy).FilePrivatePart<3))
                conflict="SodiumLight 为旧版或接口库缺失，请退出游戏后更新专用宿主";
            return Host.SodiumLight;
        }
        if(!Bundled||File.Exists(Path.Combine(game,"ReShade.ini")))return Host.ReShade;
        var existing=Proxies.FirstOrDefault(name=>Path.Exists(Path.Combine(game,name)));
        if(existing!=null)conflict="保留已有 "+existing+"，不会安装第二个宿主";
        else if(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RESHADE_BASE_PATH_OVERRIDE"))||ActiveInjector())
            conflict="检测到外部 ReShade 环境，已阻止重复安装";
        else return Host.OfferSodiumLight;
        return Host.ReShade;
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
        internal bool OldController {get;init;}
        internal bool InstalledThisSession {get;init;}
        internal bool CanAddControls=>MissingControls&&Files==Resources.Length&&Standard&&Mode!=Host.OfferSodiumLight;
        internal bool Installed=>!MissingControls&&Files==Resources.Length&&Standard&&Mode!=Host.OfferSodiumLight;
        internal bool Complete=>Installed&&Configured&&Block==""&&Warning=="";
        internal string Guidance(bool pending,bool unloaded){
            if(Block!="")return Block;
            if(CanAddControls&&(Configured||pending))return "请先补齐控制组件";
            if(pending)return "请完整退出游戏后重启";
            if(!Complete)return "请安装或修复组件";
            if(!unloaded)return "";
            if(InstalledThisSession)return "请完整退出游戏后重启";
            return Mode==Host.SodiumLight?"未加载 · 查看 SodiumLight.log":"未加载 · 查看 ReShade.log";
        }
        public override string ToString()=>$"{Live.Description} · {(Mode==Host.ReShade?"ReShade 配置":Mode==Host.SodiumLight?"SodiumLight 配置":"可安装 SodiumLight")} · 资源 {Files}/{Resources.Length} · ReShade.fxh {(Standard?"已安装":"缺失")} · 深度与路径 {(Configured?"已配置":"待配置")}";
    }

    internal Status Inspect(LightwardenHost? snapshot=null){
        int files=Resources.Count(name=>File.Exists(Path.Combine(game,name)));
        string block="",warning="";
        var live=snapshot??LightwardenHost.Capture();
        var mode=DetectHost(live,out var collision);
        var path=Ini(mode);
        var ini=File.Exists(path)?Read(path):"";
        var configured=ini.Length>0&&ReShadeSettings.ReShade(ini)==ini;
        var conflict=Directory.EnumerateFiles(game).Select(Path.GetFileName).FirstOrDefault(name=>
            name!=null&&(name.EndsWith(".addon64",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".addon",StringComparison.OrdinalIgnoreCase))&&
            (name.Contains("EffectShaderToggler",StringComparison.OrdinalIgnoreCase)||name.StartsWith("REST.",StringComparison.OrdinalIgnoreCase)||
             name.Contains("BetterShadows",StringComparison.OrdinalIgnoreCase)||name.Contains("KeepUI",StringComparison.OrdinalIgnoreCase)||
             name.Contains("renodx-dlss5",StringComparison.OrdinalIgnoreCase)));
        if(conflict!=null)block=$"请先停用冲突组件 {conflict} 并重启游戏";
        else if(collision!="")block=collision;
        else if(mode==Host.SodiumLight&&(!configured||!File.Exists(Path.Combine(game,"SodiumLightPreset.ini"))))
            block="专用宿主的预设或深度配置不完整，请退出游戏后恢复 SodiumLight 配置";
        else if(mode==Host.ReShade&&ini.Length==0)block=live.External!=""?"外部宿主已加载，未找到游戏目录的 ReShade.ini，请检查其配置路径":"请先安装并启动支持完整附加组件的 ReShade";
        else if(ini.Split('\n').Any(line=>line.TrimStart().StartsWith("DisabledAddons=",StringComparison.OrdinalIgnoreCase)&&
            (line.Contains("Generic Depth",StringComparison.OrdinalIgnoreCase)||line.Contains("Lightwarden",StringComparison.OrdinalIgnoreCase)||
             (BuiltIn&&line.Contains("SodiumXIV Light Controls",StringComparison.OrdinalIgnoreCase)))))
            block="请在 ReShade 中启用 Generic Depth、Lightwarden 和已安装的 SodiumXIV Light Controls";
        if(Directory.Exists(Managed)){
            foreach(var dir in Directory.EnumerateDirectories(Managed)){
                if(!File.Exists(Path.Combine(dir,"Lightwarden.dll")))continue;
                var v=Path.GetFileName(dir);
                if(v!=Version&&v!=Version+".0")block=$"存在卫月端 {v}，已保留原版。请使用匹配版本的渲染包。";
            }
        }
        if(!BuiltIn&&File.Exists(Profile))LightwardenConfig.Profile(Read(Profile),out warning);
        var controller=Path.Combine(game,Controller);
        return new(files,File.Exists(Standard),configured,block,warning,mode,live,BuiltIn&&!File.Exists(controller)){
            OldController=BuiltIn&&Bundled&&File.Exists(controller)&&new FileInfo(controller).Length==162816&&
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(controller)))==PreviousControl,
            InstalledThisSession=BuiltIn&&(File.GetCreationTimeUtc(controller)>=Started||
                File.GetCreationTimeUtc(Path.Combine(game,"Lightwarden.addon64"))>=Started)
        };
    }

    static readonly DateTime Started=ProcessStart();
    static DateTime ProcessStart(){
        using var process=System.Diagnostics.Process.GetCurrentProcess();
        return process.StartTime.ToUniversalTime();
    }

    static async Task<byte[]> Fetch(HttpClient http,Package package,CancellationToken ct){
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

    static async Task Unpack(HttpClient http,Package package,string prefix,string[] names,string stage,CancellationToken ct){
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
        using var guard=new FileStream(Path.Combine(sodium,"lightwarden.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
        if(!File.Exists(Path.Combine(game,"ffxiv_dx11.exe")))throw new IOException("未找到游戏目录");
        if(Directory.Exists(Backups)){
            try{
                using var pending=new FileStream(Path.Combine(Backups,"pending.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
            }catch(IOException){throw new IOException("已安排配置，请退出游戏后再启动");}
        }
        var status=Inspect();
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
            progress("正在下载并校验官方渲染包…");
            await Unpack(http,Render,"Lightwarden-"+Version+"/game folder/",Resources,render,ct);
            var names=Resources.ToList();
            if(!File.Exists(Standard)){
                progress("正在补齐 ReShade.fxh…");
                File.WriteAllBytes(Path.Combine(render,ShaderDir+"ReShade.fxh"),await Fetch(http,Header,ct));
                names.Add(ShaderDir+"ReShade.fxh");
            }
            if(BuiltIn||approved==Host.OfferSodiumLight){
                using var payload=typeof(LightwardenSetup).Assembly.GetManifestResourceStream(Payload)
                    ??throw new IOException("缺少专用宿主");
                using var zip=new ZipArchive(payload);
                var add=approved==Host.OfferSodiumLight?HostFiles.ToList():new List<string>();
                if(BuiltIn)add.Insert(0,Controller);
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
                json["InstalledFromUrl"]=Repo;
                json["WorkingPluginId"]=Guid.NewGuid();
                File.WriteAllText(manifest,json.ToJsonString(),Utf8);
            }
            progress("正在检查冲突并备份配置…");
            ct.ThrowIfCancellationRequested();
            var current=Inspect();
            if(current.Block!="")throw new IOException(current.Block);
            if(current.Warning!=""&&loaded())throw new IOException("请先在卫月中停用 Lightwarden，再应用兼容配置");
            if(current.Mode!=approved)throw new IOException("宿主发生变化，已取消安装");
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
            if(approved==Host.ReShade&&!current.Configured)configure(game,backup);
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
