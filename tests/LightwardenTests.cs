using System.IO.Compression;
using System.IO.MemoryMappedFiles;
using System.Net;

namespace FramePerfect;

internal static class LightwardenTests
{
    private sealed class Fixture(string dir):HttpMessageHandler
    {
        internal bool Corrupt;
        internal int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken){
            Requests++;
            var uri=request.RequestUri!;
            if(uri.Scheme!="https"||uri.Host is not ("github.com" or "raw.githubusercontent.com"))throw new Exception("unofficial URL");
            byte[] data=File.ReadAllBytes(Path.Combine(dir,uri.Segments[^1]));
            if(Corrupt)data[^1]^=1;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(data)});
        }
    }

    static void FrameRequests(){
        const long now=12000;
        using var map=MemoryMappedFile.CreateNew(null,4096);
        using var view=map.CreateViewAccessor();
        void Publish(uint seq,uint flags,long at=now,uint magic=0x464D574C,uint version=1){
            view.Write(0,magic);view.Write(4,version);view.Write(8,seq);
            view.Write(12,flags);view.Write(16,at);
        }
        bool? Read()=>LightFrameProbe.Read(view.SafeMemoryMappedViewHandle,now);
        Publish(2,0x1FFF);
        if(Read()!=true)throw new Exception("ignored Lightwarden frame request");
        Publish(4,0x1FFE);
        if(Read()!=false)throw new Exception("mistook optional FG flags for On");
        foreach(var seq in new uint[]{0,3}){
            Publish(seq,1);
            if(Read()!=null)throw new Exception("accepted incomplete LW update");
        }
        foreach(var at in new long[]{0,now-1501,now+1}){
            Publish(2,1,at);
            if(Read()!=null)throw new Exception("accepted stale LW request");
        }
        Publish(2,1,magic:0x5441574C);
        if(Read()!=null)throw new Exception("accepted Atmos map for FG");
        Publish(2,1,version:2);
        if(Read()!=null)throw new Exception("accepted unknown LW protocol");
        if(!OperatingSystem.IsWindows())return;
        string name=@"Local\SodiumXIV.Test."+Guid.NewGuid().ToString("N");
        using var reader=new LightFrameProbe();
        if(reader.Poll(now-100,()=>true,name))throw new Exception("absent map");
        using(var writer=MemoryMappedFile.CreateNew(name,4096))
        using(var buffer=writer.CreateViewAccessor()){
            buffer.Write(0,0x464D574Cu);buffer.Write(4,1u);
            buffer.Write(8,2u);buffer.Write(12,1u);buffer.Write(16,now);
            int checks=0;
            bool Multiple(){Interlocked.Increment(ref checks);return false;}
            if(reader.Poll(now,Multiple,name)||!SpinWait.SpinUntil(()=>Volatile.Read(ref checks)>0,1000)||
               reader.Poll(now,Multiple,name))throw new Exception("attributed sibling LW request");
            reader.Detach();
            if(!SpinWait.SpinUntil(()=>reader.Poll(now,()=>true,name),1000))throw new Exception("read-only LW map");
            buffer.Write(8,3u);
            if(!reader.Poll(now+1,()=>true,name))throw new Exception("writer mid-update released block");
            buffer.Write(12,2u);buffer.Write(8,4u);
            if(reader.Poll(now+2,()=>true,name))throw new Exception("missed off request");
            if(buffer.ReadUInt32(8)!=4||buffer.ReadUInt32(12)!=2)throw new Exception("modified LW map");
        }
        // The publisher disappeared and reloaded between two plugin scans.
        using(var reloaded=MemoryMappedFile.CreateOrOpen(name,4096))
        using(var buffer=reloaded.CreateViewAccessor()){
            buffer.Write(0,0x464D574Cu);buffer.Write(4,1u);
            buffer.Write(8,6u);buffer.Write(12,1u);buffer.Write(16,now+3);
            if(!SpinWait.SpinUntil(()=>reader.Poll(now+3,()=>true,name),1000))
                throw new Exception("LW reload left a stale FG view");
            reader.Dispose();reader.Dispose();
        }
        using var again=MemoryMappedFile.CreateNew(name,4096);
        Console.WriteLine("PASS Lightwarden FG protocol, freshness, multi-client exclusion, off and detach");
    }

    static void UpgradeFromV1(DirectoryInfo root,string fixtures,HttpClient http,string ini){
        var archive=Path.Combine(fixtures,"Lightwarden-1.208.9.zip");
        if(!File.Exists(archive))return;
        var folder=root.CreateSubdirectory("v1");
        string game=folder.CreateSubdirectory("game").FullName;
        var setup=new LightwardenSetup(game,folder.CreateSubdirectory("pluginConfigs/SodiumXIV").FullName);
        File.WriteAllText(Path.Combine(game,"ffxiv_dx11.exe"),"");
        File.WriteAllText(Path.Combine(game,"ReShade.ini"),ini);
        File.WriteAllText(Path.Combine(game,"d3d11.dll"),"external proxy");
        using(var zip=ZipFile.OpenRead(archive))
            foreach(var name in LightInventory.LegacyResources){
                string target=Path.Combine(game,name);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                zip.Entries.Single(e=>e.FullName.EndsWith("/"+name,StringComparison.Ordinal)).ExtractToFile(target);
            }
        File.Copy(Path.Combine(fixtures,"ReShade.fxh"),Path.Combine(game,LightInventory.Header));
        var newFiles=LightInventory.Resources.Except(LightInventory.LegacyResources).ToArray();
        var before=setup.Inspect();
        if(before is not {Files:14,RequiredFiles:14,Invalid:"",OlderRenderer:true,Upgrade:not null}||
            newFiles.Length!=3||newFiles.Except(before.Upgrade.Additions).Any())
            throw new Exception("incorrect 1.x to 2.x upgrade preview");
        string backup="",action="";
        setup.StageUpgrade(before,http,_=>{},(_,b,a)=>{backup=b;action=a;},default).GetAwaiter().GetResult();
        if(newFiles.Any(n=>File.Exists(Path.Combine(game,n))))throw new Exception("early resource install");
        LightUpgrade.Apply(game,backup,action);
        setup.ForgetHashes();
        var upgraded=setup.Inspect();
        if(upgraded is not {Complete:true,Files:17,RequiredFiles:17,Upgrade:null}||upgraded.LocalVersion!=setup.Version||
            Directory.EnumerateFiles(game,"amd_fidelityfx_*.dll",SearchOption.AllDirectories).Any())
            throw new Exception("2.2.3 upgrade incomplete");
        setup.Inventory().Remove(folder.CreateSubdirectory("remove").FullName);
        setup.ForgetHashes();
        if(newFiles.Any(n=>File.Exists(Path.Combine(game,n)))||
            setup.Inspect() is not {LocalVersion:"1.208.9",Files:14,RequiredFiles:14,Invalid:""})
            throw new Exception("1.x rollback lost original files");
        Console.WriteLine($"PASS official 1.208.9 to {setup.Version} upgrade, 14 to 17 resources, no LW upscaler and rollback");
    }

    static void Controls(){
        using(var map=MemoryMappedFile.CreateNew(null,416))
        using(var view=map.CreateViewAccessor()){
            view.Write(0,0x584C5753);
            if(ReShadeDepth.Attach(map.CreateViewAccessor())!=null)throw new Exception("old controller accepted");
            view.Write(360,1);
            using(var depth=ReShadeDepth.Attach(map.CreateViewAccessor())!){
                depth.Publish(4,42,1530,861,2560,1440);
                if(view.ReadInt32(364)!=2||view.ReadInt64(368)!=4||view.ReadInt64(376)!=42||
                   view.ReadInt64(384)==0||view.ReadInt32(392)!=1530||view.ReadInt32(396)!=861||
                   view.ReadInt32(400)!=2560||view.ReadInt32(404)!=1440)throw new Exception("depth frame layout");
                depth.Publish(4,42,2560,1440,2560,1440);
                if(view.ReadInt32(364)!=0)throw new Exception("stale DLAA depth");
                depth.Publish(4,42,1280,861,2560,1440);
                if(view.ReadInt32(364)!=0)throw new Exception("bad aspect ratio");
                depth.Publish(4,42,1280,720,2560,1440);
                if(view.ReadInt32(364)!=4)throw new Exception("depth sequence reuse");
                if(depth.MotionStatus!="控制组件不支持运动校正")throw new Exception("legacy controller motion");
            }
            if(view.ReadInt32(364)!=0)throw new Exception("stale depth on unload");
        }
        using(var map=MemoryMappedFile.CreateNew(null,432))
        using(var view=map.CreateViewAccessor()){
            view.Write(0,0x584C5753);
            view.Write(360,1);
            // A page-rounded mapping alone does not advertise motion support.
            view.Write(416,99L);
            using(var old=ReShadeDepth.Attach(map.CreateViewAccessor())!){
                old.Publish(4,42,1530,861,2560,1440,43);
            }
            if(view.ReadInt64(416)!=99)throw new Exception("legacy tail overwritten");
            view.Write(412,1);
            using(var depth=ReShadeDepth.Attach(map.CreateViewAccessor())!){
                depth.Publish(4,42,1530,861,2560,1440,43);
                view.Write(408,6);view.Write(424,1);
                if(view.ReadInt64(416)!=43||depth.Status!="ReShade 未提供场景深度"||depth.MotionStatus!="已对齐")
                    throw new Exception("independent motion correction");
                depth.Publish(4,42,1530,861,2560,1440);
                if(view.ReadInt64(416)!=0)throw new Exception("stale motion on mismatch");
                depth.Publish(4,42,1280,720,2560,1440,44);
                view.Write(408,7);view.Write(424,7);
                if(depth.Status!="ReShade 特效已关闭"||depth.MotionStatus!=depth.Status)throw new Exception("FX disabled");
            }
            if(view.ReadInt32(364)!=0||view.ReadInt32(408)!=0||view.ReadInt64(416)!=0||view.ReadInt32(424)!=0)
                throw new Exception("stale motion on unload");
        }
        Console.WriteLine("PASS ReShade depth and motion handoff, resize, full scale, legacy controller and unload");
        var temp=Directory.CreateTempSubdirectory();
        try{
            string path=Path.Combine(temp.FullName,"LightLook.json");
            if(LightLook.Load(path).MasterEnabled)throw new Exception("new install enabled LW");
            File.WriteAllText(path,"""{"Enabled":true,"Managed":true}""");
            var look=LightLook.Load(path);
            if(look.MasterEnabled)throw new Exception("old installer enabled LW");
            look.Style(2);
            var share=look.Export();
            var imported=LightLook.Load(path);
            imported.Import(share);
            if(imported.Export()!=share)throw new Exception("basic LW clipboard");
            foreach(string invalid in new[]{"[SodiumNR]\nNRStyle=1","SodiumXIV.LightLook/1:{}"}){
                try {imported.Import(invalid);throw new Exception("bad basic LW accepted");}
                catch(InvalidDataException){}
                if(imported.Export()!=share)throw new Exception("basic LW partial import");
            }
            var bloom=LightLook.All.Single(x=>x.Key=="Bloom.LW_ConvBloom");
            look.Set(bloom,1);
            if(look.Current["Bloom.LW_ConvBloom_Light"]!=0)throw new Exception("double bloom");
            look.Slots[0]=new(look.Current);
            look.MasterEnabled=true;
            look.Save(path);
            var restored=LightLook.Load(path);
            if(!restored.MasterEnabled||restored.Slots[0]!["DoF.Lightwarden_DoF"]!=1||LightLook.Effects!=51)
                throw new Exception("look save");
            restored.MasterEnabled=false;
            restored.Save(path);
            restored=LightLook.Load(path);
            if(restored.MasterEnabled||restored.Slots[0]!["DoF.Lightwarden_DoF"]!=1)
                throw new Exception("master off did not persist or lost preset");
            using(var channel=MemoryMappedFile.CreateNew(null,360))
            using(var view=channel.CreateViewAccessor()){
                view.Write(56,1); // older dedicated controller starts with the preset active
                int last=0;
                for(int i=0;i<32;i++){
                    last=LightMaster.Publish(view,false,false,3,false,last);
                    if(view.ReadInt32(56)!=2)throw new Exception("LW cold boot / off");
                    last=LightMaster.Publish(view,false,true,3,true,last);
                    if(view.ReadInt32(56)!=1)throw new Exception("LW resume");
                }
                LightMaster.Release(view,false,last,false);
                if(view.ReadInt32(56)!=2)throw new Exception("LW unloaded enabled");
                LightMaster.Release(view,false,2,true);
                if(view.ReadInt32(56)!=0)throw new Exception("LW standalone handoff");
                view.Write(56,42);
                last=LightMaster.Publish(view,true,false,3,false,0);
                if(view.ReadInt32(320)!=2||view.ReadInt64(344)==0)throw new Exception("user filter isolation");
                last=LightMaster.Publish(view,true,true,3,true,last);
                if(view.ReadInt32(320)!=11)throw new Exception("combined filters");
                last=LightMaster.Publish(view,true,false,1,false,last);
                if(view.ReadInt32(320)!=2)throw new Exception("user filters lost");
                LightMaster.Release(view,true,last,false);
                if(view.ReadInt32(320)!=0||view.ReadInt32(56)!=42)throw new Exception("shared host changed");
            }
            Console.WriteLine("PASS Lightwarden master, migration, 32 toggles, saved off, external isolation and handoff");
            using var game=MemoryMappedFile.CreateNew(null,4096);
            using var control=MemoryMappedFile.CreateNew(null,320);
            using var b=game.CreateViewAccessor();
            using var c=control.CreateViewAccessor();
            c.Write(0,0x584C5753);
            c.Write(4,LightLook.Layout);
            b.Write(48,Environment.TickCount64);
            b.Write(56,3);
            b.Write(256+3748,0x401);
            b.Write(40,Environment.TickCount64);
            try{using var bad=new LightLink(control,game,1);throw new Exception("stole foreign heartbeat");}catch(IOException){}
            b.Write(40,0L);
            using(var link=new LightLink(control,game,1)){
                restored.Current["GI"]=1;
                link.Tick(restored,true,1.2f,1.6f,.1f,2);
                var first=c.ReadInt32(8);
                if(first==0||(first&1)!=0||c.ReadInt32(12)!=51||c.ReadInt64(32)!=1||
                    b.ReadInt32(12)!=2||b.ReadSingle(64)!=1.2f||b.ReadInt32(56)!=3||
                    b.ReadInt32(256+152)!=1||b.ReadInt32(256+3744)!=31||link.Post!=0x401)
                    throw new Exception("bridge publish");
                link.Tick(restored,false,1.3f,1.6f,.1f,0);
                if(c.ReadInt32(8)!=first||b.ReadSingle(64)!=1.3f)throw new Exception("unexpected republish");
                link.Suspend(restored,true);
                if(b.ReadInt64(40)!=0||b.ReadInt64(304)!=0||c.ReadInt64(16)==0)throw new Exception("suspended heartbeat");
                for(int i=0;i<LightLook.Effects;i++)
                    if(LightLook.All[i].Kind=='T'&&c.ReadSingle(64+i*4)!=0)throw new Exception("residual technique");
                link.Tick(restored,true,1.3f,1.6f,.1f,0);
                if(b.ReadInt64(40)==0||c.ReadSingle(64+4*Array.IndexOf(LightLook.All,bloom))!=1)throw new Exception("lost preset");
                b.Write(8,100);
                b.Write(40,42L);
                try{link.Tick(restored,true,0,0,0,0);throw new Exception("foreign control ignored");}catch(IOException){}
            }
            if(c.ReadInt64(16)!=0||b.ReadInt64(40)!=42)throw new Exception("ownership on detach");
            b.Write(40,0L);b.Write(256+48,0L);
            using(var link=new LightLink(control,game,1))link.Tick(look,true,0,0,0,0);
            if(b.ReadInt64(40)!=0||b.ReadInt64(304)!=0)throw new Exception("unload heartbeat");
            c.Write(4,123);
            try{using var bad=new LightLink(control,game,1);throw new Exception("bad ABI");}catch(InvalidDataException){}
            Console.WriteLine("PASS LightLook presets, scene inputs, protocol, hand-off and disposal");
        }finally{temp.Delete(true);}
    }

    static void ControllerUpdate(){
        var status=new LightwardenSetup.Status(LightInventory.Resources.Length,true,true,"","",LightwardenSetup.Host.ReShade,new(),false){
            OldController=true,OlderRenderer=true,Upgrade=new LightUpgrade(false)
        };
        if(!status.CanUpdateController||(status with {Newer=true}).CanUpdateController||
            (status with {Block="冲突"}).CanUpdateController||(status with {OldController=false}).CanUpdateController||
            (status with {Invalid=LightInventory.Control}).CanUpdateController)
            throw new Exception("controller update eligibility");
        var root=Directory.CreateTempSubdirectory();
        try{
            var game=root.CreateSubdirectory("game").FullName;
            var setup=new LightwardenSetup(game,root.CreateSubdirectory("pluginConfigs/SodiumXIV").FullName);
            var backup=Directory.CreateDirectory(Path.Combine(setup.Backups,"20261224-190000-0001")).FullName;
            var target=Path.Combine(game,LightInventory.Control);
            var source=Path.Combine(backup,"controller.new");
            var ini=Path.Combine(game,"ReShade.ini");
            File.WriteAllText(ini,"custom");
            File.WriteAllText(target,"old");
            File.WriteAllText(source,"new");
            var before=LightInventory.Hash(target);
            var after=LightInventory.Hash(source);
            var inventory=setup.Inventory();
            inventory.Track(LightInventory.Control,true,before);
            inventory.Save();
            void Apply()=>LightUpgrade.ApplyController(game,backup,before,after);
            void Reject(){
                try{Apply();throw new Exception("controller replaced despite drift");}
                catch(IOException){}
                if(setup.Inventory().Expected(LightInventory.Control)!=before)throw new Exception("early manifest update");
            }
            File.WriteAllText(target,"player edit");
            Reject();
            if(File.ReadAllText(target)!="player edit")throw new Exception("overwritten controller");
            File.WriteAllText(target,"old");
            File.WriteAllText(source,"tampered");
            Reject();
            File.WriteAllText(source,"new");
            using(File.OpenRead(target))Reject();
            Apply();
            if(File.ReadAllText(target)!="new"||File.ReadAllText(Path.Combine(backup,"controller.old"))!="old"||
               setup.Inventory().Expected(LightInventory.Control)!=after||!setup.Inventory().Owns(LightInventory.Control)||
               File.ReadAllText(ini)!="custom")throw new Exception("controller update transaction");
            Console.WriteLine("PASS automatic controller update, renderer independence, file drift, locking, backup and manifest");
        }finally{root.Delete(true);}
    }

    static void UpgradeRollback(){
        var root=Directory.CreateTempSubdirectory();
        try{
            var game=root.CreateSubdirectory("game").FullName;
            var sodium=root.CreateSubdirectory("pluginConfigs/SodiumXIV").FullName;
            var setup=new LightwardenSetup(game,sodium);
            var backup=Path.Combine(setup.Backups,"20261217-230000-0001");
            var ini=Path.Combine(game,"ReShade.ini");
            string PathInGame(string name)=>Path.Combine(game,name);
            string New(string name)=>Path.Combine(backup,"new",name);
            void Write(string path,string text){
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path,text);
            }
            var files=LightInventory.Resources.Append(LightInventory.Header).ToArray();
            var plan=new LightUpgrade(false);
            for(int i=0;i<files.Length;i++){
                string name=files[i],path=PathInGame(name);
                if(i!=1)Write(path,"prior "+name);
                var before=i==1?"":LightInventory.Hash(path);
                if(i<3)Write(New(name),"new "+name);
                plan.Files.Add((name,before,i<3?LightInventory.Hash(New(name)):before));
            }
            string action=plan.Save(backup);
            void Apply()=>LightUpgrade.Apply(game,backup,action);
            void CheckPrior(){
                foreach(var f in plan.Files){
                    string path=PathInGame(f.Name);
                    if((File.Exists(path)?LightInventory.Hash(path):"")!=f.Before)throw new Exception("partial upgrade "+f.Name);
                }
                if(setup.Inventory().Exists)throw new Exception("partial manifest");
            }
            File.AppendAllText(Path.Combine(backup,"upgrade.plan"),"tamper");
            try{Apply();throw new Exception("tampered plan");}catch(InvalidDataException){}
            plan.Save(backup);
            // Fail after replacing existing assets AND adding a missing file.
            Write(ini,"[GENERAL]\n[GENERAL]\n");
            try{Apply();throw new Exception("invalid INI accepted");}catch(InvalidDataException){}
            CheckPrior();
            backup=Path.Combine(setup.Backups,"20261217-230000-0002");
            foreach(var name in files.Take(3))Write(New(name),"new "+name);
            plan.Save(backup);
            string config="[GENERAL]\n[ADDON]\nDisabledAddons=Generic Depth,Other\n";
            Write(ini,config);
            Apply();
            if(plan.Files.Any(f=>LightInventory.Hash(PathInGame(f.Name))!=f.After)||File.ReadAllText(ini).Contains("Generic Depth"))
                throw new Exception("upgrade not committed");
            var previous=Path.Combine(backup,"previous",files[0]);
            Write(previous,"changed backup");
            try{setup.Inventory().Remove(root.CreateSubdirectory("bad-remove").FullName);throw new Exception("restored edited backup");}catch(IOException){}
            if(plan.Files.Any(f=>LightInventory.Hash(PathInGame(f.Name))!=f.After))throw new Exception("partial removal");
            Write(previous,"prior "+files[0]);
            setup.Inventory().Remove(root.CreateSubdirectory("remove").FullName);
            CheckPrior();
            if(File.ReadAllText(ini)!=config)throw new Exception("failed to restore INI");
            Console.WriteLine("PASS Lightwarden upgrade transaction, late failure rollback, backup tamper and uninstall");
        }finally{root.Delete(true);}
    }

    // An installed dxgi.dll is only replaced through a confirmed plan. The
    // host settings next to it are never part of a replacement.
    static void HostUpgrade(){
        var source=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"../../../../Dev/SodiumLight/prepare.py"));
        if(!source.Contains($"#define VERSION_BUILD {LightwardenSetup.HostBuild}\n")&&
           !source.Contains($"#define VERSION_BUILD {LightwardenSetup.HostBuild}\r\n"))throw new Exception("HostBuild does not match prepare.py");
        var root=Directory.CreateTempSubdirectory();
        try{
            var game=root.CreateSubdirectory("game").FullName;
            var setup=new LightwardenSetup(game,root.CreateSubdirectory("pluginConfigs/SodiumXIV").FullName);
            void Write(string path,string text){
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path,text);
            }
            string Installed(string name)=>File.ReadAllText(Path.Combine(game,name));
            var kept=LightInventory.Resources.Append(LightInventory.Header).ToArray();
            foreach(var name in kept.Concat(LightInventory.HostBinaries))Write(Path.Combine(game,name),"old "+name);
            const string settings="[GENERAL]\nPresetPath=mine\n";
            Write(Path.Combine(game,"SodiumLight.ini"),settings);
            (string Backup,string Action) Stage(string id,params string[] replaced){
                var backup=Path.Combine(setup.Backups,"20261224-180000-"+id);
                var plan=new LightUpgrade(true);
                foreach(var name in kept.Concat(replaced)){
                    var before=LightInventory.Hash(Path.Combine(game,name));
                    var next=Path.Combine(backup,"new",name);
                    if(replaced.Contains(name))Write(next,"new "+name);
                    plan.Files.Add((name,before,replaced.Contains(name)?LightInventory.Hash(next):before));
                }
                Directory.CreateDirectory(backup);
                return(backup,plan.Save(backup));
            }
            var bad=Stage("0001","SodiumLight.ini");
            try{LightUpgrade.Apply(game,bad.Backup,bad.Action);throw new Exception("replaced host settings");}catch(InvalidDataException){}
            if(Installed("SodiumLight.ini")!=settings)throw new Exception("changed host settings");
            var good=Stage("0002",LightInventory.HostBinaries);
            // Another client still holds the proxy: nothing may change.
            using(File.Open(Path.Combine(game,"dxgi.dll"),FileMode.Open,FileAccess.Read,FileShare.Read)){
                try{LightUpgrade.Apply(game,good.Backup,good.Action);throw new Exception("replaced a loaded host");}
                catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
            }
            if(LightInventory.HostBinaries.Any(name=>Installed(name)!="old "+name)||setup.Inventory().Exists)throw new Exception("partial host upgrade");
            good=Stage("0003",LightInventory.HostBinaries);
            LightUpgrade.Apply(game,good.Backup,good.Action);
            if(LightInventory.HostBinaries.Any(name=>Installed(name)!="new "+name||!setup.Inventory().Manages(name))||
               !Installed("SodiumLight.ini").Contains("PresetPath=mine"))throw new Exception("host upgrade");
            setup.Inventory().Remove(root.CreateSubdirectory("remove").FullName);
            if(LightInventory.HostBinaries.Any(name=>Installed(name)!="old "+name)||Installed("SodiumLight.ini")!=settings)
                throw new Exception("host upgrade not reversible");
            Console.WriteLine("PASS SodiumLight host upgrade, locked proxy, preserved settings and revert");
        }finally{root.Delete(true);}
    }

    internal static void Run(){
        FrameRequests();
        ControllerUpdate();
        UpgradeRollback();
        HostUpgrade();
        Controls();
        if(LightProbe.PollIntervalMs(false,false)!=2500||LightProbe.PollIntervalMs(true,false)!=2500||
           LightProbe.PollIntervalMs(false,true)!=2500||LightProbe.PollIntervalMs(true,true)!=10000)
            throw new Exception("LightProbe poll intervals");
        if(OperatingSystem.IsWindows()){
            using var self=System.Diagnostics.Process.GetCurrentProcess();
            var exe=Path.GetFileName(Environment.ProcessPath!);
            if(!LightProbe.IsSingleProcess(exe,self.Id)||LightProbe.IsSingleProcess(exe,self.Id+1)||
               LightProbe.IsSingleProcess("nonexistent_sodium_probe.exe",self.Id))
                throw new Exception("LightProbe single-process check");
            if(LightProbe.IsOwnVisibleWindow(0,self.Id))throw new Exception("LightProbe zero hwnd");
            var host=LightwardenHost.Capture();
            if(host.Route<-2)throw new Exception("LightwardenHost capture route");
        }
        Console.WriteLine("PASS LightProbe single-process, poll interval and LightwardenHost capture");
        var ready=new LightwardenSetup.Status(LightInventory.Resources.Length,true,true,"","",LightwardenSetup.Host.ReShade,new(),false);
        var waiting=ready with { Configured=false };
        if(!waiting.Guidance(true,true).Contains("完整退出游戏")||
            !(waiting with { MissingControls=true }).Guidance(true,true).Contains("先补齐")||
            !waiting.Guidance(false,true).Contains("安装或修复")||
            !(ready with { InstalledThisSession=true }).Guidance(false,true).Contains("完整退出游戏")||
            !ready.Guidance(false,true).Contains("ReShade 未加载")||
            !(ready with {Live=new(-1,"dxgi.dll")}).Guidance(false,true).Contains("/sodium report")||
            ready.Guidance(false,false)!=""||(waiting with { Block="冲突" }).Guidance(true,true)!="冲突")
            throw new Exception("Lightwarden installation guidance");
        Console.WriteLine("PASS Lightwarden installation and restart guidance");
        const string input="[ADDON]\r\nDisabledAddons=Other\r\n[GENERAL]\r\nEffectSearchPaths=.\\,D:\\MyShaders\r\nPreprocessorDefinitions=X=7,RESHADE_DEPTH_INPUT_IS_REVERSED=0\r\n[Other]\r\nPerformanceMode=1\r\n";
        var output=ReShadeSettings.ReShade(input);
        if(!output.Contains("X=7,RESHADE_DEPTH_INPUT_IS_REVERSED=1")||!output.EndsWith("[Other]\r\nPerformanceMode=1\r\n")||
           !output.Contains(@"D:\MyShaders,.\reshade-shaders\Shaders")||!output.Contains("DisabledAddons=Other")||
           output!=ReShadeSettings.ReShade(output))throw new Exception("ReShade settings merge");
        const string config="""{"$type":"Lightwarden.Configuration, Lightwarden","DlssControls":true,"DlssHook":true,"DlssSizeLive":true,"DlssOnLight":true,"GposeKeepSize":true,"FsrOn":true,"PostBeforeUi":false,"HdrOwn":true,"Keep":42}""";
        var profile=LightwardenConfig.Profile(config,out var warning);
        using(var parsed=System.Text.Json.JsonDocument.Parse(profile))
            foreach(var key in new[]{"DlssControls","DlssHook","DlssSizeLive","DlssOnLight","GposeKeepSize","FsrOn"})
                if(parsed.RootElement.GetProperty(key).GetBoolean())throw new Exception("LW still controls "+key);
        if(!profile.Contains("\"Keep\": 42")||!profile.Contains("\"HdrOwn\": true")||warning.Length==0||profile!=LightwardenConfig.Profile(profile,out var clear)||clear!="")
            throw new Exception("Lightwarden profile");
        const string hdr="""{"$type":"Lightwarden.Configuration, Lightwarden","HdrOwn":true,"HdrDeepBackBuffer":true,"HdrOutput":true}""";
        if(LightwardenConfig.Profile(hdr,out var hdrWarning)!=hdr||hdrWarning!="")throw new Exception("Lightwarden HDR was changed");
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
            var setup=new LightwardenSetup(game,sodium,useControls:false);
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
            var unrelatedFile=Path.Combine(game,"REST-Client.addon64");
            File.WriteAllText(unrelatedFile,"test");
            if(setup.Inspect() is not {Block:"",AddonHint:"需停用 · ReShadeEffectShaderToggler.addon64"})
                throw new Exception("REST preview");
            const string unrelated="Other,, Name@other.addon64,Lightwarden Tools,Lightwarden@other.addon64";
            var mixed=input.Replace("=Other","="+unrelated+",Generic Depth,Old@Lightwarden.addon64,@SodiumLightControl.addon64");
            var plan=ReShadeAddons.Check(game,mixed,false,true);
            if(plan.Enable.Count!=3||plan.Disable.Count!=1||!plan.Render().Contains(unrelated+",ReShadeEffectShaderToggler@")||
                ReShadeAddons.Check(game,plan.Render(),false,true).Pending||
                ReShadeAddons.Check(game,mixed,true,false).Enable.Count!=2||
                ReShadeAddons.Check(game,mixed,true,false).Disable.Count!=0)
                throw new Exception("required, disabled, escaped, dedicated, or lookalike add-ons");
            var noSection="[GENERAL]\n[OTHER]\nDisabledAddons=Generic Depth\n";
            var withSection=ReShadeAddons.Check(game,noSection,false,true);
            if(withSection.Enable.Count!=0||ReShadeAddons.Restore(noSection,withSection.Render(),withSection.Render())!=noSection)
                throw new Exception("unrelated section");
            try{ReShadeAddons.Check(game,input+"[ADDON]\n",false,true);throw new Exception("duplicate ADDON");}catch(InvalidDataException){}
            try{ReShadeAddons.Check(game,input.Replace("=Other","=Other\r\nAddonPath=Elsewhere"),false,true);throw new Exception("unexpected add-on path");}catch(InvalidDataException){}
            File.Delete(rest);
            File.Delete(unrelatedFile);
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
            handler.Requests=0;
            Install();
            if(handler.Requests!=0)throw new Exception("redownloaded complete LW");
            if(setup.Inspect() is not {Files:17,RequiredFiles:17}||
                !Directory.EnumerateFiles(plugins,"Lightwarden.files.json",SearchOption.AllDirectories).Any()||
                Directory.EnumerateFiles(game,"amd_fidelityfx_*.dll",SearchOption.AllDirectories).Any())
                throw new Exception("LW 2.x inventory or extra upscaler payload");
            if(!setup.Inspect().Complete||File.ReadAllText(ini)!=output||File.ReadAllText(settings)!=profile||
               Directory.GetFiles(setup.Backups,"*",SearchOption.AllDirectories).Length!=3)throw new Exception("repair");
            // Formatting differences in this shared file must not trigger a
            // same-version upgrade. Real edits still require explicit consent.
            string header=Path.Combine(game,LightInventory.Header);
            byte[] originalHeader=File.ReadAllBytes(header);
            var lf=File.ReadAllText(header);
            var crlf=lf.ReplaceLineEndings("\r\n");
            foreach(var text in new[]{crlf,"\uFEFF"+lf,"\uFEFF"+crlf}){
                File.WriteAllText(header,text);
                setup.ForgetHashes();
                if(setup.Inspect() is not {Complete:true,Upgrade:null,Invalid:""}||
                   File.ReadAllText(header)!=text.TrimStart('\uFEFF'))throw new Exception("shared header false positive");
            }
            File.WriteAllText(header,crlf+"#define CUSTOM 1\n");
            setup.ForgetHashes();
            var repair=setup.Inspect();
            if(repair.Invalid!="ReShade.fxh"||repair.Upgrade==null||repair.VersionUpgrade||
               !repair.Upgrade.Replacements.SequenceEqual(new[]{LightInventory.Header}))
                throw new Exception("shared header repair not isolated");
            var editedHeader=File.ReadAllBytes(header);
            string repairBackup="",repairAction="";
            setup.StageUpgrade(repair,http,_=>{},(_,folder,action)=>{repairBackup=folder;repairAction=action;},
                CancellationToken.None).GetAwaiter().GetResult();
            if(!File.ReadAllBytes(header).SequenceEqual(editedHeader))throw new Exception("edited shared file written early");
            LightUpgrade.Apply(game,repairBackup,repairAction);
            setup.ForgetHashes();
            if(!File.ReadAllBytes(header).SequenceEqual(originalHeader)||!setup.Inspect().Complete||
               !File.ReadAllBytes(Path.Combine(repairBackup,"previous",LightInventory.Header)).SequenceEqual(editedHeader))
                throw new Exception("same-version header repair or backup failed");
            Console.WriteLine("PASS shared ReShade header LF, CRLF, BOM, real edit and same-version repair");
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
            UpgradeFromV1(root,dir,http,output);
            var integrated=root.CreateSubdirectory("Integrated").FullName;
            var ownDir=Directory.CreateDirectory(Path.Combine(integrated,"pluginConfigs","SodiumXIV")).FullName;
            var ext=Directory.CreateDirectory(Path.Combine(integrated,"game")).FullName;
            File.WriteAllText(Path.Combine(ext,"ffxiv_dx11.exe"),"");
            File.WriteAllText(Path.Combine(ext,"ReShade.ini"),output);
            File.WriteAllText(Path.Combine(ext,"d3d11.dll"),"external proxy");
            var own=new LightwardenSetup(ext,ownDir);
            own.Install(http,false,()=>false,_=>{},ReShadeSettings.Apply,CancellationToken.None).GetAwaiter().GetResult();
            var controller=Path.Combine(ext,LightwardenSetup.Controller);
            if(!own.Inspect().Complete||!File.Exists(controller)||Directory.Exists(Path.Combine(integrated,"installedPlugins"))||
               File.Exists(Path.Combine(ext,"dxgi.dll")))throw new Exception("independent installation");
            File.Delete(controller);
            own.AddControls();
            if(!own.Inspect().Complete)throw new Exception("offline upgrade");
            try{own.AddControls();throw new Exception("overwrote existing controller");}catch(IOException){}
            Console.WriteLine("PASS independent Lightwarden controls with external ReShade and offline upgrade");
            // Report 90c64d3f: all resources present, only the system DXGI/D3D11 loaded.
            var orphan=root.CreateSubdirectory("orphan").FullName;
            var orphanSetup=new LightwardenSetup(orphan,Directory.CreateDirectory(Path.Combine(root.FullName,"orphan-config","SodiumXIV")).FullName);
            foreach(var name in LightInventory.Resources.Concat(new[]{LightInventory.Header,LightInventory.Control,"ffxiv_dx11.exe","ReShade.ini"})){
                var dest=Path.Combine(orphan,name);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(Path.Combine(ext,name),dest);
            }
            if(!orphanSetup.Inspect().NeedsHost||orphanSetup.Inspect(new(-1,"other.dll")).NeedsHost)
                throw new Exception("stale ReShade.ini or external host detection");
            var proxy=Path.Combine(orphan,"d3d11.dll");
            File.WriteAllText(proxy,"user proxy");
            if(orphanSetup.Inspect().NeedsHost)throw new Exception("ignored proxy on disk");
            File.Delete(proxy);
            handler.Requests=0;
            orphanSetup.Install(http,true,()=>false,_=>{},(_,_)=>throw new Exception("edited external host"),CancellationToken.None,
                LightwardenSetup.Host.OfferSodiumLight).GetAwaiter().GetResult();
            if(handler.Requests!=0||orphanSetup.Inspect() is not {Mode:LightwardenSetup.Host.SodiumLight,Complete:true}||
                File.ReadAllText(Path.Combine(orphan,"ReShade.ini"))!=output)throw new Exception("missing host repair");
            Console.WriteLine("PASS orphan ReShade.ini, external host precedence, offline SodiumLight install with original INI preserved");
            var old=root.CreateSubdirectory("old").FullName;
            var oldGame=Directory.CreateDirectory(Path.Combine(old,"game")).FullName;
            var oldDir=Directory.CreateDirectory(Path.Combine(old,"pluginConfigs","SodiumXIV")).FullName;
            var oldSetup=new LightwardenSetup(oldGame,oldDir);
            foreach(var name in LightInventory.Resources.Append(LightInventory.Header).Append("ffxiv_dx11.exe")){
                var dest=Path.Combine(oldGame,name);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(Path.Combine(ext,name),dest);
            }
            var shared=Path.Combine(oldGame,LightInventory.Header);
            File.WriteAllText(shared,crlf);
            var sharedHash=LightInventory.Hash(shared);
            var legacyRenderer=Path.Combine(oldGame,"Lightwarden.addon64");
            var legacyFx=Path.Combine(oldGame,LightInventory.LegacyResources.Last());
            var oldIni=Path.Combine(oldGame,"ReShade.ini");
            File.WriteAllText(Path.Combine(oldGame,"d3d11.dll"),"external proxy");
            var oldControl=Path.Combine(oldGame,LightInventory.Control);
            File.WriteAllText(oldIni,input);
            File.WriteAllText(legacyRenderer,"MZ"+new string(' ',256)+"Lightwarden add-on 1.208.4: loaded (test)");
            var previous=oldSetup.Inspect();
            if(!previous.VersionUpgrade||previous.LocalVersion!="1.208.4")
                throw new Exception("older renderer must still offer an upgrade");
            File.WriteAllText(legacyRenderer,"legacy renderer");
            File.WriteAllText(legacyFx,"custom shader");
            oldSetup.Manage("adopt",(_,_,_)=>throw new Exception("adopt queued"));
            var preview=oldSetup.Inspect();
            if(preview.Upgrade is not {} migration||migration.Replacements.Length!=2||!migration.Additions.SequenceEqual(new[]{LightInventory.Control}))
                throw new Exception("incomplete migration preview");
            string pending="",operation="";
            void Stage()=>oldSetup.StageUpgrade(preview,http,_=>{},(_,b,a)=>{pending=b;operation=a;},CancellationToken.None).GetAwaiter().GetResult();
            handler.Corrupt=true;
            try{Stage();throw new Exception("bad download accepted");}catch(InvalidDataException){}
            handler.Corrupt=false;
            var cached="Lightwarden-"+oldSetup.Version+".zip";
            File.Copy(Path.Combine(dir,cached),Path.Combine(oldGame,cached));
            handler.Requests=0;
            Stage();
            if(File.ReadAllText(legacyRenderer)!="legacy renderer"||File.Exists(oldControl)||handler.Requests!=0||
                Directory.GetFiles(Path.Combine(pending,"new"),"*",SearchOption.AllDirectories).Length!=3)
                throw new Exception("upgrade wrote early or downloaded a duplicate");
            File.WriteAllText(legacyRenderer,"different");
            try{LightUpgrade.Apply(oldGame,pending,operation);throw new Exception("accepted late changes");}catch(IOException){}
            try{Stage();throw new Exception("stale preview accepted");}catch(IOException){}
            File.WriteAllText(legacyRenderer,"legacy renderer");
            Stage();
            LightUpgrade.Apply(oldGame,pending,operation);
            if(LightInventory.Hash(shared)!=sharedHash)throw new Exception("upgrade rewrote equivalent shared header");
            if(!oldSetup.Inspect().Complete||oldSetup.ManagementState().Restorable!=2||!File.Exists(oldControl)||File.ReadAllText(oldIni)!=output)
                throw new Exception("migration incomplete");
            oldSetup.Inventory().Remove(root.CreateSubdirectory("remove-upgrade").FullName);
            if(File.ReadAllText(legacyRenderer)!="legacy renderer"||File.ReadAllText(legacyFx)!="custom shader"||
                File.Exists(oldControl)||File.ReadAllText(oldIni)!=input)throw new Exception("migration not reversible");
            Console.WriteLine("PASS borrowed LW upgrade, cached archive reuse, corruption, stale consent, controls and revert");
            File.Delete(oldIni);
            File.Delete(Path.Combine(oldGame,"d3d11.dll"));
            preview=oldSetup.Inspect();
            if(preview.Mode!=LightwardenSetup.Host.OfferSodiumLight||preview.Upgrade?.Additions.Contains("dxgi.dll")!=true)
                throw new Exception("host installation missing from upgrade consent");
            Stage();
            LightUpgrade.Apply(oldGame,pending,operation);
            if(oldSetup.Inspect() is not {Complete:true,Mode:LightwardenSetup.Host.SodiumLight}||File.Exists(oldIni))
                throw new Exception("dedicated upgrade failed");
            File.WriteAllText(legacyFx,"later edit");
            oldSetup.Inventory().Remove(root.CreateSubdirectory("remove-private-upgrade").FullName);
            if(File.ReadAllText(legacyRenderer)!="legacy renderer"||File.ReadAllText(legacyFx)!="later edit"||
                File.Exists(oldControl)||LightInventory.Host.Any(name=>File.Exists(Path.Combine(oldGame,name))))
                throw new Exception("private upgrade rollback lost edits");
            Console.WriteLine("PASS old LW with new SodiumLight host, rollback preserves later edits");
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
            // Release builds differ per machine, so age the bundled host itself.
            var hostPath=Path.Combine(clean,"dxgi.dll");
            var currentHost=File.ReadAllBytes(hostPath);
            var agedHost=currentHost.ToArray();
            int info=agedHost.AsSpan().IndexOf(new byte[]{0xBD,0x04,0xEF,0xFE,0,0,1,0});
            if(info<0||BitConverter.ToUInt16(agedHost,info+12)!=LightwardenSetup.HostBuild)throw new Exception("bundled host version");
            agedHost[info+12]--;
            File.WriteAllBytes(hostPath,agedHost);
            fresh.ForgetHashes();
            if(fresh.Inspect() is not {Invalid:"dxgi.dll",Upgrade:null,HostUpgrade:false})throw new Exception("offered to replace an unknown host");
            var owned=fresh.Inventory();
            owned.Track("dxgi.dll",true);
            owned.Save();
            fresh.ForgetHashes();
            var aged=fresh.Inspect();
            if(aged is not {HostUpgrade:true,VersionUpgrade:false,Invalid:"",Block:"",Installed:true}||
               !aged.Upgrade!.Replacements.SequenceEqual(new[]{"dxgi.dll"})||aged.Upgrade.Additions.Length!=0)
                throw new Exception("host upgrade not offered");
            string hostBackup="",hostAction="";
            handler.Requests=0;
            fresh.StageUpgrade(aged,http,_=>{},(_,b,a)=>{hostBackup=b;hostAction=a;},CancellationToken.None).GetAwaiter().GetResult();
            if(!File.ReadAllBytes(hostPath).SequenceEqual(agedHost))throw new Exception("replaced the running host");
            LightUpgrade.Apply(clean,hostBackup,hostAction);
            fresh.ForgetHashes();
            if(handler.Requests!=0||fresh.Inspect() is not {Complete:true,Upgrade:null,HostUpgrade:false}||
               !File.ReadAllBytes(hostPath).SequenceEqual(currentHost)||!fresh.Inventory().Owns("dxgi.dll"))
                throw new Exception("host upgrade incomplete");
            Console.WriteLine("PASS older SodiumLight host upgraded offline, unknown host kept");
            var sodiumIni=Path.Combine(clean,"SodiumLight.ini");
            var sodiumBase=File.ReadAllText(sodiumIni);
            File.AppendAllText(sodiumIni,"\n[ADDON]\nDisabledAddons=Generic Depth,KeepDisabled\n");
            File.WriteAllText(foreignIni,input);
            if(fresh.Inspect() is not {Block:"",Configured:false,AddonHint:"需启用 · Generic Depth"})
                throw new Exception("single add-on guidance");
            fresh.Manage("addons",(g,b,action)=>{
                if(action!="sodium")throw new Exception("targeted wrong host");
                ReShadeSettings.Apply(g,b,true);
            });
            if(!fresh.Inspect().Complete||File.ReadAllText(foreignIni)!=input||!File.ReadAllText(sodiumIni).Contains("DisabledAddons=KeepDisabled"))
                throw new Exception("private host repair");
            File.Delete(foreignIni);
            File.WriteAllText(sodiumIni,sodiumBase);
            var fx=Path.Combine(clean,"reshade-shaders","Shaders","Lightwarden_Finish.fx");
            var api=Path.Combine(clean,"SodiumLightApi.dll");
            var archive=$"Lightwarden-{fresh.Version}.zip";
            File.Copy(Path.Combine(dir,archive),Path.Combine(clean,archive));
            handler.Requests=0;
            File.Delete(api);
            File.Delete(fx);
            if(fresh.Inspect().Complete)throw new Exception("incomplete host");
            InstallHost(result.Mode);
            if(handler.Requests!=0||!fresh.Inspect().Complete)throw new Exception("offline host and archive repair");
            File.WriteAllText(fx,"personal edit");
            if(fresh.Inspect().Installed)throw new Exception("corrupt shader not detected");
            try{InstallHost(result.Mode);throw new Exception("overwrote shader");}catch(IOException){}
            var broken=fresh.ManagementState().Repairable;
            fresh.RepairAsset(broken,http,CancellationToken.None).GetAwaiter().GetResult();
            if(!fresh.Inspect().Complete||handler.Requests!=0||
                !Directory.GetFiles(fresh.Backups,"Lightwarden_Finish.fx",SearchOption.AllDirectories).Any(path=>File.ReadAllText(path)=="personal edit"))
                throw new Exception("offline repair backup");
            File.WriteAllText(fx,"personal edit");
            var profilePath=Path.Combine(clean,"SodiumLightPreset.ini");
            File.AppendAllText(profilePath,";my edits");
            var backup=root.CreateSubdirectory("uninstall").FullName;
            // Force a late error to verify recovery of files already removed.
            File.WriteAllText(Path.Combine(backup,"previous.manifest"),"busy");
            try{fresh.Inventory().Remove(backup);throw new Exception("ignored collision");}catch(IOException){}
            if(!File.Exists(api)||!fresh.Inventory().Exists)throw new Exception("failed uninstall rollback");
            backup=root.CreateSubdirectory("uninstall-success").FullName;
            fresh.Inventory().Remove(backup);
            if(File.Exists(api)||File.Exists(Path.Combine(clean,"dxgi.dll"))||fresh.Inventory().Exists||
                File.ReadAllText(fx)!="personal edit"||!File.ReadAllText(profilePath).EndsWith(";my edits"))throw new Exception("lost edits");
            Console.WriteLine("PASS inventory, integrity checks, local zip reuse, uninstall rollback and modified files");
            var original=Path.Combine(ext,"Lightwarden.addon64");
            var externalIni=Path.Combine(ext,"ReShade.ini");
            // Simulate an installation predating inventory support.
            File.Delete(Directory.GetFiles(ownDir,"*.manifest").Single());
            own.Manage("adopt",(_,_,_)=>throw new Exception("adopt must not stage changes"));
            if(own.Inventory().Created!=0||own.Inventory().Borrowed<15)throw new Exception("existing LW claimed");
            own.Manage("legacy",(_,_,_)=>throw new Exception("unexpected helper"));
            if(own.Inventory().Created!=1||!own.Inventory().Owns(LightwardenSetup.Controller))throw new Exception("unsafe legacy migration");
            File.WriteAllText(externalIni,input);
            handler.Requests=0;
            own.Install(http,true,()=>false,_=>{},ReShadeSettings.Apply,CancellationToken.None).GetAwaiter().GetResult();
            if(handler.Requests!=0||File.ReadAllText(externalIni)!=output)throw new Exception("failed offline adoption");
            File.AppendAllText(externalIni,"UserEdit=true\r\n");
            own.Inventory().Remove(root.CreateSubdirectory("external-remove").FullName);
            if(File.Exists(controller)||!File.Exists(original)||File.ReadAllText(externalIni)!=input+"UserEdit=true\r\n")throw new Exception("borrowed components or ReShade keys");
            Console.WriteLine("PASS adoption, legacy controls, ReShade rollback without losing unrelated edits");
            var names=new[]{"REST.addon","BetterShadows.addon64","KeepUI.addon64",LightInventory.Reno[0],LightInventory.Reno[1]};
            foreach(var name in names)File.WriteAllText(Path.Combine(ext,name),"unchanged");
            File.WriteAllText(externalIni,input.Replace("=Other","=Other,Generic Depth,@Lightwarden.addon64,Keep UI@KeepUI.addon64"));
            own.Install(http,true,()=>false,_=>{},ReShadeSettings.Apply,CancellationToken.None).GetAwaiter().GetResult();
            var configured=File.ReadAllText(externalIni);
            if(!own.Inspect().Complete||!configured.Contains("Keep UI@KeepUI.addon64")||
               names.Any(name=>!configured.Contains("@"+name)||File.ReadAllText(Path.Combine(ext,name))!="unchanged"))
                throw new Exception("install must configure conflicts without moving DLLs");
            File.WriteAllText(externalIni,configured.Replace("=Other","=Other,SodiumXIV Light Controls,UserA"));
            own.Manage("addons",(g,b,action)=>{
                if(action!="configure")throw new Exception("external repair route");
                File.AppendAllText(externalIni,"OnExit=1\r\n");
                ReShadeSettings.Apply(g,b);
            });
            if(!own.Inspect().Complete)throw new Exception("one-click repair");
            File.WriteAllText(externalIni,File.ReadAllText(externalIni).Replace("=Other","=Other,UserB"));
            own.Inventory().Remove(root.CreateSubdirectory("addon-remove").FullName);
            var reverted=File.ReadAllText(externalIni);
            if(!reverted.Contains("Generic Depth")||!reverted.Contains("@Lightwarden.addon64")||!reverted.Contains("SodiumXIV Light Controls")||
                !reverted.Contains("UserA")||!reverted.Contains("UserB")||!reverted.Contains("OnExit=1")||!reverted.Contains("Keep UI@KeepUI.addon64")||
                reverted.Contains("@REST.addon")||reverted.Contains("BetterShadows")||reverted.Contains("renodx-dlss5"))
                throw new Exception("lost changes during add-on rollback: "+reverted);
            Console.WriteLine("PASS selective add-on repair, conflict suppression, late edits and uninstall");
            var reno=Path.Combine(clean,LightInventory.Reno[0]);
            var bridge=Path.Combine(clean,LightInventory.Reno[1]);
            File.WriteAllText(reno,"addon"); File.WriteAllText(bridge,"bridge");
            void Execute(string _,string folder,string action){
                var inv=fresh.Inventory();
                if(action=="remove")inv.Remove(folder);else inv.ToggleReno(action=="pause");
            }
            fresh.Manage("adopt",Execute);
            File.WriteAllText(bridge+LightInventory.Disabled,"other");
            try{fresh.Manage("pause",Execute);throw new Exception("overwrote existing disabled bridge");}catch(IOException){}
            if(!File.Exists(reno)||fresh.Inventory().Paused)throw new Exception("partial RenoDX pause");
            File.Delete(bridge+LightInventory.Disabled);
            fresh.Manage("pause",Execute);
            if(File.Exists(reno)||File.Exists(bridge)||!fresh.Inventory().Paused)throw new Exception("RenoDX pause");
            fresh.Manage("resume",Execute);
            fresh.Manage("pause",Execute);
            fresh.Manage("remove",Execute);
            if(File.ReadAllText(reno)!="addon"||File.ReadAllText(bridge)!="bridge")throw new Exception("RenoDX restore");
            Console.WriteLine("PASS managed RenoDX and bridge conflict rollback, pause, resume and detach");
        }finally{root.Delete(true);}
    }
}
