using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Runtime.InteropServices;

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
    static int saves,dtrGets,dtrRemovals;
    static bool loggedIn,dtrShown,dtrUserHidden;
    static string? dtrText,dtrVisibilityInterface;
    static object? Handle(MethodInfo method,object?[] args){
        var name=method.Name;
        var result=method.ReturnType;
        switch(name){
            case "get_IsLoggedIn":return loggedIn;
            case "Get" when method.DeclaringType?.Name=="IDtrBar":{
                if(!Equals(args[0],"SodiumXIV"))throw new Exception("Unexpected DTR title");
                dtrGets++;
                return Proxy(result);
            }
            case "get_Shown":return dtrShown;
            case "get_UserHidden":
                dtrVisibilityInterface=method.DeclaringType?.Name;
                return dtrUserHidden;
            case "set_Shown":dtrShown=(bool)args[0]!;return null;
            case "set_Text" when method.DeclaringType?.Name=="IDtrBarEntry":
                dtrText=args[0]?.GetType().GetProperty("TextValue")?.GetValue(args[0])?.ToString()??args[0]?.ToString();
                return null;
            case "Remove" when method.DeclaringType?.Name=="IDtrBarEntry":dtrRemovals++;return null;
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
    static void TestStartup(object plugin){
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=plugin.GetType();
        var gen=type.GetField("fg",flags)!.GetValue(plugin)!;
        var gt=gen.GetType();
        var config=type.GetField("quality",flags)!.GetValue(plugin)!;
        var ct=config.GetType();
        object? Read(string name)=>ct.GetProperty(name)!.GetValue(config);
        void Set(string name,object value)=>ct.GetProperty(name)!.SetValue(config,value);
        void Tick()=>type.GetMethod("ApplyStartupDefaults",flags)!.Invoke(plugin,[gen]);
        var dlss=type.GetField("dlss",flags)!.GetValue(plugin)!;
        var hooks=dlss.GetType().GetField("<HooksOk>k__BackingField",flags)!;
        // A failed Streamline release must not stop another engine from recovering.
        var outputMode=type.Assembly.GetType("FramePerfect.OutputMode",true)!;
        foreach(var name in new[]{"generationResume","stalledMode"}){
            var resume=gt.GetField(name,flags)!;
            foreach(var (mode,kept) in new[]{("DlssFlip",false),("CudaFlip",false),("FsrFlip",true)}){
                resume.SetValue(gen,Enum.Parse(outputMode,mode));
                gt.GetMethod("ForgetStreamline",flags)!.Invoke(gen,null);
                if(resume.GetValue(gen)!=null!=kept)throw new Exception($"{name} after failed release: {mode}");
            }
            resume.SetValue(gen,null);
        }
        gt.GetField("hasAdapter",flags)!.SetValue(gen,true);
        gt.GetProperty("Rtx",flags)!.SetValue(gen,true);
        gt.GetField("AdapterName",flags)!.SetValue(gen,"GeForce RTX 5070 Ti");
        saves=0;
        Tick();
        gt.GetProperty("DisplayWidth",flags)!.SetValue(gen,2560u);
        gt.GetProperty("DisplayHeight",flags)!.SetValue(gen,1440u);
        Tick();
        if(saves!=0||Read("StartupScaleApplied") is true)throw new Exception("Migrated before hooks were ready");
        hooks.SetValue(dlss,true);
        Tick();Tick();
        hooks.SetValue(dlss,false);
        if(saves!=1||Read("Enabled") is not true||Read("Mode")?.ToString()!="Custom"||Read("CustomScalePercent") is not 85f||
           Read("Preset")?.ToString()!="M"||Read("LockResolution") is not true||type.GetProperty("QualityEdited",flags)!.GetValue(plugin) is true||
           dlss.GetType().GetField("pendingApply",flags)!.GetValue(dlss) is not true)throw new Exception("First DLSS override or draft");
        var plan=type.GetMethod("PlanFor",flags)!.Invoke(plugin,[gen])!;
        var output=type.Assembly.GetType("FramePerfect.OutputSettings")!;
        var current=gt.GetProperty("ActiveMode",flags)!.GetValue(gen);
        var on=output.GetMethod("Command",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,["on",config,current]);
        if(plan.GetType().GetProperty("Cuda")!.GetValue(plan) is not true||on?.ToString()!="CudaFlip"||
           Read("UseAutomaticOutput") is not true||gt.GetProperty("Changing",flags)!.GetValue(gen) is true)
            throw new Exception("RTX 50 must preselect CUDA XeFG without starting it");
        var checkedEngine=type.GetField("checkedStartupEngine",flags)!;
        checkedEngine.SetValue(plugin,false);
        var priorGeneration=Read("PreferGeneration");
        Set("DlssEngine",Enum.Parse(Read("DlssEngine")!.GetType(),"Dlss"));
        Tick();Tick();
        if(saves!=2||Read("DlssEngine")?.ToString()!="XeSS"||!Equals(Read("PreferGeneration"),priorGeneration))
            throw new Exception("0.17.16 automatic engine migration");
        checkedEngine.SetValue(plugin,false);
        Set("UseAutomaticOutput",false);
        Set("StartupScaleApplied",false);
        Set("PreferStreamline",true);
        Set("DlssEngine",Enum.Parse(Read("DlssEngine")!.GetType(),"Dlss"));
        Tick();
        if(Read("PreferStreamline") is not true||Read("DlssEngine")?.ToString()!="Dlss")throw new Exception("Changed manual engine");
        Set("UseAutomaticOutput",true);
        gt.GetProperty("Rtx",flags)!.SetValue(gen,false);
        type.GetField("mode",flags)!.SetValue(plugin,0);
        type.GetField("preset",flags)!.SetValue(plugin,0);
        type.GetMethod("ApplyQualityChanges",flags)!.Invoke(plugin,null);
        Tick();
        if(saves!=3||Read("Mode")?.ToString()!="GameDefault"||Read("XeSpatialMode") is not 0)throw new Exception("User opt-out lost");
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
    static void TestPersonalEffects(object plugin){
        const BindingFlags fields=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=plugin.GetType();
        object? Get(string key)=>type.GetField(key,fields)!.GetValue(plugin);
        void Set(string key,object? value)=>type.GetField(key,fields)!.SetValue(plugin,value);
        object? Call(string name,params object?[] args)=>type.GetMethod(name,fields)!.Invoke(plugin,args);
        var gen=Get("fg")!;
        var cfg=Get("quality")!;
        var list=(System.Collections.IList)cfg.GetType().GetProperty("GraphicsPresets")!.GetValue(cfg)!;
        Set("includeNr",true);
        Call("SavePersonalPreset",gen,"拍照",-1);
        if(list.Count!=0||Get("presetWarning") is not true)throw new Exception("Missing NR saved");
        // Simulate a connected host. Use equal control values so only the route is queued.
        var bridge=RuntimeHelpers.GetUninitializedObject(type.GetField("standalone",fields)!.FieldType);
        bridge.GetType().GetField("Failure",fields)!.SetValue(bridge,"");
        Set("standalone",bridge);
        var snapshot=Get("snapshot")!;
        var desired=snapshot.GetType().GetField("Desired")!;
        void Route(uint enabled,float scale){
            var c=desired.GetValue(snapshot)!;
            c.GetType().GetField("Enabled")!.SetValue(c,enabled);
            c.GetType().GetField("Scale")!.SetValue(c,scale);
            desired.SetValue(snapshot,c);
            snapshot.GetType().GetField("Running")!.SetValue(snapshot,1u);
            Set("snapshot",snapshot);
        }
        Route(1,.75f);
        var rows=(System.Collections.IList)Get("nrSettings")!;
        var row=Activator.CreateInstance(rows.GetType().GetGenericArguments()[0],["NRStyle",1f,0f,2f,1u,true])!;
        rows.Add(row);
        var look=Get("lightLook");
        string live="LWPRESET1:portrait";
        if(look!=null){
            var setup=Get("lwSetup")!.GetType();
            var count=((Array)setup.GetField("Resources",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!).Length;
            var mode=Enum.Parse(setup.GetNestedType("Host",BindingFlags.NonPublic)!,"SodiumLight");
            var host=Activator.CreateInstance(type.Assembly.GetType("FramePerfect.LightwardenHost")!,[1,"",false,false]);
            Set("lwStatus",Activator.CreateInstance(type.GetField("lwStatus",fields)!.FieldType,[count,true,true,"","",mode,host,false]));
            look.GetType().GetProperty("MasterEnabled")!.SetValue(look,true);
            Set("capturePanel",(Func<string>)(()=>live));
            Set("loadPanel",(Action<string,bool>)((s,apply)=>{if(apply)live=s;}));
            Set("includeLight",true);
        }
        Call("SavePersonalPreset",gen,"拍照",-1);
        if(list.Count!=1)throw new Exception("Save effects: "+Get("presetMessage"));
        var profile=list[0]!;
        row.GetType().GetField("Edit",fields)!.SetValue(row,2f);
        Call("SavePersonalPreset",gen,"拍照",0);
        if(list[0]!=profile||Get("presetWarning") is not true)throw new Exception("Dirty NR overwrote profile");
        row.GetType().GetField("Edit",fields)!.SetValue(row,1f);
        Route(0,1f);
        live="LWPRESET1:game";
        Call("HandleCommand","/sodium","preset 拍照");
        if(Get("pendingPreset")==null||Get("pendingNr")!=null||live!="LWPRESET1:game")
            throw new Exception("Premature effects change: "+Get("presetMessage"));
        void Commit(uint enabled,float scale,string expected){
            gen.GetType().GetMethod("ApplyPending",fields)!.Invoke(gen,null);
            gen.GetType().GetField("showing",fields)!.SetValue(gen,true);
            Call("FinishSettings",gen);
            Call("ApplyQualityChanges");
            var pending=Get("pendingNr")??throw new Exception("Missing NR route: "+Get("presetMessage"));
            if(!Equals(pending.GetType().GetField("Enabled")!.GetValue(pending),enabled)||
               !Equals(pending.GetType().GetField("Scale")!.GetValue(pending),scale)||
               (look!=null&&live!=expected))throw new Exception("Wrong profile effects");
            Set("pendingNr",null);Route(enabled,scale);
        }
        Commit(1,.75f,"LWPRESET1:portrait");
        Call("StartPreset",gen,cfg.GetType().GetProperty("PreviousPreset")!.GetValue(cfg));
        Commit(0,1f,"LWPRESET1:game");
        Call("SavePersonalPreset",gen,"拍照",0);
        if(ReferenceEquals(list[0],profile))throw new Exception("Overwrite failed");
        Set("standalone",null);rows.Clear();
        Set("lwStatus",null);Set("capturePanel",null);Set("loadPanel",null);
        look?.GetType().GetProperty("MasterEnabled")!.SetValue(look,false);
    }
    static void TestDtr(object plugin,object row){
        const BindingFlags fields=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=plugin.GetType();
        var gen=type.GetField("fg",fields)!.GetValue(plugin)!;
        var gt=gen.GetType();
        var cfg=type.GetField("quality",fields)!.GetValue(plugin)!;
        var hud=cfg.GetType().GetProperty("ShowPerformance")!;
        hud.SetValue(cfg,false);
        void Set(string name,object value)=>gt.GetField(name,fields)!.SetValue(gen,value);
        long now=(long)row.GetType().GetProperty("Time")!.GetValue(row)!;
        int initial=dtrGets;
        dtrText=null;
        dtrVisibilityInterface=null;
        dtrShown=dtrUserHidden=loggedIn=false;
        Set("hasAdapter",false);
        Set("InWorld",true);
        Set("Paused",false);
        Set("Flip",false);
        Set("Combined",false);
        Set("Enabled",false);
        void Tick(int ms)=>type.GetMethod("UpdateDtr",fields)!.Invoke(plugin,[now+ms]);
        void Check(string value){
            if(!dtrShown||dtrText!=value)throw new Exception($"DTR expected {value}, got {dtrText}, shown={dtrShown}");
        }
        void Output(int ms,long count,long elapsed)=>gt.GetMethod("RecordOutput",fields)!.Invoke(gen,[now+ms,count,elapsed]);
        void Toggle()=>type.GetMethod("HandleCommand",fields)!.Invoke(plugin,["/sodium","dtr"]);
        Tick(-500);
        if(dtrGets!=initial)throw new Exception("DTR registered before login");
        loggedIn=true;
        Tick(0);
        if(dtrVisibilityInterface!="IReadOnlyDtrBarEntry")
            throw new Exception($"DTR UserHidden bound to {dtrVisibilityInterface}, incompatible with Dalamud 15.0.4.3");
        Check("原始 60 · 实际 60 · GPU --");
        Set("Flip",true);
        Set("showing",true);
        Output(500,57,1000);
        Tick(500);
        Check("原始 60 · 实际 57 · GPU --");
        Set("Flip",false);
        Set("Combined",true);
        Output(1000,140,1250);
        Tick(1000);
        Check("原始 60 · 实际 112 · GPU --");
        Set("Paused",true);
        Tick(1500);
        Check("原始 60 · 实际 60 · GPU --");
        Set("Paused",false);
        Tick(3000);
        Check("原始 -- · 实际 -- · GPU --");
        Set("Combined",false);
        Set("Enabled",true);
        Set("Rate","FG");
        Output(3500,89,1000);
        Tick(3500);
        Check("原始 -- · 实际 89 · GPU --");
        dtrUserHidden=true;
        Output(4000,180,1000);
        Tick(4000);
        Check("原始 -- · 实际 89 · GPU --");
        dtrUserHidden=false;
        Output(4500,180,3500);
        Tick(4500);
        Check("原始 -- · 实际 -- · GPU --");
        var text=type.GetMethod("DtrText",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,[60,117,41]);
        if(!Equals(text,"原始 60 · 实际 117 · GPU 41%"))throw new Exception("DTR fields: "+text);
        Toggle();
        Tick(4501);
        if(dtrShown)throw new Exception("DTR still visible after command");
        Toggle();
        Tick(4502);
        Check("原始 -- · 实际 -- · GPU --");
        loggedIn=false;
        Tick(5100);
        if(dtrShown)throw new Exception("DTR still visible after logout");
        loggedIn=true;
        Tick(5600);
        Check("原始 -- · 实际 -- · GPU --");
        if(dtrGets!=initial+1||hud.GetValue(cfg) is not false)throw new Exception("DTR registered twice or enabled HUD");
        loggedIn=false;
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
    private const BindingFlags Instance=BindingFlags.NonPublic|BindingFlags.Instance;
    private const BindingFlags Static=BindingFlags.NonPublic|BindingFlags.Static;

    // The service proxy is loaded from the shared host, not the plugin's
    // collectible ALC. Check the real target and its result across reloads.
    static void TestViewport(object plugin,Assembly host){
        var field=plugin.GetType().GetField("viewportLookup",Instance)!;
        var start=plugin.GetType().GetMethod("StartViewportLookup",Instance)!;
        start.Invoke(plugin,[false]);
        if(field.GetValue(plugin)!=null)throw new Exception("Single viewport scheduled a patch");
        start.Invoke(plugin,[true]);
        var task=(Task)field.GetValue(plugin)!;
        start.Invoke(plugin,[true]);
        if(field.GetValue(plugin)!=task)throw new Exception("Duplicate viewport task");
        task.GetAwaiter().GetResult();
        var patch=task.GetType().GetProperty("Result")!.GetValue(task);
        if(host.ManifestModule.ModuleVersionId!=new Guid("cae70e8e-1db7-486b-9ab4-6155a0958097")){
            if(patch!=null)throw new Exception("Unknown viewport implementation patched");
            return;
        }
        if(patch==null)throw new Exception("Viewport lookup was not installed");
        var type=patch.GetType();
        var install=type.GetMethod("Install",Static)!;
        if(install.Invoke(null,[typeof(Program).Assembly])!=null||install.Invoke(null,[host])!=null)
            throw new Exception("Unknown or already patched host accepted");
        var check=host.GetType("Dalamud.Interface.ImGuiBackend.Helpers.ReShadePeeler")!
            .GetMethod("BelongsInReShadeDll",Static)!;
        if(!Equals(type.GetField("target",Instance)!.GetValue(patch),check))
            throw new Exception("Unexpected host patch target");
        int Hits()=>(int)type.GetProperty("Hits",Instance)!.GetValue(patch)!;
        void Classify(string file,string symbol,int expected){
            var lib=NativeLibrary.Load(Path.Combine(Environment.SystemDirectory,file));
            try{
                int before=Hits();
                if(check.Invoke(null,[NativeLibrary.GetExport(lib,symbol)]) is not false||Hits()-before!=expected)
                    throw new Exception("Unexpected viewport classification: "+file);
            }finally{NativeLibrary.Free(lib);}
        }
        Classify("dxgi.dll","CreateDXGIFactory1",1);
        Classify("kernel32.dll","GetCurrentProcessId",0);
        viewportTested=true;
    }
    static void TestLibraryStatus(Assembly asm){
        var folder=Directory.CreateTempSubdirectory("SodiumLibrary-");
        try{
            var type=asm.GetType("FramePerfect.StreamlineInstaller",true)!;
            var probe=Activator.CreateInstance(type,Instance|BindingFlags.Public,null,[folder.FullName],null)!;
            void Expect(string status){
                type.GetMethod("Check",Instance)!.Invoke(probe,[false]);
                if(!SpinWait.SpinUntil(()=>type.GetField("Busy",Instance)!.GetValue(probe) is false,5000)||
                   type.GetField("Installed",Instance)!.GetValue(probe) is true||
                   !Equals(type.GetField("Status",Instance)!.GetValue(probe),status))
                    throw new Exception("Expected Streamline check status "+status);
            }
            Expect("未安装");
            var dir=folder.CreateSubdirectory("DLSSG");
            File.WriteAllText(Path.Combine(dir.FullName,"nvngx_dlssg.dll"),"incomplete");
            Expect("需要修复");
        }finally{folder.Delete(true);}
    }
    [UnmanagedCallersOnly]
    static int BindFailure(nint data,uint count){
        if(count!=3)return 0;
        Marshal.WriteInt32(data,0,3);
        Marshal.WriteInt32(data,4,31);
        Marshal.WriteInt32(data,8,1);
        return 1;
    }
    static void TestLightFrames(Assembly asm){
        var type=asm.GetType("FramePerfect.FrameGeneration",true)!;
        var config=asm.GetType("FramePerfect.Configuration",true)!;
        var modes=asm.GetType("FramePerfect.OutputMode",true)!;
        var settings=Activator.CreateInstance(config)!;
        config.GetProperty("PreferGeneration")!.SetValue(settings,true);
        config.GetProperty("UseAutomaticOutput")!.SetValue(settings,false);
        using var gen=(IDisposable)Activator.CreateInstance(type,Instance|BindingFlags.Public,null,[root,(Action<string>)(_=>{})],null)!;
        void Set(string name,object? value)=>type.GetField(name,Instance)!.SetValue(gen,value);
        object? Call(string name,params object?[] args)=>type.GetMethod(name,Instance)!.Invoke(gen,args);
        object? Get(string name)=>type.GetProperty(name,Instance)!.GetValue(gen);
        Set("InWorld",true);
        foreach(var mode in new[]{"Fsr","FsrFlip","IntelFlip","DlssFlip","CudaFlip"}){
            var requested=Enum.Parse(modes,mode);
            Set("Enabled",mode=="Fsr");Set("Combined",mode!="Fsr");
            Set("DlssActive",mode is "DlssFlip" or "CudaFlip");Set("DlssXefg",mode=="CudaFlip");
            Set("IntelActive",mode=="IntelFlip");
            if(!Equals(Get("ActiveMode"),requested)||Call("SetLightFrames",true,settings) is not true||
               Call("SetLightFrames",true,settings) is not false||Get("PlainFrames") is not true||Get("SelectedMode")!.ToString()!="Native")
                throw new Exception("LW conflict or repeated warning "+mode);
            Call("ApplyPending");
            if(Get("ActiveMode")!.ToString()!="Native"||Get("Changing") is true)throw new Exception("LW did not stop "+mode);
            Call("RequestMode",requested,false);
            if(Get("SelectedMode")!.ToString()!="Native")throw new Exception("LW allowed re-entry "+mode);
            Set("pendingMode",requested); // Simulate a late rebuild.
            Call("ApplyPending");
            if(Get("ActiveMode")!.ToString()!="Native"||Get("Changing") is true)throw new Exception("LW allowed recovery "+mode);
            if(Call("SetLightFrames",false,settings) is not false||Get("PlainFrames") is true)
                throw new Exception("LW off did not unblock "+mode);
        }
        Set("autoFlipDone",false);
        if(Call("SetLightFrames",true,settings) is not true)throw new Exception("LW missed saved FG on startup");
        Call("ApplyPending");
        Call("AutoFlip",settings,false);
        if(Get("Changing") is true||config.GetProperty("PreferGeneration")!.GetValue(settings) is not true)
            throw new Exception("LW overwrote startup choice");
        Call("SetLightFrames",false,settings);
        Set("Flip",true);
        if(Call("SetLightFrames",true,settings) is not false||Get("SelectedMode")!.ToString()!="Flip")
            throw new Exception("LW stopped plain Flip");
        Set("Flip",false);
        Call("SetLightFrames",false,settings);
        var draft=asm.GetType("FramePerfect.OutputSettings",true)!.GetMethod("Read",Static)!.Invoke(null,[settings,Enum.Parse(modes,"Fsr")]);
        Call("StageOutput",draft,settings);
        if(Call("SetLightFrames",true,settings) is not true)throw new Exception("LW missed pending FG");
        Call("ApplyPending");
        if(Call("FinishOutput",settings) is not false||Get("PendingSettings")!=null)throw new Exception("LW committed pending FG");
        Call("SetLightFrames",false,settings);
        Call("RequestMode",Enum.Parse(modes,"Fsr"),false);
        if(Get("SelectedMode")!.ToString()!="Fsr")throw new Exception("LW release blocked manual restart");
    }
    static void TestExternalNr(Assembly asm){
        var type=asm.GetType("FramePerfect.FrameGeneration",true)!;
        var config=asm.GetType("FramePerfect.Configuration",true)!;
        var settings=Activator.CreateInstance(config)!;
        var next=config.GetProperty("TryFgOnRestart")!;
        var take=type.GetMethod("TakeRestartRequest",Static)!;
        var key=(string)type.GetField("OwnerKey",Static)!.GetRawConstantValue()!;
        var domain=AppDomain.CurrentDomain;
        if(domain.GetData(key)!=null)throw new Exception("Unexpected resident host in lifecycle test");
        var queueKey=(string)type.GetField("RestartKey",Static)!.GetRawConstantValue()!;
        type.GetMethod("QueueRestart",Static)!.Invoke(null,[settings,true]);
        try{
            if(take.Invoke(null,[settings])!=null||next.GetValue(settings)==null)throw new Exception("Reload before host consumed cold start");
        }finally{domain.SetData(queueKey,null);}
        domain.SetData(key,(nint)1);
        try{
            if(take.Invoke(null,[settings])!=null||next.GetValue(settings)==null)throw new Exception("Reload consumed cold start");
        }finally{domain.SetData(key,null);}
        var mode=take.Invoke(null,[settings])!;
        if(mode.ToString()!="CudaFlip"||take.Invoke(null,[settings])!=null)throw new Exception("Expected one CUDA attempt");
        config.GetProperty("PreferFlip")!.SetValue(settings,false);
        config.GetProperty("DisableFlipForDiagnostics")!.SetValue(settings,true);
        config.GetProperty("PreferGeneration")!.SetValue(settings,true);
        config.GetProperty("SmoothNameplates")!.SetValue(settings,null);
        using var gen=(IDisposable)Activator.CreateInstance(type,Instance|BindingFlags.Public,null,[root,(Action<string>)(_=>{})],null)!;
        void Set(string name,object value)=>type.GetField(name,Instance)!.SetValue(gen,value);
        object? Call(string name,params object?[] args)=>type.GetMethod(name,Instance)!.Invoke(gen,args);
        bool PrefersFlip()=>config.GetProperty("PreferFlip")!.GetValue(settings) is true;
        Set("RestartRequest",mode);
        Call("BlockStartupFlip",settings);
        if(type.GetField("RestartRequest",Instance)!.GetValue(gen)!=null||type.GetField("autoFlipDone",Instance)!.GetValue(gen) is true)
            throw new Exception("Blocked Flip also disabled saved standalone FSR");
        Set("flipBlocked",false);
        Set("autoFlipDone",true);
        Call("StageRestart",settings,mode);
        if(Call("FinishOutput",settings) is not false||PrefersFlip()||type.GetField("autoFlipDone",Instance)!.GetValue(gen) is true)
            throw new Exception("Failed pre-bind must rearm saved standalone FSR");
        Call("StageRestart",settings,mode);
        Set("Combined",true);Set("DlssActive",true);Set("DlssXefg",true);Set("showing",true);Set("InWorld",true);
        if(Call("FinishOutput",settings)!=null||PrefersFlip())throw new Exception("Only originals confirmed CUDA");
        config.GetProperty("FgMultiplier")!.SetValue(settings,3);
        Set("confirmedGeneration",true);
        if(Call("FinishOutput",settings) is not true||!PrefersFlip()||Call("FinishOutput",settings)!=null)
            throw new Exception("Confirmation did not commit exactly once");
        if(config.GetProperty("SmoothNameplates")!.GetValue(settings)!=null||config.GetProperty("FgMultiplier")!.GetValue(settings) is not 3)
            throw new Exception("One-time engine selection changed unrelated settings");
        Set("Combined",false);Set("DlssActive",false);Set("Enabled",true);
        Set("hostBindFailure",typeof(Program).GetMethod(nameof(BindFailure),Static)!.MethodHandle.GetFunctionPointer());
        Call("CheckDlss",mode);
        if(Call("DlssReady",mode) is not false||type.GetField("Enabled",Instance)!.GetValue(gen) is not true||
            type.GetProperty("BindingReport",Instance)!.GetValue(gen) is not string report||!report.Contains("0x0000001F")||
            !report.Contains("slDLSSGSetOptions"))throw new Exception("Resident failure lost or active FSR interrupted");
        Set("Enabled",false);
        var snapshotKey=(string)type.GetField("BindingKey",Static)!.GetRawConstantValue()!;
        try{
            using var reloaded=(IDisposable)Activator.CreateInstance(type,Instance|BindingFlags.Public,null,[root,(Action<string>)(_=>{})],null)!;
            type.GetMethod("AdoptWorker",Instance)!.Invoke(reloaded,[]);
            if(!Equals(type.GetProperty("BindingReport",Instance)!.GetValue(reloaded),report)||
                type.GetMethod("TakeBindingNotice",Instance)!.Invoke(reloaded,[])!=null)
                throw new Exception("Reload lost the first bind error or repeated its notification");
        }finally{domain.SetData(snapshotKey,null);}
    }
    static bool viewportTested;
    static int latencyRequest;
    [UnmanagedCallersOnly]
    static int StartLatency(nint engine,int active,int amd,nint us){
        latencyRequest=10*active+amd;
        return active==0?0:amd==1?2:1;
    }
    static void TestLatencyRoute(Assembly asm){
        var type=asm.GetType("FramePerfect.FrameGeneration",true)!;
        using var gen=(IDisposable)Activator.CreateInstance(type,Instance|BindingFlags.Public,null,[root,(Action<string>)(_=>{})],null)!;
        void Set(string field,object value)=>type.GetField(field,Instance)!.SetValue(gen,value);
        var pacingType=asm.GetType("FramePerfect.FramePacing",true)!;
        var pacing=RuntimeHelpers.GetUninitializedObject(pacingType);
        pacingType.GetField("Generation",Instance)!.SetValue(pacing,gen);
        bool CanPace()=>pacingType.GetProperty("CanPaceViewports",Instance)!.GetValue(pacing) is true;
        var nvidia=type.GetProperty("Nvidia",Instance)!;
        nvidia.SetValue(gen,true);Set("hasAdapter",true);
        if(CanPace())throw new Exception("Driver cap armed without secondary windows");
        pacingType.GetField("ExtraViewports",Instance)!.SetValue(pacing,true);
        if(!CanPace())throw new Exception("Native D3D11 viewport cap");
        Set("Flip",true);
        if(!CanPace())throw new Exception("Plain Flip viewport cap");
        Set("Flip",false);
        foreach(var flag in new[]{"Combined","Enabled","retiringIntel"}){
            Set(flag,true);
            if(CanPace())throw new Exception($"Driver wait overlapped {flag}");
            Set(flag,false);
        }
        nvidia.SetValue(gen,false);
        if(CanPace())throw new Exception("NVAPI probe on non-NVIDIA adapter");
        Set("hasAdapter",false);
        void Begin(int expected,bool released=true){
            latencyRequest=-1;
            type.GetMethod("BeginLatency",Instance)!.Invoke(gen,[true,released]);
            if(latencyRequest!=expected)throw new Exception($"Frame-start route {latencyRequest}, expected {expected}");
        }
        try{
            Set("session",(nint)1);
            Set("engine",(nint)1);
            Set("latencyStart",typeof(Program).GetMethod(nameof(StartLatency),Static)!.MethodHandle.GetFunctionPointer());
            Set("Combined",true);Set("InWorld",true);Set("DlssActive",true);
            var mode=asm.GetType("FramePerfect.OutputMode",true)!;
            bool Restart(string name)=>type.GetMethod("NeedsRuntimeRestart",Instance)!.Invoke(gen,[Enum.Parse(mode,name)]) is true;
            Set("AdapterName","NVIDIA GeForce RTX 5090");
            if(Restart("DlssFlip")||!Restart("CudaFlip")||Restart("FsrFlip"))throw new Exception("Official runtime switch prompt");
            Set("sessionCompat",true);
            if(!Restart("DlssFlip")||Restart("CudaFlip"))throw new Exception("Compatibility runtime switch prompt");
            Set("AdapterName","NVIDIA GeForce RTX 4090");
            if(Restart("DlssFlip")||Restart("CudaFlip"))throw new Exception("Same runtime switch prompt");
            foreach(bool cuda in new[]{false,true}){
                Set("DlssXefg",cuda);
                if(type.GetProperty("ReserveLatency",Instance)!.GetValue(gen) is not true)throw new Exception("Lost Streamline ownership");
                Begin(-1);Begin(-1,false);
                Set("Paused",true);Begin(-1);
                Set("Paused",false);Begin(-1);
            }
            Set("DlssActive",false);Set("DlssXefg",false);
            Set("IntelActive",true);Begin(10);Begin(0,false);
            Set("IntelActive",false);
            type.GetProperty("Radeon",Instance)!.SetValue(gen,true);
            Begin(11);Set("Paused",true);Begin(0);
        }finally{
            Set("session",nint.Zero);Set("engine",nint.Zero);Set("latencyStart",nint.Zero);
            Set("Combined",false);
        }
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
            TestViewport(plugin,ctor.GetParameters()[0].ParameterType.Assembly);
            TestLatencyRoute(asm);
            TestLightFrames(asm);
            TestExternalNr(asm);
            TestLibraryStatus(asm);
            TestStartup(plugin);
            TestPresetSwitch(plugin);
            TestPersonalEffects(plugin);
            TestFilterOutput(plugin);
            // Collapsed ImGui windows keep the open flag and the last selected tab.
            foreach(var name in new[]{"GameGui","ClientState","Condition","DtrBar"}){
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
                    if(hidden())throw new Exception($"UI did not restore on tab {tab}");
                }
            }
            panel.SetValue(plugin,null);
            var poseChange=type.GetMethod("UpdatePoseWindow",fields)!.CreateDelegate<Action<bool>>(plugin);
            void Pose(bool value){gposing=value;poseChange(value);}
            var collapse=type.GetField("collapseWindow",fields)!;
            page.SetValue(plugin,0);
            collapse.SetValue(plugin,null);
            Pose(true);
            // Neither expand a collapsed window nor collapse an expanded one.
            if(collapse.GetValue(plugin)!=null)throw new Exception("Changed the collapse state of an open window");
            Pose(false);
            if(collapse.GetValue(plugin)!=null||visible.GetValue(plugin) is not true||page.GetValue(plugin) is not 0)throw new Exception("Changed existing window");
            visible.SetValue(plugin,false);
            gameUiHidden=true;
            Pose(true);
            if(!hidden())throw new Exception("Hidden UI ignored on GPose entry");
            gameUiHidden=false;
            if(hidden()||visible.GetValue(plugin) is not true||page.GetValue(plugin) is not 4)throw new Exception("No GPose preset window");
            if(collapse.GetValue(plugin) is not true)throw new Exception("GPose window not collapsed");
            visible.SetValue(plugin,false);
            Pose(true);
            if(collapse.GetValue(plugin) is not false)throw new Exception("Closed GPose window stays collapsed");
            if(visible.GetValue(plugin) is true||!hidden())throw new Exception("Reopened during GPose");
            Pose(false);Pose(true);
            if(hidden()||collapse.GetValue(plugin) is not true)throw new Exception("GPose re-entry");
            Pose(false);Pose(false);
            if(collapse.GetValue(plugin) is not false)throw new Exception("Window stays collapsed after GPose");
            if(visible.GetValue(plugin) is true)throw new Exception("GPose window left open");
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
            int before=dtrRemovals;
            TestDtr(plugin,history.GetValue(0)!);
            var debounce=type.Assembly.GetType("FramePerfect.FramePacing",true)!.GetMethod("DebounceBackground",BindingFlags.Static|BindingFlags.NonPublic)!;
            object?[] a1=[true,1000L,0L];
            if((bool)debounce.Invoke(null,a1)!||(long)a1[2]! != 1000L)throw new Exception("DebounceBackground initial tick");
            object?[] a2=[true,1399L,a1[2]];
            if((bool)debounce.Invoke(null,a2)!)throw new Exception("DebounceBackground tripped before 400ms");
            object?[] a3=[true,1400L,a2[2]];
            if(!(bool)debounce.Invoke(null,a3)!)throw new Exception("DebounceBackground did not trip at 400ms");
            object?[] a4=[false,1500L,a3[2]];
            if((bool)debounce.Invoke(null,a4)!||(long)a4[2]! != 0L)throw new Exception("DebounceBackground did not reset");
            var released=type.Assembly.GetType("FramePerfect.FramePacing",true)!.GetMethod("ReflexReleased",BindingFlags.Static|BindingFlags.NonPublic)!;
            var reflexMode=type.Assembly.GetType("FramePerfect.ReflexMode",true)!;
            bool Released(bool configuring,bool created,string? applied)=>
                (bool)released.Invoke(null,[configuring,created,applied==null?null:Enum.Parse(reflexMode,applied)])!;
            if(Released(true,false,null)||Released(true,true,"Off")||Released(false,true,"On")||Released(false,true,null)||
               !Released(false,false,null)||!Released(false,true,"Off"))throw new Exception("Reflex handover while configuring");
            plugin.Dispose();
            plugin.Dispose();
            if(dtrRemovals!=before+1)throw new Exception("DTR entry was leaked or removed twice");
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
            Console.WriteLine("PASS startup scale, delayed hook readiness, RTX 50 XeFG routing and manual opt-out");
            Console.WriteLine("PASS LW FG conflict, all engines, one warning, queued changes, recovery, manual restart and plain Flip");
            Console.WriteLine("PASS personal NR/LW save, overwrite, delayed apply, undo and GPose window transitions");
            Console.WriteLine("PASS DTR native, Flip, FG, standalone, pause, expiry, GPU, command, visibility, relog and cleanup");
            if(viewportTested)Console.WriteLine("PASS DXGI viewport lookup, unknown host, duplicate install and foreign-module fallback");
            Console.WriteLine("PASS #22 driver pacing on native and plain Flip, frame generation handover, non-NVIDIA exclusion");
            Console.WriteLine("PASS worker-only Streamline, XeLL and Anti-Lag 2 routing, runtime checks and restart notices");
            Console.WriteLine("PASS external NR cold start, reload, original-only rejection, FSR recovery and cached binding error");
            Console.WriteLine("PASS 12 plugin unloads with normal disposal, failed startup and command conflict");
        }finally{temp.Delete(true);}
    }
}
