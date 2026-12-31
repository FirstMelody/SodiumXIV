using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Lightwarden;
var budget=new LightBudget();
var now=0L;
float ms=39;
int gpu=99;
Func<(float,int)> readTiming=()=>(ms,gpu);
void Tick(int count,bool active=true){
    for(int i=0;i<count;i++)budget.Update(now+=500,active,false,readTiming);
}
void Check(bool ok,string name){if(!ok)throw new Exception(name);}
Check(budget.Shadow(4096)==4096&&budget.SceneryShadow(8192)==8192&&budget.Characters(0)==0&&!budget.HalfRate(false),"native pass through");
budget.Protect(2,false);
Check(budget.Level==0,"native opt-out");
budget.Protect(1,true);
Check(budget.Level==2&&budget.Shadow(4096)==4096&&budget.SceneryShadow(8192)==8192&&budget.Characters(0)==5,"native relief without shadow reallocations");
budget.Protect(2,true);
Check(budget.Level==4&&budget.Mode==LightBudget.Original,"sustained relief");
budget.Protect(0,true);
Check(budget.Level==0,"restore native quality");
budget.Configure(LightBudget.Balanced,50,now);
Check(budget.Shadow(4096)==2048&&budget.SceneryShadow(8192)==4096&&budget.Characters(0)==6&&budget.Characters(2)==2&&
    budget.ShadowSamples(4)==4&&budget.ShadowSamples(3)==2&&budget.HalfRate(false),"quality ceilings");
