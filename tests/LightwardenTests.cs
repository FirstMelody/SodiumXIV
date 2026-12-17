using System.IO.Compression;
using System.Net;

namespace FramePerfect;

internal static class LightwardenTests
{
    private sealed class Fixture(string dir):HttpMessageHandler
    {
        internal bool Corrupt;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken){
            var uri=request.RequestUri!;
            if(uri.Scheme!="https"||uri.Host is not ("github.com" or "raw.githubusercontent.com"))throw new Exception("unofficial URL");
            byte[] data=File.ReadAllBytes(Path.Combine(dir,uri.Segments[^1]));
            if(Corrupt)data[^1]^=1;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(data)});
        }
    }

    internal static void Run(){
        const string input="[ADDON]\r\nDisabledAddons=Other\r\n[GENERAL]\r\nEffectSearchPaths=.\\,D:\\MyShaders\r\nPreprocessorDefinitions=X=7,RESHADE_DEPTH_INPUT_IS_REVERSED=0\r\n[Other]\r\nPerformanceMode=1\r\n";
        var output=ReShadeSettings.ReShade(input);
        if(!output.Contains("X=7,RESHADE_DEPTH_INPUT_IS_REVERSED=1")||!output.EndsWith("[Other]\r\nPerformanceMode=1\r\n")||
           !output.Contains(@"D:\MyShaders,.\reshade-shaders\Shaders")||!output.Contains("DisabledAddons=Other")||
           output!=ReShadeSettings.ReShade(output))throw new Exception("ReShade settings merge");
        const string config="""{"$type":"Lightwarden.Configuration, Lightwarden","DlssControls":true,"PostBeforeUi":false,"HdrOwn":true,"Keep":42}""";
        var profile=LightwardenConfig.Profile(config,out var warning);
        if(!profile.Contains("\"Keep\": 42")||warning.Length==0||profile!=LightwardenConfig.Profile(profile,out var clear)||clear!="")
            throw new Exception("Lightwarden profile");
        Console.WriteLine("PASS Lightwarden profile and ReShade idempotent merge");
        if(Environment.GetEnvironmentVariable("LW_FIXTURES") is not {Length:>0} dir)return;
        var root=Directory.CreateTempSubdirectory();
        try{
            var game=root.CreateSubdirectory("game").FullName;
            var sodium=root.CreateSubdirectory("pluginConfigs/SodiumXIV").FullName;
            var plugins=root.CreateSubdirectory("installedPlugins").FullName;
            var ini=Path.Combine(game,"ReShade.ini");
            var settings=Path.Combine(root.FullName,"pluginConfigs","Lightwarden.json");
            File.WriteAllText(Path.Combine(game,"ffxiv_dx11.exe"),"");
            File.WriteAllText(ini,input);
            File.WriteAllText(settings,config);
            var setup=new LightwardenSetup(game,sodium);
            var handler=new Fixture(dir);
            using var http=new HttpClient(handler);
            void Install(bool loaded=false)=>setup.Install(http,false,()=>loaded,_=>{},ReShadeSettings.Apply,CancellationToken.None).GetAwaiter().GetResult();
            void Unchanged(){
                if(File.ReadAllText(ini)!=input||File.ReadAllText(settings)!=config||setup.Inspect().Files!=0||Directory.EnumerateDirectories(plugins).Any())
                    throw new Exception("partial install");
            }
            handler.Corrupt=true;
            try{Install();throw new Exception("accepted corrupt zip");}catch(InvalidDataException){}
            handler.Corrupt=false;
            Unchanged();
            var rest=Path.Combine(game,"ReShadeEffectShaderToggler.addon64");
            File.WriteAllText(rest,"test");
            try{Install();throw new Exception("ignored REST");}catch(InvalidOperationException){}
            File.Delete(rest);
            try{Install(true);throw new Exception("edited live profile");}catch(IOException){}
            Unchanged();
            var conflict=Path.Combine(game,"Lightwarden.addon64");
            File.WriteAllText(conflict,"local");
            try{Install();throw new Exception("overwrote local add-on");}catch(IOException){}
            if(File.ReadAllText(conflict)!="local")throw new Exception("changed add-on");
            File.Delete(conflict);
            var blocked=Directory.CreateDirectory(Path.Combine(game,"reshade-shaders","Shaders","Lightwarden_Finish.fx"));
            try{Install();throw new Exception("accepted directory");}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
            Unchanged();
            blocked.Delete();
            try{
                setup.Install(http,false,()=>false,_=>{},(_,_)=>throw new IOException("helper unavailable"),CancellationToken.None).GetAwaiter().GetResult();
                throw new Exception("ignored helper failure");
            }catch(IOException){}
            if(File.ReadAllText(ini)!=input||File.ReadAllText(settings)!=config||setup.Inspect().Files!=0||
               Directory.EnumerateFiles(plugins,"*",SearchOption.AllDirectories).Any())throw new Exception("setup rollback");
            Install();
            Install();
            if(!setup.Inspect().Complete||File.ReadAllText(ini)!=output||File.ReadAllText(settings)!=profile||
               Directory.GetFiles(setup.Backups,"*",SearchOption.AllDirectories).Length!=3)throw new Exception("repair");
            using var zip=ZipFile.OpenRead(Path.Combine(dir,"latest.zip"));
            using var expected=zip.GetEntry("Lightwarden.dll")!.Open();
            using var dll=File.OpenRead(Directory.GetFiles(plugins,"Lightwarden.dll",SearchOption.AllDirectories).Single());
            if(!System.Security.Cryptography.SHA256.HashData(expected).SequenceEqual(System.Security.Cryptography.SHA256.HashData(dll)))
                throw new Exception("vendor DLL changed");
            Console.WriteLine("PASS official Lightwarden install, conflict/corruption, rollback, repair, unchanged DLL");
            var clean=root.CreateSubdirectory("fresh").FullName;
            File.WriteAllText(Path.Combine(clean,"ffxiv_dx11.exe"),"");
            var fresh=new LightwardenSetup(clean,sodium);
            using var resource=typeof(LightwardenSetup).Assembly.GetManifestResourceStream("SodiumLight.zip");
            if(resource==null){
                if(fresh.Inspect().Block=="")throw new Exception("no host in regular build");
                return;
            }
            const LightwardenSetup.Host offer=LightwardenSetup.Host.OfferSodiumLight;
            void InstallHost(LightwardenSetup.Host approved)=>fresh.Install(http,true,()=>false,_=>{},
                (_,_)=>throw new Exception("private install edited ReShade.ini"),CancellationToken.None,approved).GetAwaiter().GetResult();
            if(fresh.Inspect().Mode!=offer)throw new Exception("missing dedicated host option");
            try{InstallHost(LightwardenSetup.Host.ReShade);throw new Exception("missing consent");}catch(IOException){}
            foreach(var name in new[]{"dxgi.dll","d3d11.dll","ReShade64.dll","GShade.ini","SodiumLightPreset.ini","SodiumLightApi.dll"}){
                var path=Path.Combine(clean,name);
                File.WriteAllText(path,"mine");
                try{InstallHost(offer);throw new Exception("ignored existing "+name);}catch(InvalidOperationException){}
                if(File.ReadAllText(path)!="mine"||fresh.Inspect().Files!=0)throw new Exception("changed "+name);
                File.Delete(path);
            }
            InstallHost(offer);
            var result=fresh.Inspect();
            if(result.Mode!=LightwardenSetup.Host.SodiumLight||!result.Complete||File.Exists(Path.Combine(clean,"ReShade.ini")))
                throw new Exception($"dedicated host install {result} {result.Block}");
            InstallHost(result.Mode);
            var foreignIni=Path.Combine(clean,"ReShade.ini");
            var foreignProxy=Path.Combine(clean,"d3d11.dll");
            File.WriteAllText(foreignIni,output);
            File.WriteAllText(foreignProxy,"external");
            var external=fresh.Inspect(new(2,"d3d11.dll"));
            if(external.Mode!=LightwardenSetup.Host.ReShade||!external.Complete||
               !external.ToString().Contains("仅转发 DXGI")||!external.ToString().Contains("d3d11.dll"))
                throw new Exception("active external host routing");
            if(!fresh.Inspect(new(2,"d3d11.dll",true)).Block.Contains("Full Add-On Support")||
               !fresh.Inspect(new(1,"ReShade64.dll",false,true)).Block.Contains("多个")||
               fresh.Inspect(new(3)).Block==""||fresh.Inspect(new(4)).Block==""||fresh.Inspect(new(5)).Block=="")
                throw new Exception("invalid host should block configuration");
            File.Delete(foreignProxy);
            if(fresh.Inspect(new(1)).Mode!=LightwardenSetup.Host.SodiumLight)
                throw new Exception("stale ReShade.ini should not override active host");
            if(fresh.Inspect(new(-2)).Block=="")throw new Exception("legacy host warning");
            File.Delete(foreignIni);
            Console.WriteLine("PASS ReShade precedence, limited add-on warning, multiple hosts and missing API");
            using var hostZip=new ZipArchive(resource);
            foreach(var entry in hostZip.Entries){
                using var stream=entry.Open();
                using var file=File.OpenRead(Path.Combine(clean,entry.Name));
                if(!System.Security.Cryptography.SHA256.HashData(stream).SequenceEqual(System.Security.Cryptography.SHA256.HashData(file)))
                    throw new Exception("corrupt payload "+entry.Name);
            }
            Console.WriteLine("PASS dedicated host opt-in, proxy conflicts, fresh installation and repair");
        }finally{root.Delete(true);}
    }
}
