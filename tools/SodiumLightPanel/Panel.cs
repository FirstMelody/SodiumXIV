// SodiumXIV integration for Lightwarden 2.2.3. AGPL-3.0-or-later.
using Dalamud.Plugin;
using Newtonsoft.Json;

namespace Lightwarden;

public sealed partial class Plugin
{
    private static string PanelDirectory => Path.Combine(PluginInterface.GetPluginConfigDirectory(),"Lightwarden");
    private Action? PanelRequest;
    private Action? PanelFrameWarning;
    private bool correctRtFile;
    internal static bool ExternalReShade { get; private set; }
    internal static string HostIni => ExternalReShade ? "ReShade.ini" : "SodiumLight.ini";
    private volatile bool userOnly;
    private bool previousGpose,previousCutscene,previousHidden;
    private static readonly object selfTestGate = new();
    private static GameSelfTest? cachedSelfTest;
    private int mapFamiliesWarmStarted;
    public static void PrewarmPanel(IDalamudPluginInterface pi, Dalamud.Plugin.Services.ISigScanner scanner)
    {
        Zh.Warm();
        bool allowUnverified = true;
        try
        {
            var profile = ReadProfile(Path.Combine(pi.GetPluginConfigDirectory(), "Lightwarden"),
                Directory.GetParent(pi.GetPluginConfigDirectory())!.FullName);
            if (profile != null) allowUnverified = profile.SelfTestUnverified;
        }
        catch { }
        GetOrRunSelfTest(scanner, allowUnverified);
    }
    private static GameSelfTest GetOrRunSelfTest(Dalamud.Plugin.Services.ISigScanner scanner, bool allowUnverified)
    {
        var cached = Volatile.Read(ref cachedSelfTest);
        if (cached != null && cached.AllowUnverified == allowUnverified && cached.Error.Length == 0) return cached;
        var result = GameSelfTest.FromGame(scanner, allowUnverified);
        if (result.Error.Length == 0)
        {
            lock (selfTestGate)
            {
                cachedSelfTest = result;
            }
        }
        return result;
    }
    private void StartMapFamiliesWarmup()
    {
        if (Interlocked.CompareExchange(ref mapFamiliesWarmStarted, 1, 0) != 0) return;
        _ = Task.Run(() =>
        {
            lock (zoneLock)
            {
                if (mapFamilies == null && !mapFamiliesBroken)
                {
                    try { LoadMapFamilies(); }
                    catch (Exception ex)
                    {
                        mapFamiliesBroken = true;
                        Log.Warning($"Lightwarden: couldn't read which zones share a map ({ex.Message}): each zone keeps its own light edits.");
                    }
                }
            }
        });
    }
    public static IDisposable CreatePanel(IDalamudPluginInterface pi, Action request, out Action<bool> draw, out Func<bool> enabled,
        Func<(float Ms,int Load)> sample, bool shared, out Action<bool> setUserOnly, Action<string> report, Func<(int Load,int Memory)> relief, Action frameWarning)
    {
        ExternalReShade=shared;
        bool existing=File.Exists(Path.Combine(pi.GetPluginConfigDirectory(),"Lightwarden","settings.json"));
        var plugin=pi.Create<Plugin>() ?? throw new InvalidOperationException("无法初始化光照控制器");
        setUserOnly=value=>{
            plugin.userOnly=value;
            if(value)return;
            plugin.gameOwnToggled=false;
            if(!plugin.config.Enabled){
                plugin.config.Enabled=true;
                plugin.MarkConfigChanged();
            }
        };
        plugin.previousGpose=pi.UiBuilder.DisableGposeUiHide;
        plugin.previousCutscene=pi.UiBuilder.DisableCutsceneUiHide;
        plugin.previousHidden=pi.UiBuilder.DisableUserUiHide;
        plugin.PanelRequest=request;
        plugin.PanelFrameWarning=frameWarning;
        plugin.readRelief=relief;
        plugin.InitPerformance(sample,report,existing);
        draw=plugin.RenderPanel;
        enabled=()=>plugin.LwOn;
        return plugin;
    }
    private void RestoreUi()
    {
        if(PanelRequest==null)return;
        PanelRequest=null;
        PanelFrameWarning=null;
        readPerformance=null;
        readRelief=null;
        reportPerformance=null;
        var ui=PluginInterface.UiBuilder;
        ui.DisableGposeUiHide=previousGpose;
        ui.DisableCutsceneUiHide=previousCutscene;
        ui.DisableUserUiHide=previousHidden;
    }
    private void RenderPanel(bool visible)
    {
        if(!loaded)return;
        if(!visible && window.IsOpen)window.OnClose();
        window.IsOpen=visible;
        if(visible){
            DrawPerformance();
            window.Draw();
        }
    }
    private static Configuration? PanelRead()
    {
        Directory.CreateDirectory(PanelDirectory);
        return ReadProfile(PanelDirectory,Directory.GetParent(PluginInterface.GetPluginConfigDirectory())!.FullName);
    }
    private static void HostOutput(Configuration settings)
    {
        settings.HomeOn=settings.HomeAuto=false;
        settings.DlssControls=settings.DlssHook=settings.DlssJitterMatch=settings.DlssSizeLive=false;
        settings.DlssOnLight=settings.LightAfter=settings.FsrOn=settings.GposeKeepSize=false;
    }
    private static Configuration? ReadProfile(string directory,string root)
    {
        var path=Path.Combine(directory,"settings.json");
        bool import=!File.Exists(path);
        if(import)path=Path.Combine(root,"Lightwarden.json");
        if(!File.Exists(path))return null;
        var settings=JsonConvert.DeserializeObject<Configuration>(File.ReadAllText(path),new JsonSerializerSettings{TypeNameHandling=TypeNameHandling.None})
            ?? throw new InvalidDataException("光照配置为空");
        HostOutput(settings);
        if(import){
            settings.HdrOwn=settings.HdrOutput=false;
            var presets=Path.Combine(Path.GetDirectoryName(path)!,"Lightwarden","presets");
            if(Directory.Exists(presets)){
                var target=Directory.CreateDirectory(Path.Combine(directory,"presets"));
                foreach(var file in Directory.EnumerateFiles(presets,"*"+PresetCore.Extension)){
                    var dest=Path.Combine(target.FullName,Path.GetFileName(file));
                    if(!File.Exists(dest))File.Copy(file,dest);
                }
            }
            WriteProfile(directory,settings);
        }
        return settings;
    }
    private static void PanelSave(Configuration value)=>WriteProfile(PanelDirectory,value);
    private static void WriteProfile(string directory,Configuration value)
    {
        HostOutput(value);
        var path=Path.Combine(Directory.CreateDirectory(directory).FullName,"settings.json");
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllText(temp,JsonConvert.SerializeObject(value,Formatting.Indented));
            File.Move(temp,path,true);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
}

internal static class Zh
{
    private static readonly Dictionary<string,string> words=Load();
    internal static void Warm(){ _ = words.Count; }
    private static Dictionary<string,string> Load()
    {
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var name in new[]{"zh.tsv","manual.tsv","tips.tsv"}){
            using var reader=new StreamReader(typeof(Zh).Assembly.GetManifestResourceStream("Lightwarden."+name)!);
            while(reader.ReadLine() is {} line){
                int tab=line.IndexOf('\t');
                if(tab>0)result[line[..tab].Replace("\\n","\n")]=line[(tab+1)..].Replace("\\n","\n");
            }
        }
        return result;
    }
    private static string TextSingle(string s)
    {
        if(string.IsNullOrEmpty(s))return s;
        if(words.TryGetValue(s.Trim(),out var zh))return zh;
        if(s.StartsWith("Shadows, reflections, water and bounced light from rays through the whole zone",StringComparison.Ordinal))
            return "追踪场景内的阴影、反射、水面和间接光，需支持 DX12 光追的显卡。";
        if(s.StartsWith("For the most frames: Lightwarden's reflections",StringComparison.Ordinal))
            return "使用游戏原有的反射、间接光、雾、云和泛光，保留柔和阴影、环境遮蔽、皮肤与调色。";
        if(s.StartsWith("The author's own look,",StringComparison.Ordinal))return "作者默认预设";
        if(s.StartsWith("Keeps Lightwarden's effects on while",StringComparison.Ordinal))return "加载画面淡入淡出时仍保留效果，避免短暂闪回原画。";
        if(s.StartsWith("Sets every row below at once.",StringComparison.Ordinal))return "同时调整下方所有画质选项。极高保留全部细节，降低档位可以提高帧率。各项档位不一致时显示自定义。";
        if(s.StartsWith("Custom: a row's settings",StringComparison.Ordinal))return "自定义表示此项参数与内置档位不一致。";
        if(s.StartsWith("Type part of a setting's name",StringComparison.Ordinal))return "输入中英文设置名，例如薄雾或阴影，点击结果跳转。";
        if(s.StartsWith("The key for \"The game's own picture\"",StringComparison.Ordinal))return "设置原画对比快捷键。关闭面板后仍有效，建议搭配组合键避免输入时误触。";
        if(s.StartsWith("Options marked \"(experimental)\"",StringComparison.Ordinal))return "显示所有页面中尚未启用的实验选项。";
        if(s.StartsWith("On: every setting, in tabs",StringComparison.Ordinal))return "打开后显示全部分类，关闭后只显示常用设置。";
        return s;
    }
    internal static string Text(string s)
    {
        if(string.IsNullOrEmpty(s))return s;
        var single=TextSingle(s);
        if(!ReferenceEquals(single,s))return single;
        if(s.Contains("\n\n",StringComparison.Ordinal)){
            var parts=s.Split("\n\n");
            var changed=false;
            for(int i=0;i<parts.Length;i++){
                var t=TextSingle(parts[i]);
                if(!ReferenceEquals(t,parts[i])){parts[i]=t;changed=true;}
            }
            if(changed)return string.Join("\n\n",parts);
        }
        return s;
    }
    internal static string Label(string s)
    {
        if(string.IsNullOrEmpty(s)||s.StartsWith("##",StringComparison.Ordinal))return s;
        int at=s.IndexOf("##",StringComparison.Ordinal);
        var name=at<0?s:s[..at].TrimEnd();
        var zh=Text(name);
        return zh==name?s:zh+"###"+s;
    }
    internal static string[] Options(string[] a)=>Array.ConvertAll(a,Text);
    internal static string Options(string s)=>string.Join('\0',Options(s.Split('\0')));
}
