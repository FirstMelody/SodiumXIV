using System.Text;
using System.Text.Json;

namespace FramePerfect;

internal static class RuntimeCatalogTests
{
    private sealed class IndexHandler:HttpMessageHandler
    {
        internal int Calls;
        internal Dictionary<string,GitHubMetadata.Release> Index=new(GitHubMetadata.Embedded);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            if(!request.RequestUri!.AbsolutePath.EndsWith("/runtimes.json"))throw new Exception("unexpected download");
            Calls++;
            return Task.FromResult(new HttpResponseMessage{Content=new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(Index))});
        }
    }

    internal static async Task Run(){
        var bundled=RuntimeCatalog.Bundled;
        var host=bundled.Nr.Bridge;
        if(RuntimeCatalog.Older(host.Version,NrInstaller.Shipped.Version)||
           RuntimeCatalog.Newer("1.208.6.0","1.208.6")||!RuntimeCatalog.Newer("1.208.10","1.208.6")||
           RuntimeCatalog.Newer("1.208.10-beta","1.208.6"))throw new Exception("version comparison");
        var old=new Dictionary<string,GitHubMetadata.Release>(GitHubMetadata.Embedded);
        foreach(var repo in new[]{RuntimeCatalog.BridgeRepo,RuntimeCatalog.NativeRepo,RuntimeCatalog.Fp16Repo,RuntimeCatalog.LightRepo})old.Remove(repo);
        if(RuntimeCatalog.Read(old,bundled)!=bundled)throw new Exception("three-repository offline fallback");
        var handler=new IndexHandler();
        var bridge=handler.Index[RuntimeCatalog.BridgeRepo];
        var light=handler.Index[RuntimeCatalog.LightRepo];
        handler.Index[RuntimeCatalog.BridgeRepo]=bridge with {Tag="v9.10.0"};
        var files=new Dictionary<string,GitHubMetadata.Asset>(light.Files){
            ["Lightwarden-9.10.1.zip"]=light.Files[Path.GetFileName(bundled.Light.Render.Url)]
        };
        handler.Index[RuntimeCatalog.LightRepo]=light with {Tag="v9.10.1",Files=files};
        var newer=RuntimeCatalog.Read(handler.Index,bundled);
        if(newer.Nr.Bridge.Version!="9.10.0"||!newer.Light.Render.Url.EndsWith("/v9.10.1/Lightwarden-9.10.1.zip")||
           !newer.Light.Plugin.Url.EndsWith("/v9.10.1/latest.zip"))throw new Exception("new releases not paired");
        var invalid=new Dictionary<string,GitHubMetadata.Release>(handler.Index){
            [RuntimeCatalog.LightRepo]=handler.Index[RuntimeCatalog.LightRepo] with {Layout=new string('a',64)},
            [RuntimeCatalog.BridgeRepo]=bridge with {Tag="v9.11.0",Files=new(){[NrInstaller.Host]=new("bad",1234)}}
        };
        if(RuntimeCatalog.Read(invalid,bundled)!=bundled)throw new Exception("unverified asset or layout");
        var temp=Directory.CreateTempSubdirectory();
        using var http=new HttpClient(handler);
        try{
            var config=Directory.CreateDirectory(Path.Combine(temp.FullName,"pluginConfigs","SodiumXIV")).FullName;
            var root=Path.Combine(config,"DLSS");
            var file=Path.Combine(config,"update-cache","runtimes.json");
            await GitHubMetadata.Index(http,root,default);
            handler.Index=old;
            await GitHubMetadata.Index(http,root,default);
            if(handler.Calls!=1)throw new Exception("shared cache");
            foreach(var response in new[]{old,GitHubMetadata.Embedded,invalid}){
                File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddHours(-7));
                handler.Index=response;
                await GitHubMetadata.Index(http,root,default);
                var cached=GitHubMetadata.LocalCatalog(config);
                if(cached.Nr.Bridge!=newer.Nr.Bridge||cached.Light.Render!=newer.Light.Render)
                    throw new Exception("lost newer cached release");
            }
            Console.WriteLine("PASS runtime catalog, numeric ordering, paired LW, invalid layout, shared cache and stale index");
            var nr=Directory.CreateDirectory(Path.Combine(config,"SodiumNR")).FullName;
            var dll=Path.Combine(nr,NrInstaller.Host);
            using(var stream=typeof(NrInstaller).Assembly.GetManifestResourceStream(NrInstaller.Host)!)
            using(var output=File.Create(dll))stream.CopyTo(output);
            var stale=bundled.Nr with {Bridge=NrInstaller.LegacyBridge};
            if(RuntimeCatalog.FileNumber(dll,"SodiumNR")!=NrInstaller.Shipped.Version||
                NrInstaller.Inspect(nr,catalog:stale,migrate:true).State!=NrInstaller.State.Newer||
                await NrInstaller.Install(http,nr,temp.FullName,NrInstaller.Variant.Native,false,_=>{},_=>{},default,true,stale)||
                Directory.GetFiles(nr).Length!=1)throw new Exception("downgraded newer NR");
            var game=Directory.CreateDirectory(Path.Combine(temp.FullName,"game")).FullName;
            File.WriteAllText(Path.Combine(game,"ffxiv_dx11.exe"),"");
            var setup=new LightwardenSetup(game,config);
            var addon=Path.Combine(game,"Lightwarden.addon64");
            // Cross a read-buffer boundary, as some official builds have no PE version.
            File.WriteAllBytes(addon,Encoding.ASCII.GetBytes("MZ"+new string(' ',65524)+"Lightwarden add-on 9.11.3: loaded (the public build)."));
            var status=setup.Inspect();
            if(!status.Newer||status.Upgrade!=null||status.Installed||status.CanAddControls||status.Guidance(false,true)!="")
                throw new Exception("newer renderer prompted or trusted");
            var notice=setup.Unusable(status,null);
            if(!notice.Contains("9.11.3")||!notice.Contains(setup.Version)||
                !setup.Unusable(null,"9.11.4.0").Contains("9.11.4.0")||setup.Unusable(null,setup.Version+".0")!="")
                throw new Exception("newer renderer was hidden without a reason");
            await setup.Install(http,false,()=>false,_=>{},(_,_)=>throw new Exception("downgrade"),default);
            if(RuntimeCatalog.RendererVersion(addon)!="9.11.3")throw new Exception("renderer replaced");
            // A package banner may follow a decoy and split mid-suffix at 64 KiB.
            const string release="Lightwarden add-on 9.11.4 (package %u): loaded%s.";
            File.WriteAllText(addon,("MZLightwarden add-on unknown: missing").PadRight(65503)+release);
            var next=setup.Inspect();
            if(!next.Newer||next.LocalVersion!="9.11.4"||next.Upgrade!=null||next.Installed)
                throw new Exception("new package banner not protected");
            File.WriteAllText(addon,"MZ".PadRight(256)+release.Replace("9.11.4",setup.Version));
            if(RuntimeCatalog.RendererVersion(addon)!=setup.Version||setup.Inspect() is not {Invalid:"Lightwarden.addon64",Installed:false})
                throw new Exception("package banner bypassed renderer validation");
            foreach(var bogus in new[]{release.Replace("%u","???"),release.Replace("9.11.4","2.2.4-dev"),release[..^1]}){
                File.WriteAllText(addon,"MZ".PadRight(256)+bogus);
                if(RuntimeCatalog.RendererVersion(addon)!=null)throw new Exception("accepted malformed banner");
            }
            File.WriteAllText(addon,"MZ"+new string(' ',256)+"Lightwarden add-on 1.208.5: loaded (test)");
            status=setup.Inspect();
            if(status.Newer||status.Invalid!="Lightwarden.addon64"||setup.Unusable(status,null)=="")
                throw new Exception("unknown older renderer was hidden without a reason");
            File.Delete(addon);
            if(setup.Unusable(setup.Inspect(),null)!="")throw new Exception("notice without a renderer");
            var resources=LightInventory.LegacyResources.Select(name=>Path.GetFileName(name)!).Order().ToArray();
            foreach(var (version,hashes) in LightwardenSetup.Previous){
                if(!RuntimeCatalog.Older(version,setup.Version)||!hashes.Keys.Order().SequenceEqual(resources)||
                    hashes.Values.Any(hash=>hash.Length!=64||hash!=hash.ToUpperInvariant()))
                    throw new Exception("incomplete previous renderer "+version);
                if(Environment.GetEnvironmentVariable("LW_FIXTURES") is not {Length:>0} fixtures)continue;
                var archive=Path.Combine(fixtures,"Lightwarden-"+version+".zip");
                if(!File.Exists(archive))continue;
                var oldGame=Directory.CreateDirectory(Path.Combine(temp.FullName,"game-"+version)).FullName;
                File.WriteAllText(Path.Combine(oldGame,"ffxiv_dx11.exe"),"");
                using(var zip=System.IO.Compression.ZipFile.OpenRead(archive))
                    foreach(var name in LightInventory.LegacyResources){
                        var target=Path.Combine(oldGame,name);
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        using var input=zip.Entries.Single(e=>e.FullName.EndsWith("/"+name,StringComparison.Ordinal)).Open();
                        using var output=File.Create(target);
                        input.CopyTo(output);
                    }
                var previous=new LightwardenSetup(oldGame,config).Inspect();
                if(previous.LocalVersion!=version||previous.Invalid!=""||!previous.OlderRenderer||setup.Unusable(previous,null)!="")
                    throw new Exception("previous renderer rejected "+version);
                Console.WriteLine("PASS official Lightwarden "+version+" stays usable");
            }
            foreach(var v in new[]{"1.208.4","9.11.4.0"}){
                var folder=Directory.CreateDirectory(Path.Combine(temp.FullName,"installedPlugins","Lightwarden",v)).FullName;
                File.WriteAllText(Path.Combine(folder,"Lightwarden.dll"),"");
            }
            status=setup.Inspect();
            if(!status.Newer||status.Upgrade!=null||status.LocalVersion!="9.11.4.0"||handler.Calls!=4)
                throw new Exception("newer managed plugin prompted or downloaded");
            Console.WriteLine("PASS newer NR, renderer and managed plug-in preserved without prompt or download");
        }finally{temp.Delete(true);}
    }
}