budget.Configure(LightBudget.Fast,50,now);
Check(budget.Level==3&&budget.Characters(12)==3&&!budget.Below(true,2),"fast");
budget.Configure(LightBudget.Adaptive,50,now);
Tick(30,false);
Check(budget.Level==1&&!budget.Sampling,"background");
gpu=66;Tick(25);
Check(budget.Level==1,"CPU bottleneck");
gpu=99;Tick(3);
Check(budget.Level==1,"short spike");
Tick(1);
Check(budget.Level==2,"sustained overload");
Tick(5);
Check(budget.Level==2,"cooldown");
Tick(30);
Check(budget.Level==4&&budget.ShadowSamples(3)==4,"adaptive minimum");
ms=13;Tick(9);
Check(budget.Level==4,"do not immediately restore");
Tick(30);
Check(budget.Level==4,"high FPS on a saturated GPU is not spare capacity");
gpu=60;Tick(12);
Check(budget.Level==3,"one quality step with headroom");
ms=39;gpu=99;Tick(7);
Check(budget.Level==4,"undo an unsustainable quality increase");
ms=13;gpu=60;Tick(59);
Check(budget.Level==4,"do not oscillate back to a failed level");
Tick(12);
Check(budget.Level==3,"retry after hold and fresh spare samples");
Tick(40);
Check(budget.Level==1,"recovery");
ms=float.NaN;Tick(5);
Check(!budget.Sampling&&budget.Level==1,"stale timing");
budget.Protect(1,true);
ms=39;gpu=99;Tick(18);
Check(budget.Level==4,"lighting can still adapt under sustained queue relief");
ms=12;gpu=55;Tick(30);
Check(budget.Level==4,"queue protection vetoes premature upgrades");
budget.Protect(0,true);
Tick(12);
Check(budget.Level==3,"one step after the queue stabilizes");
Tick(30);
Check(budget.Level==1,"lighting resumes its previous target");
budget.Configure(0,50,now);
Check(budget.Level==0&&budget.ShadowSamples(3)==3&&budget.Shadow(4096)==4096&&budget.Below(true,2),"restore native");
Console.WriteLine("PASS native, balanced, performance, pressure, hysteresis, inactive game and restoration");
Check(!budget.Scene("Loading",now)&&!budget.Scene("Cutscene",now)&&budget.Scene("Gameplay",now),"sampling exclusions");
Check(budget.PoseLamps(4096,true,6330,5843)==4096,"no change outside GPose");
Check(budget.Scene("GPose",now)&&budget.PoseLamps(4096,true,6330,5843)==2048,"GPose low reserve");
Check(budget.PoseLamps(4096,true,24576,4096)==2048,"do not oscillate after freeing memory");
budget.Scene("Gameplay",now);
budget.Scene("GPose",now);
Check(budget.PoseLamps(4096,true,24576,4096)==16384&&budget.PoseLamps(4096,false,24576,4096)==4096,"native GPose with headroom");
Check(budget.PoseLamps(4096,true,12288,4096)==8192&&budget.PoseLamps(4096,true,7127,4105)==4096,"GPose budget tiers");
foreach(int mode in new[]{LightBudget.Balanced,LightBudget.Fast,LightBudget.Adaptive}){
    budget.Configure(mode,50,now);
    Check(budget.PoseLamps(4096,true,24576,4096)==2048,"GPose respects performance mode");
}
ms=85;gpu=99;Tick(8,budget.Scene("GPose",now));
Check(budget.Level==2&&budget.Sampling,"GPose adaptive overload");
budget.Scene("Gameplay",now);
Check(!budget.Sampling&&budget.PoseLamps(4096,true,0,0)==4096,"return to gameplay");
budget.Configure(0,50,now);
budget.Scene("GPose",now);
Check(budget.PoseLamps(4096,true,0,0)==2048,"missing memory reading");
Console.WriteLine("PASS GPose adaptive quality, shadow limits and memory fallback");
budget.Scene("Gameplay",now);
budget.Protect(2,false,2);
Check(budget.Level==0&&!budget.MemoryLimited&&!budget.MemorySevere,"native memory opt-out");
budget.Protect(0,true,1);
Check(budget.Level==2&&budget.Shadow(4096)==2048&&budget.SceneryShadow(8192)==4096&&budget.MemoryLimited&&!budget.MemorySevere,"early memory guard");
budget.Protect(0,true,2);
Check(budget.Level==4&&budget.MemorySevere&&!budget.Below(true,4)&&budget.Characters(12)==2,"severe memory guard");
budget.Protect(1,true,0);
Check(budget.Level==2&&budget.Shadow(4096)==4096&&budget.SceneryShadow(8192)==8192&&!budget.MemoryLimited&&!budget.MemorySevere,"independent GPU relief");
budget.Protect(0,true,2);
Check(budget.MemorySevere,"severe memory set before configure");
budget.Configure(LightBudget.Adaptive,50,now);
Check(!budget.MemorySevere&&!budget.MemoryLimited,"configure clears memory guard");
ms=190;gpu=98;Tick(9);
Check(budget.Sampling&&budget.Level==2,"long GPU frames must count");
ms=650;Tick(1);
Check(!budget.Sampling,"discard stall");
Console.WriteLine("PASS: lighting pressure, shadow restoration, opt-out and 190 ms frame sampling");
var lib=Environment.GetEnvironmentVariable("DALAMUD_HOME")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"XIVLauncherCN","addon","Hooks","dev");
AssemblyLoadContext.Default.Resolving+=(alc,id)=>{
    var file=Path.GetFullPath(Path.Combine(lib,id.Name+".dll"));
    return File.Exists(file)?alc.LoadFromAssemblyPath(file):null;
};
var host=Assembly.Load(File.ReadAllBytes(args[0]));
using var stream=host.GetManifestResourceStream("SodiumLightPanel.dll")!;
var assembly=AssemblyLoadContext.Default.LoadFromStream(stream);
if(args.Length==3)HookCheck.Run(assembly,lib,args[2]);
var panel=assembly.GetType("Lightwarden.Plugin",true)!;
Check(assembly.GetName().Version==new Version(2,2,3,0),"embedded Lightwarden version");
Check(panel.GetMethod("MadeFrame",BindingFlags.Instance|BindingFlags.NonPublic)==null&&
      panel.GetMethod("DlssAskNow",BindingFlags.Static|BindingFlags.NonPublic)==null,
      "embedded plugin must not publish frame generation requests or arm DLSS");
var create=panel.GetMethod("CreatePanel")!.GetParameters();
Check(create.Length==10&&create[7].ParameterType==typeof(Action<string>)&&create[8].ParameterType==typeof(Func<(int,int)>)&&create[9].ParameterType==typeof(Action),"embedded performance and frame warning contract");
var prewarm=panel.GetMethod("PrewarmPanel",BindingFlags.Public|BindingFlags.Static);
Check(prewarm!=null&&prewarm.GetParameters().Length==2&&
      prewarm.GetParameters()[0].ParameterType.Name=="IDalamudPluginInterface"&&
      prewarm.GetParameters()[1].ParameterType.Name=="ISigScanner","embedded prewarm contract");
