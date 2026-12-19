using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

// Use the Release DLL and the host's shared service interfaces, without a game
// or any live hook targets. Retain service registrations until explicitly removed.
public class Service : DispatchProxy
{
    public required Func<MethodInfo,object?[],object?> Handler;
    protected override object? Invoke(MethodInfo? method, object?[]? args)=>Handler(method!,args!);
}

class Program
{
    static readonly Dictionary<string,object> Registrations=new();
    static string dll="",root="";
    static bool fail,decline,wrongRemoval;
    static bool gameUiHidden,gposing;
    static int saves;
    static object? Handle(MethodInfo method,object?[] args){
        var name=method.Name;
        var result=method.ReturnType;
        switch(name){
            case "get_GameUiHidden":return gameUiHidden;
            case "get_IsGPosing":return gposing;
            case "GetPluginConfigDirectory":return root;
            case "SavePluginConfig":saves++;return null;
            case "get_AssemblyLocation":return new FileInfo(dll);
            case "get_UiBuilder":return Ui??=Proxy(result);
            case "get_InstalledPlugins":{
                var type=result.GetGenericArguments()[0];
                var list=Array.CreateInstance(type,3);
                for(int i=0;i<list.Length;i++){
                    string label=new[]{"Zulu","Disabled","Alpha"}[i];
                    var item=Proxy(type);
                    item.Handler=(m,_)=>m.Name switch {
                        "get_Name"=>label+" Label",
                        "get_InternalName"=>label,
                        "get_IsLoaded"=>label!="Disabled",
                        "get_Version"=>new Version(1,2,3,4),
                        _=>throw new Exception("Unexpected plugin metadata: "+m.Name)
                    };
                    list.SetValue(item,i);
                }
                return list;
            }
            case "AddHandler":
                if(decline && (string)args[0]! =="/sodium")return false;
                Registrations.Add((string)args[0]!,args[1]!);
                return true;
            case "RemoveHandler":
                if(!Registrations.Remove((string)args[0]!))wrongRemoval=true;
                return true;
            case "add_Draw" when fail:throw new InvalidOperationException("simulated Draw registration failure");
        }
        if(name.StartsWith("add_"))Registrations.Add(name[4..],args[0]!);
        if(name.StartsWith("remove_") && Registrations.TryGetValue(name[7..],out var value) && Equals(value,args[0]))
            Registrations.Remove(name[7..]);
        return result.IsValueType&&result!=typeof(void)?Activator.CreateInstance(result):null;
    }
    static object? Ui;
    static Service Proxy(Type type){
        var obj=(Service)DispatchProxy.Create(type,typeof(Service));
        obj.Handler=Handle;
        return obj;
    }
    static void TestPresetSwitch(object plugin){
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=plugin.GetType();
        var gen=type.GetField("fg",flags)!.GetValue(plugin)!;
        var config=type.GetField("quality",flags)!.GetValue(plugin)!;
        var gt=gen.GetType();
        var manager=gt.GetField("Runtimes",flags)!.GetValue(gen)!;
        object? Read(string name)=>config.GetType().GetProperty(name)!.GetValue(config);
        void Finish(){
            gt.GetMethod("ApplyPending",flags)!.Invoke(gen,null);
            gt.GetField("showing",flags)!.SetValue(gen,true);
            type.GetMethod("FinishSettings",flags)!.Invoke(plugin,[gen]);
            if(type.GetField("applyQuality",flags)!.GetValue(plugin) is not true)throw new Exception("Preset not staged");
            type.GetMethod("ApplyQualityChanges",flags)!.Invoke(plugin,null);
        }
        var command=type.GetMethod("HandleCommand",flags)!;
        gt.GetField("hasAdapter",flags)!.SetValue(gen,true);
        gt.GetField("AdapterName",flags)!.SetValue(gen,"AMD Radeon RX 7800 XT");
        // No DLSS or XeSS frames have been submitted on first launch.
        gt.GetProperty("DisplayWidth",flags)!.SetValue(gen,3840u);
        gt.GetProperty("DisplayHeight",flags)!.SetValue(gen,2160u);
        saves=0;
        command.Invoke(plugin,["/sodium","preset 低延迟"]);
        if(saves!=0||gt.GetProperty("Changing",flags)!.GetValue(gen) is true)throw new Exception("Missing runtime ignored");
        foreach(string name in new[]{"XeSr","Fsr"}){
            var bundle=manager.GetType().GetField(name,flags)!.GetValue(manager)!;
            bundle.GetType().GetField("Installed",flags)!.SetValue(bundle,true);
        }
        command.Invoke(plugin,["/sodium","preset 低延迟"]);
        if(saves!=0||Read("UseAutomaticOutput") is not true)throw new Exception("Preset saved before confirmation");
        Finish();
        var previous=Read("PreviousPreset");
        if(saves!=1||previous==null||Read("UseAutomaticOutput") is true||Read("PreferGeneration") is true||
           Read("XeSpatialMode") is not 5||Read("Cadence")?.ToString()!="LowLatency")throw new Exception("First 4K preset apply");
        command.Invoke(plugin,["/sodium","preset 低延迟"]);
        if(saves!=1||gt.GetProperty("Changing",flags)!.GetValue(gen) is true||Read("PreviousPreset")!=previous)
            throw new Exception("Repeated preset overwrote undo");
        type.GetMethod("StartPreset",flags)!.Invoke(plugin,[gen,previous]);
        Finish();
        if(saves!=2||Read("UseAutomaticOutput") is not true||Read("PreferGeneration") is not true||
           Read("XeSpatialMode") is not 0||Read("Mode")?.ToString()!="GameDefault")throw new Exception("Restore previous settings");

        // Only FSR and XeSS SR are available. Never silently switch the
        // recommendation to FSR or require XeFG to apply/undo just SR.
        var hz=type.Assembly.GetType("FramePerfect.OutputSettings")!.GetField("cachedHz",BindingFlags.NonPublic|BindingFlags.Static)!;
        hz.SetValue(null,144);
        command.Invoke(plugin,["/sodium","preset 均衡"]);
        if(gt.GetProperty("Changing",flags)!.GetValue(gen) is true||saves!=2||
           !((string)type.GetField("presetMessage",flags)!.GetValue(plugin)!).Contains("XeFG"))
            throw new Exception("Missing XeFG replaced with FSR");
        var device=type.GetMethod("DeviceForPreset",flags)!.Invoke(plugin,[gen]);
        var selected=type.GetMethod("SelectedPreset",flags)!.Invoke(plugin,[gen,device]);
        var sr=type.GetMethod("ApplyResolutionOnly",flags)!;
        sr.Invoke(plugin,[gen,selected]);
        type.GetMethod("ApplyQualityChanges",flags)!.Invoke(plugin,null);
        var undo=Read("PreviousPreset")!;
        if(saves!=3||Read("XeSpatialMode") is not 5||Read("UseAutomaticOutput") is not true||
           Read("PreferIntel") is true||gt.GetProperty("Changing",flags)!.GetValue(gen) is true)
            throw new Exception("Resolution-only preset changed output");
        sr.Invoke(plugin,[gen,selected]);
        if(Read("PreviousPreset")!=undo||saves!=3)throw new Exception("Repeated SR lost undo");
        type.GetMethod("StartPreset",flags)!.Invoke(plugin,[gen,undo]);
        type.GetMethod("ApplyQualityChanges",flags)!.Invoke(plugin,null);
        if(saves!=4||Read("XeSpatialMode") is not 0||Read("UseAutomaticOutput") is not true||
           gt.GetProperty("Changing",flags)!.GetValue(gen) is true)throw new Exception("SR undo depended on missing FG");
    }
    static void TestFilterOutput(object plugin){
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=plugin.GetType();
        var gen=type.GetField("fg",flags)!.GetValue(plugin)!;
        var gt=gen.GetType();
        var config=type.GetField("quality",flags)!.GetValue(plugin)!;
        var ct=config.GetType();
        object? Read(string name)=>ct.GetProperty(name)!.GetValue(config);
        gt.GetProperty("Rtx",flags)!.SetValue(gen,true);
        gt.GetField("hasAdapter",flags)!.SetValue(gen,true);
        ct.GetProperty("PreferStreamline")!.SetValue(config,true);
        ct.GetProperty("FgMultiplier")!.SetValue(config,4);
        var manager=gt.GetField("Runtimes",flags)!.GetValue(gen)!;
        var fsr=manager.GetType().GetField("Fsr",flags)!.GetValue(manager)!;
        var installed=fsr.GetType().GetField("Installed",flags)!;
        var sr=Read("Mode");
        var model=Read("Preset");
        void Switch(string action,string expected){
            int before=saves;
            type.GetMethod("HandleCommand",flags)!.Invoke(plugin,["/sodium",action]);
            gt.GetMethod("ApplyPending",flags)!.Invoke(gen,null);
            if(saves!=before||gt.GetProperty("ActiveMode",flags)!.GetValue(gen)?.ToString()!=expected)
                throw new Exception("Wrong filter route: "+action);
            if(expected=="Fsr")gt.GetField("total",flags)!.SetValue(gen,1);
            if(expected=="Flip")gt.GetField("showing",flags)!.SetValue(gen,true);
            type.GetMethod("FinishSettings",flags)!.Invoke(plugin,[gen]);
            if(saves!=before+1||!Equals(Read("Mode"),sr)||!Equals(Read("Preset"),model)||
               Read("PreferStreamline") is not true||Read("FgMultiplier") is not 4||
               !Equals(Read("DisableFlipForDiagnostics"),expected!="Flip")||!Equals(Read("PreferFlip"),expected=="Flip"))
                throw new Exception("Filter settings or backend preference lost: "+action);
        }
        // Plain game output must work even if no FG runtime can be opened.
        installed.SetValue(fsr,false);
        Switch("filters","Native");
        type.Assembly.GetType("FramePerfect.OutputSettings")!.GetMethod("RestoreFlipPreference",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[config]);
        if(Read("PreferFlip") is true)throw new Exception("Game window lost on reload");
        installed.SetValue(fsr,true);
        Switch("on","Fsr");
        Switch("off","Native");
        Switch("filters off","Flip");
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference Load(){
        var alc=new AssemblyLoadContext("SodiumXIV",true);
        var asm=alc.LoadFromAssemblyPath(dll);
        var ctor=asm.GetType("FramePerfect.Plugin",true)!.GetConstructors().Single();
        var args=ctor.GetParameters().Select(p=>Proxy(p.ParameterType)).ToArray();
        try{
            var plugin=(IDisposable)ctor.Invoke(args);
            if(fail||Registrations.Count!=(decline?6:7))throw new Exception("Unexpected registration count "+Registrations.Count);
            // Exercise wraparound, expiry and invariant CSV with no live hooks.
            var type=plugin.GetType();
            const BindingFlags fields=BindingFlags.Instance|BindingFlags.NonPublic;
            type.GetProperty("PluginInterface",BindingFlags.Static|BindingFlags.NonPublic)!.SetValue(null,args[0]);
            TestPresetSwitch(plugin);
            TestFilterOutput(plugin);
            // Collapsed ImGui windows keep the open flag and the last selected tab.
            foreach(var name in new[]{"GameGui","ClientState","Condition"}){
                var prop=type.GetProperty(name,BindingFlags.Static|BindingFlags.NonPublic)!;
                prop.SetValue(null,Proxy(prop.PropertyType));
            }
            var hidden=type.GetMethod("HidePluginUi",fields)!.CreateDelegate<Func<bool>>(plugin);
            var page=type.GetField("page",fields)!;
            var visible=type.GetField("visible",fields)!;
            var panel=type.GetField("fullPanel",fields)!;
            visible.SetValue(plugin,true);
            panel.SetValue(plugin,Stream.Null);
            for(int tab=0;tab<=4;tab++){
                page.SetValue(plugin,tab);
                foreach(bool pose in new[]{false,true}){
                    gposing=pose;
                    gameUiHidden=true;
                    if(!hidden())throw new Exception($"UI leaked on tab {tab}");
                    gameUiHidden=false;
                    if(hidden()!=(pose&&tab!=3))throw new Exception($"UI did not restore on tab {tab}");
                }
            }
            gposing=false;
            panel.SetValue(plugin,null);
            page.SetValue(plugin,0);
            visible.SetValue(plugin,false);
            var history=(Array)type.GetField("timeline",fields)!.GetValue(plugin)!;
            var sample=history.GetType().GetElementType()!.GetConstructors().Single();
            var mode=asm.GetType("FramePerfect.OutputMode",true)!;
            object Row(int age,int gpu)=>sample.Invoke([Environment.TickCount64-age,60,16.66f,18f,20f,30f,
                Enum.Parse(mode,"Flip"),Enum.Parse(mode,"FsrFlip"),true,false,true,false,60f,0f,59f,2f,gpu,true,true,2,gpu==98,7200,6500,2]);
            history.SetValue(Row(31000,13),28);
            history.SetValue(Row(2000,98),29);
            history.SetValue(Row(1000,97),0);
            type.GetField("cursor",fields)!.SetValue(plugin,1);
            var method=plugin.GetType().GetMethod("CreateReport",BindingFlags.Instance|BindingFlags.NonPublic)!;
            var job=(Task<string>)method.Invoke(plugin,[CancellationToken.None])!;
            using(var zip=System.IO.Compression.ZipFile.OpenRead(job.GetAwaiter().GetResult())){
                using var timing=new StreamReader(zip.GetEntry("timeline.csv")!.Open());
                var rows=timing.ReadToEnd().Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
                if(rows.Length!=3||!rows[0].EndsWith(",gpose,relief_level,fg_bypass,vram_used_mib,vram_budget_mib,lw_memory_level")||
                   !rows[1].EndsWith(",98,NVML,True,2,True,7200,6500,2")||!rows[2].EndsWith(",97,NVML,True,2,False,7200,6500,2")||
                   !rows[1].Contains(",Flip,FsrFlip,")||rows[1].Split(',').Length!=rows[0].Split(',').Length)
                    throw new Exception("Invalid rolling performance history");
                using var reader=new StreamReader(zip.GetEntry("plugins.txt")!.Open());
                string plugins=reader.ReadToEnd();
                if(plugins.Contains("Disabled")||!plugins.Contains("Alpha Label\tAlpha\t1.2.3.4")||
                   plugins.IndexOf("Zulu",StringComparison.Ordinal)<plugins.IndexOf("Alpha",StringComparison.Ordinal))
                    throw new Exception("Wrong plugin list: "+plugins);
                if(zip.GetEntry("settings.txt")==null||zip.GetEntry("report.txt")==null||
                   zip.GetEntry("modules.txt")?.Length is null or 0||zip.GetEntry("timeline.csv")?.Length is null or 0)
                    throw new Exception("Missing report");
            }
            plugin.Dispose();
            plugin.Dispose();
        }catch(TargetInvocationException ex) when(fail && ex.InnerException?.Message=="simulated Draw registration failure"){}
        if(wrongRemoval)throw new Exception("Removed another plugin's command");
        using(var log=File.Open(Path.Combine(root,"startup.log"),FileMode.Open,FileAccess.Read,FileShare.None)){
            using var reader=new StreamReader(log);
            var text=reader.ReadToEnd();
            if(!text.Contains("画质模块 False · Present False")||text.Contains("清理失败"))
                throw new Exception(text);
        }
        File.Delete(Path.Combine(root,"startup.log"));
        if(Registrations.Count!=0)throw new Exception("Registration leaked: "+string.Join(", ",Registrations.Keys));
        alc.Unload();
        return new WeakReference(alc);
    }
    static void Main(string[] args){
        dll=Path.GetFullPath(args[0]);
        string home=Environment.GetEnvironmentVariable("DALAMUD_LIB_PATH") ??
            Environment.GetEnvironmentVariable("DALAMUD_HOME")!;
        AssemblyLoadContext.Default.Resolving+=(context,name)=>{
            var path=Path.Combine(home,name.Name+".dll");
            return File.Exists(path)?context.LoadFromAssemblyPath(path):null;
        };
        var temp=Directory.CreateTempSubdirectory("sodium-lifecycle-");
        root=temp.FullName;
        try{
            for(int i=0;i<12;i++){
                fail=i%3==1;decline=i%3==2;
                var weak=Load();
                for(int j=0;j<40&&weak.IsAlive;j++){
                    Thread.Sleep(25);
                    GC.Collect();GC.WaitForPendingFinalizers();
                }
                if(weak.IsAlive)throw new Exception($"Plugin retained at round {i}");
            }
            Console.WriteLine("PASS 12 plugin unloads with normal disposal, failed startup and command conflict");
        }finally{temp.Delete(true);}
    }
}
