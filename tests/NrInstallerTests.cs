namespace FramePerfect;

internal static class NrInstallerTests
{
    sealed class Fixture(string? folder):HttpMessageHandler
    {
        internal List<string> Requests=[];
        internal bool Truncate;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            var uri=request.RequestUri!;
            string file=uri.Segments.Last();
            if(file==NrInstaller.NativeArchive.Name
                ? uri.AbsoluteUri!="https://github.com/RankFTW/rhi-repo/releases/download/dlssnr-310.9.16-nvidia/nvngx_dlssnr_310.9.16-nvidia.zip"
                : !uri.AbsoluteUri.StartsWith("https://github.com/FirstMelody/SodiumXIV/releases/download/v0.16.2/"))
                throw new Exception("unexpected NR endpoint");
            Requests.Add(file);
            HttpContent content=Truncate?new ByteArrayContent([1,2,3]):new StreamContent(File.OpenRead(Path.Combine(folder!,file)));
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=content});
        }
    }
    internal static async Task Run(){
        await RuntimeCatalogTests.Run();
        foreach(string card in new[]{"NVIDIA GeForce RTX 2080 Ti","GeForce RTX 3070 Laptop GPU","NVIDIA GeForce RTX 4090"})
            if(NrInstaller.Select(card)!=NrInstaller.Variant.Fp16)throw new Exception(card);
        if(NrInstaller.Select("NVIDIA GeForce RTX 5060 Ti")!=NrInstaller.Variant.Native||
            NrInstaller.Select("AMD Radeon RX 7800 XT")!=NrInstaller.Variant.Unknown||
            NrInstaller.Select("NVIDIA RTX 5000 Ada Generation")!=NrInstaller.Variant.Unknown)
            throw new Exception("wrong NR selection");
        var folder=Environment.GetEnvironmentVariable("NR_FIXTURES");
        var handler=new Fixture(folder){Truncate=true};
        using var client=new HttpClient(handler);
        var temp=Directory.CreateTempSubdirectory();
        var root=Path.Combine(temp.FullName,"SodiumNR");
        string model=Path.Combine(root,NrInstaller.Model),ini=Path.Combine(root,"SodiumNR.ini");
        int verify=0;
        Task Install(NrInstaller.Variant variant,bool accept=false,CancellationToken ct=default,bool repair=false)=>
            NrInstaller.Install(client,root,temp.FullName,variant,accept,_=>{},file=>{
                if(!File.Exists(file))throw new Exception("missing staged model");
                verify++;
            },ct,repair);
        try{
            try{await Install(NrInstaller.Variant.Fp16);throw new Exception("consent skipped");}catch(InvalidOperationException){}
            try{await Install(NrInstaller.Variant.Native,false,new CancellationToken(true));throw new Exception("cancel ignored");}catch(OperationCanceledException){}
            if(handler.Requests.Count!=0)throw new Exception("download before confirmation");
            try{await Install(NrInstaller.Variant.Native);throw new Exception("truncation accepted");}catch(InvalidDataException){}
            if(Directory.EnumerateFileSystemEntries(root).Any())throw new Exception("partial install");
            string marker=Path.Combine(root,NrInstaller.Marker),host=Path.Combine(root,NrInstaller.Host);
            if(NrInstaller.Inspect(root).State!=NrInstaller.State.Missing)throw new Exception("empty NR directory");
            foreach(string path in new[]{marker,model,host})File.WriteAllBytes(path,[]);
            if(NrInstaller.Installed(root)||NrInstaller.Inspect(root).State!=NrInstaller.State.Repair)throw new Exception("zero-byte NR files accepted");
            File.WriteAllText(marker,"1");
            if(NrInstaller.Installed(root))throw new Exception("empty NR bridge accepted");
            File.WriteAllText(host,"damaged");
            File.WriteAllText(model,"partial");
            try{await Install(NrInstaller.Variant.Native,repair:true);throw new Exception("truncated repair");}catch(InvalidDataException){}
            if(File.ReadAllText(host)!="damaged"||File.ReadAllText(model)!="partial")throw new Exception("repair damaged originals");
            foreach(string path in new[]{marker,model,host})File.Delete(path);
            Console.WriteLine("PASS NR GPU selection, consent, cancellation and truncated response cleanup");
            if(string.IsNullOrEmpty(folder))return;
            handler.Truncate=false;
            handler.Requests.Clear();
            await Install(NrInstaller.Variant.Native);
            if(!NrInstaller.Installed(root)||verify!=1||!File.ReadAllText(ini).Contains("NeuralUplift=0")||
                !File.Exists(Path.Combine(root,"SodiumNR-Notices.txt"))||!handler.Requests.SequenceEqual(new[]{NrInstaller.NativeArchive.Name}))
                throw new Exception("native install");
            var current=RuntimeCatalog.Bundled.Nr;
            var staleNative=current with {Native=current.Native with {Version="310.9.1"},Fp16=current.Fp16 with {Version="311.0.0"}};
            if(NrInstaller.Inspect(root,catalog:staleNative).State!=NrInstaller.State.Newer)
                throw new Exception("native compared against FP16");
            File.WriteAllText(ini,"[SodiumNR]\nNeuralUplift=1");
            var oldBridge=Path.Combine(folder,NrInstaller.Host);
            var axes=Path.Combine(root,"directions.bin");
            File.WriteAllText(axes,"keep");
            File.Copy(oldBridge,host,true);
            if(NrInstaller.Inspect(root).State!=NrInstaller.State.Update||
                !NrInstaller.Inspect(root,migrate:true).Loadable||!NrInstaller.Inspect(root,migrate:true).Loadable||
                File.ReadAllText(axes)!="keep"||!File.ReadAllText(ini).EndsWith("=1"))
                throw new Exception("offline bridge migration");
            var migrated=Directory.GetDirectories(root,"backup-*").Single();
            if(!File.ReadAllBytes(Path.Combine(migrated,NrInstaller.Host)).SequenceEqual(File.ReadAllBytes(oldBridge)))
                throw new Exception("v0.16.2 backup missing");
            Console.WriteLine("PASS offline NR bridge migration before startup, backup, profile and calibration");
            handler.Requests.Clear();
            using(var file=File.Open(model,FileMode.Open,FileAccess.ReadWrite)){
                int first=file.ReadByte();file.Position=0;file.WriteByte((byte)(first^1));
            }
            if(NrInstaller.Installed(root))throw new Exception("same-size damaged model accepted");
            File.WriteAllText(marker,"");
            File.WriteAllText(host,"local build");
            try{await Install(NrInstaller.Variant.Native);throw new Exception("implicit replacement");}catch(IOException){}
            await Install(NrInstaller.Variant.Native,repair:true);
            var backup=Directory.GetDirectories(root,"backup-*").Single(d=>d!=migrated);
            if(!NrInstaller.Installed(root)||File.ReadAllText(Path.Combine(backup,NrInstaller.Host))!="local build"||
               !File.Exists(Path.Combine(backup,NrInstaller.Model))||!File.Exists(Path.Combine(backup,NrInstaller.Marker))||
               !File.ReadAllText(ini).EndsWith("=1"))throw new Exception("backup or repair failed");
            Console.WriteLine("PASS NR same-size corruption, repair consent, backup and INI preservation");
            handler.Requests.Clear();
            await Install(NrInstaller.Variant.Native);
            try{await Install(NrInstaller.Variant.Fp16,true);throw new Exception("model overwritten");}catch(IOException){}
            if(handler.Requests.Count!=0||!File.ReadAllText(ini).EndsWith("=1"))throw new Exception("existing profile");
            File.Delete(model);
            if(NrInstaller.Installed(root))throw new Exception("missing model reported installed");
            await Install(NrInstaller.Variant.Fp16,true);
            if(!handler.Requests.SequenceEqual(new[]{NrInstaller.Fp16.Name})||!NrInstaller.Installed(root))throw new Exception("FP16 repair");
            var staleFp16=current with {Fp16=current.Fp16 with {Version="310.9.1"},Native=current.Native with {Version="311.0.0"}};
            if(NrInstaller.Inspect(root,catalog:staleFp16).State!=NrInstaller.State.Newer||
               await NrInstaller.Install(client,root,temp.FullName,NrInstaller.Variant.Fp16,true,_=>{},_=>{},default,true,staleFp16))
                throw new Exception("FP16 compared against native");
            Console.WriteLine("PASS independent native and FP16 versions, no downgrade across model streams");
            File.Move(model,Path.Combine(temp.FullName,NrInstaller.Model));
            await Install(NrInstaller.Variant.Fp16,true);
            if(handler.Requests.Count!=1||!File.Exists(model))throw new Exception("local reuse");
            File.Delete(model);
            File.Move(Path.Combine(temp.FullName,NrInstaller.Model),Path.Combine(temp.FullName,NrInstaller.Fp16.Name));
            File.Move(Path.Combine(root,NrInstaller.Host),Path.Combine(temp.FullName,NrInstaller.Host));
            await Install(NrInstaller.Variant.Fp16,true);
            if(handler.Requests.Count!=1||!NrInstaller.Installed(root))throw new Exception("named release reuse");
            Console.WriteLine("PASS NR native and FP16 release assets, missing model repair, existing settings and local reuse");
            string old=Path.Combine(folder,"nvngx_dlssnr-native-310.8.0.dll");
            File.Copy(old,model,true);
            const string profile="[SodiumNR]\nNRPreset=1\nNeuralUplift=1\nNRIntensity=0.65";
            File.WriteAllText(ini,profile);
            var legacy=NrInstaller.Inspect(root);
            if(legacy.State!=NrInstaller.State.NativeUpgrade||legacy.ModelType!=NrInstaller.Variant.Native||
                !legacy.Message.Contains("310.8.0"))throw new Exception("legacy native model not recognized");
            try{
                await NrInstaller.Install(client,root,temp.FullName,NrInstaller.Variant.Native,false,_=>{},
                    _=>throw new InvalidDataException("invalid signature"),default,repair:true);
                throw new Exception("signature check skipped");
            }catch(InvalidDataException e) when(e.Message=="invalid signature"){}
            if(NrInstaller.Inspect(root)!=legacy||File.ReadAllText(ini)!=profile)throw new Exception("failed upgrade changed profile");
            handler.Requests.Clear();
            await Install(NrInstaller.Variant.Native,repair:true);
            var saved=Directory.GetDirectories(root,"backup-*").Single(d=>d!=backup&&d!=migrated);
            if(!handler.Requests.SequenceEqual(new[]{NrInstaller.NativeArchive.Name})||
               !NrInstaller.Installed(root)||File.ReadAllText(ini)!=profile||
               new FileInfo(Path.Combine(saved,NrInstaller.Model)).Length!=new FileInfo(old).Length)
                throw new Exception("native upgrade or backup failed");
            Console.WriteLine("PASS NR native 310.8.0 to 310.9.16, signature rejection, backup and preset preservation");
        }finally{temp.Delete(true);}
    }
}