var lensStack=assembly.GetType("Lightwarden.LensStack",true)!;
var lensHook=lensStack.GetField("hook",BindingFlags.Instance|BindingFlags.NonPublic)!;
Check(lensHook.FieldType.IsGenericType&&lensHook.FieldType.GetGenericTypeDefinition().Name=="RestoringHook`1","LensStack must use RestoringHook");
Check(panel.GetMethod("CaptureGraphicsPreset",Type.EmptyTypes)?.ReturnType==typeof(string)&&
      panel.GetMethod("LoadGraphicsPreset",[typeof(string),typeof(bool)])?.ReturnType==typeof(void)&&
      panel.GetMethod("TickGraphicsPreset",[typeof(bool)])?.ReturnType==typeof(void),"graphics preset integration contract");
var zh=assembly.GetType("Lightwarden.Zh",true)!;
const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
{
    const BindingFlags instance=BindingFlags.Instance|BindingFlags.NonPublic;
    // Exercise only the pure switch loader. Never run the game plugin constructor or open its shared memory.
    var controller=System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(panel);
    int notices=0;
    panel.GetField("PanelFrameWarning",instance)!.SetValue(controller,(Action)(()=>notices++));
    var take=panel.GetMethod("RtSaveTake",instance)!;
    take.Invoke(controller,["""{"rtMaster":true,"rtMade":true,"rtRr":true,"rtSun":true}"""]);
    bool On(string key)=>panel.GetField(key,instance)!.GetValue(controller) is true;
    Check(On("rtMaster")&&On("rtSun")&&!On("rtMade")&&!On("rtRr")&&On("correctRtFile")&&notices==1,
        "embedded ray tracing must drop LW FG and ray reconstruction");
    string saved=(string)panel.GetMethod("RtSaveText",instance)!.Invoke(controller,null)!;
    take.Invoke(controller,[saved]);
    Check(notices==1&&!On("rtMade")&&!On("rtRr"),"clean RT settings must not give another warning");
    for(int level=0;level<4;level++){
        panel.GetMethod("RtLevelPick",instance)!.Invoke(controller,[level]);
        Check(On("rtMaster")&&!On("rtMade")&&!On("rtRr")&&panel.GetProperty("SizeHeld",instance)!.GetValue(controller) is false,
            "path tracing overrides SodiumXIV output");
    }
    Console.WriteLine("PASS Lightwarden 2.2.3 RT settings, warning, persistence and render size");
}
{
    var readClip=panel.GetMethod("ReadClipboardPreset",flags)!;
    var core=assembly.GetType("Lightwarden.PresetCore",true)!;
    var encode=core.GetMethod("ToText")!;
    var json=core.GetMethod("ToJson")!;
    const string sample="""
    {"lightwardenPreset":1,"settings":{},"performance":true,
     "thisMachine":{"CharaBudget":4,"GameOwnKey":118,"RecordingPath":"test","DlssControls":true,"FsrOn":true,"GposeKeepSize":true},
     "sodiumPerformance":{"mode":3,"target":55},"reshade":{"machine":{"test":1},"techniques":{}}}
    """;
    var parsed=readClip.Invoke(null,[sample])!;
    string share=(string)encode.Invoke(null,[parsed])!;
    Check(share.StartsWith("LWPRESET1:"),"native LW format");
    var restored=readClip.Invoke(null,[share])!;
    string saved=(string)json.Invoke(null,[restored,false])!;
    using var document=JsonDocument.Parse(saved);
    var data=document.RootElement;
    Check(!saved.Contains("GameOwnKey")&&!saved.Contains("RecordingPath")&&!saved.Contains("machine")&&
        !saved.Contains("DlssControls")&&!saved.Contains("FsrOn")&&!saved.Contains("GposeKeepSize")&&
        data.GetProperty("thisMachine").GetProperty("CharaBudget").GetInt32()==4&&
        data.GetProperty("sodiumPerformance").GetProperty("target").GetInt32()==55,"LW shared fields");
    foreach(var bad in new[]{"[SodiumNR]\nNRStyle=1","LWPRESET1:!!!",sample.Replace("55","999"),sample.Replace("\"mode\":3","\"mode\":4")}){
        try{readClip.Invoke(null,[bad]);throw new Exception("invalid LW accepted");}
        catch(TargetInvocationException e) when(e.InnerException is InvalidDataException || e.InnerException?.GetType().Name=="PresetException"){}
    }
    Console.WriteLine("PASS LW clipboard roundtrip, performance, privacy, invalid and foreign data");
}
var label=zh.GetMethod("Label",flags)!.CreateDelegate<Func<string,string>>();
if(!label("Enable Lightwarden##on").StartsWith("启用光照与后期###")||label("##hidden")!="##hidden")throw new Exception("labels");
{
    // Every shipped style and place switch has a complete Chinese entry.
    var text=zh.GetMethod("Text",flags)!.CreateDelegate<Func<string,string>>();
    var styles=(Array)assembly.GetType("Lightwarden.ShippedStyles",true)!.GetField("All",BindingFlags.Static|BindingFlags.Public)!.GetValue(null)!;
    foreach(var style in styles)foreach(var name in new[]{"Group","Name","What"}){
        var value=(string)style!.GetType().GetProperty(name)!.GetValue(style)!;
        Check(value==""||text(value)!=value,"missing style translation "+value);
    }
    foreach(var value in new[]{"Open world","Duties","Cutscenes","GPose"})
        Check(label(value+"##runin")!=value+"##runin","missing place translation "+value);
    Check(styles.Length>=20,"shipped styles");
    Console.WriteLine($"PASS {styles.Length} translated picture styles and place switches");
}
var root=Directory.CreateTempSubdirectory();
try{
    var dir=Path.Combine(root.FullName,"SodiumXIV","Lightwarden");
    var original=Path.Combine(root.FullName,"Lightwarden.json");
    if(args.Length>1)File.Copy(args[1],original);
    else File.WriteAllText(original,"""{"Enabled":true,"PresetLoaded":"Default","PresetLoadedShipped":true,"FirstLook":0,"GameOwnKey":113,"DlssHook":true,"FsrOn":true,"HomeOn":true}""");
    var before=File.ReadAllBytes(original);
    var presets=root.CreateSubdirectory("Lightwarden/presets");
    File.WriteAllText(Path.Combine(presets.FullName,"test.lwpreset"),"original");
    var read=panel.GetMethod("ReadProfile",flags)!;
    var one=read.Invoke(null,[dir,root.FullName])!;
    var two=read.Invoke(null,[dir,root.FullName])!;
    string[] owned=["DlssControls","DlssHook","DlssJitterMatch","DlssSizeLive","DlssOnLight","LightAfter","FsrOn","GposeKeepSize","HomeOn","HomeAuto"];
    foreach(var field in owned)Check(one.GetType().GetField(field)!.GetValue(one) is false,"imported "+field);
    File.WriteAllText(Path.Combine(dir,"settings.json"),JsonSerializer.Serialize(owned.ToDictionary(k=>k,_=>true)));
    var legacy=read.Invoke(null,[dir,root.FullName])!;
    foreach(var field in owned){
        var value=legacy.GetType().GetField(field)!;
        Check(value.GetValue(legacy) is false,"existing profile retains "+field);
        value.SetValue(legacy,true);
    }
    panel.GetMethod("PresetAfter",flags)!.Invoke(null,[legacy]);
    foreach(var field in owned)Check(legacy.GetType().GetField(field)!.GetValue(legacy) is false,"preset retains "+field);
    if(!before.SequenceEqual(File.ReadAllBytes(original))||File.ReadAllText(Path.Combine(dir,"presets","test.lwpreset"))!="original")
        throw new Exception("source profile changed");
    foreach(var field in new[]{"Enabled","PresetLoaded","PresetLoadedShipped","GameOwnKey","FirstLook"}){
        var f=one.GetType().GetField(field)!;
        if(!Equals(f.GetValue(one),f.GetValue(two)))throw new Exception(field);
        Console.WriteLine($"{field} {f.GetValue(two)}");
    }
    var window=panel.GetNestedType("BridgeWindow",BindingFlags.NonPublic)!;
    var pages=(Array)window.GetField("Pages",flags)!.GetValue(null)!;
    var tabs=(string[])window.GetField("TopTabs",flags)!.GetValue(null)!;
    foreach(var page in pages)foreach(var name in new[]{"Top","Sub"}){
        var key=(string)page!.GetType().GetProperty(name)!.GetValue(page)!;
        if(key!="ReShade"&&key!=""&&label(key)==key)throw new Exception("missing translation "+key);
    }
    Console.WriteLine($"PASS {tabs.Length} tabs, {pages.Length} pages, preset import, persistence and identifiers");
}finally{root.Delete(true);}
