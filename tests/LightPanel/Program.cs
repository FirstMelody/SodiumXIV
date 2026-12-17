using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
var lib=Environment.GetEnvironmentVariable("DALAMUD_HOME")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"XIVLauncherCN","addon","Hooks","dev");
AssemblyLoadContext.Default.Resolving+=(alc,id)=>{
    var file=Path.GetFullPath(Path.Combine(lib,id.Name+".dll"));
    return File.Exists(file)?alc.LoadFromAssemblyPath(file):null;
};
var host=Assembly.Load(File.ReadAllBytes(args[0]));
using var stream=host.GetManifestResourceStream("SodiumLightPanel.dll")!;
var assembly=AssemblyLoadContext.Default.LoadFromStream(stream);
var panel=assembly.GetType("Lightwarden.Plugin",true)!;
var zh=assembly.GetType("Lightwarden.Zh",true)!;
const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
var label=zh.GetMethod("Label",flags)!.CreateDelegate<Func<string,string>>();
if(!label("Enable Lightwarden##on").StartsWith("启用光照与后期###")||label("##hidden")!="##hidden")throw new Exception("labels");
var root=Directory.CreateTempSubdirectory();
try{
    var dir=Path.Combine(root.FullName,"SodiumXIV","Lightwarden");
    var original=Path.Combine(root.FullName,"Lightwarden.json");
    if(args.Length>1)File.Copy(args[1],original);
    else File.WriteAllText(original,"""{"Enabled":true,"PresetLoaded":"Default","PresetLoadedShipped":true,"FirstLook":0,"GameOwnKey":113}""");
    var before=File.ReadAllBytes(original);
    var presets=root.CreateSubdirectory("Lightwarden/presets");
    File.WriteAllText(Path.Combine(presets.FullName,"test.lwpreset"),"original");
    var read=panel.GetMethod("ReadProfile",flags)!;
    var one=read.Invoke(null,[dir,root.FullName])!;
    var two=read.Invoke(null,[dir,root.FullName])!;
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