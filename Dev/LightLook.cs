using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FramePerfect;

internal sealed record LightSetting(string Key,string Group,string Label,char Kind,float Min,float Max,float Default,int Offset=-1,string[]? Options=null)
{
    public float Clamp(float value)=>!float.IsFinite(value)?Default:
        Math.Clamp(Kind=='F'?value:MathF.Round(value),Min,Max);
}

internal sealed class LightLook
{
    internal static readonly uint Layout;
    internal static readonly LightSetting[] All;
    internal static readonly int Effects;
    static LightLook(){
        using var data=typeof(LightLook).Assembly.GetManifestResourceStream("SodiumLight.Controls")!;
        Layout=BitConverter.ToUInt32(SHA256.HashData(data));
        data.Position=0;
        using var reader=new StreamReader(data,Encoding.UTF8);
        var list=new List<LightSetting>();
        static float Number(string s)=>float.Parse(s,CultureInfo.InvariantCulture);
        while(reader.ReadLine() is {} line){
            var a=line.Split('|');
            list.Add(new(a[0]+"."+a[3],a[1],a[4],a[2][0],Number(a[5]),Number(a[6]),Number(a[7]),-1,a.Length==9?a[8].Split(','):null));
        }
        Effects=list.Count;
        if(Effects>64)throw new InvalidDataException("特效参数超出协议容量");
        const string light="场景光照",shadow="阴影",reflection="反射与皮肤";
        list.AddRange([
            new("Ambient",light,"环境光倍率",'F',0,2,1,312),
            new("AO",light,"环境光遮蔽",'T',0,1,0,112),
            new("AORadius",light,"遮蔽半径",'F',.05f,10,1,116),
            new("AOAmount",light,"遮蔽强度",'F',0,4,.8f,120),
            new("AOQuality",light,"遮蔽质量",'I',0,5,2,132),
            new("GI",light,"全局光照",'T',0,1,0,152),
            new("GIPower",light,"间接光强度",'F',0,8,1,156),
            new("GIRadius",light,"间接光半径",'F',.25f,30,4,160),
            new("GIQuality",light,"间接光质量",'I',0,3,1,168),
            new("GIBounce",light,"反弹光比例",'F',0,1,.5f,180),
            new("GISky",light,"天空光强度",'F',0,1,.1f,224),
            new("Soft",shadow,"柔和阴影",'T',0,1,0,12),
            new("Softness",shadow,"阴影柔和度",'F',0,10,1,16),
            new("Pcf",shadow,"滤波采样数",'I',8,64,16,28),
            new("Search",shadow,"搜索采样数",'I',4,32,8,32),
            new("Temporal",shadow,"时间滤波",'T',0,1,1,40),
            new("Contact",shadow,"接触阴影",'T',0,1,0,88),
            new("Length",shadow,"接触长度",'F',0,2,.15f,92),
            new("Strength",shadow,"接触强度",'F',0,1,.9f,96),
            new("Reflection",reflection,"屏幕空间反射",'T',0,1,0,192),
            new("ReflectPower",reflection,"反射强度",'F',0,4,1,196),
            new("ReflectQuality",reflection,"反射质量",'I',0,3,1,200),
            new("Skin",reflection,"皮肤柔化",'T',0,1,0,288),
            new("SkinQuality",reflection,"皮肤质量",'I',0,3,1,292),
            new("SkinSoft",reflection,"柔化强度",'F',.1f,4,1,296)
        ]);
        All=list.ToArray();
    }
    // Old installers set Enabled automatically, so it cannot represent an opt-in.
    public bool MasterEnabled {get;set;}
    public bool Managed {get;set;}
    public Dictionary<string,float> Current {get;set;}=new();
    public Dictionary<string,float>?[] Slots {get;set;}=new Dictionary<string,float>?[3];

    private const string ClipboardPrefix="SodiumXIV.LightLook/1:";
    internal string Export()=>ClipboardPrefix+JsonSerializer.Serialize(Current);
    internal void Import(string text){
        text=text.Trim();
        if(text.Length>1024*1024 || !text.StartsWith(ClipboardPrefix,StringComparison.Ordinal))
            throw new InvalidDataException();
        var values=JsonSerializer.Deserialize<Dictionary<string,float>>(text.AsSpan(ClipboardPrefix.Length))
            ??throw new InvalidDataException();
        if(values.Count!=All.Length || All.Any(s=>!values.TryGetValue(s.Key,out var v) ||
            !float.IsFinite(v)||v!=s.Clamp(v)))throw new InvalidDataException();
        Apply(values);
    }

    internal void Apply(Dictionary<string,float> values){
        Current=All.ToDictionary(x=>x.Key,x=>x.Clamp(values.GetValueOrDefault(x.Key,x.Default)));
        foreach(var s in All.Where(x=>x.Kind=='T'&&Current[x.Key]>0))Exclusive(s);
    }
    private void Exclusive(LightSetting s){
        if(s.Group is not ("泛光" or "柔光与光晕"))return;
        var prefix=s.Key.Split('.')[0]+".";
        foreach(var x in All)
            if(x!=s&&x.Kind=='T'&&x.Key.StartsWith(prefix,StringComparison.Ordinal))Current[x.Key]=0;
    }
    internal void Set(LightSetting setting,float value){
        Current[setting.Key]=setting.Clamp(value);
        if(setting.Kind=='T'&&Current[setting.Key]>0)Exclusive(setting);
    }
    internal void Style(int style){
        Apply(new());
        if(style==1){
            Current["Bloom.LW_ConvBloom_Light"]=0;
            Current["Tonemap.Lightwarden_Tonemap"]=0;
            Current["Grade.Lightwarden_Grade"]=0;
        }else if(style==2){
            Current["DoF.Lightwarden_DoF"]=1;
            Current["Diffusion.Lightwarden_Diffusion_Light"]=1;
            Current["Light.LightTemp"]=9;
            Current["Grade.GrContrast"]=16;
            Current["Lens.Lightwarden_Lens"]=1;
            Current["Lens.LensVignette"]=.25f;
            Current["Finish.FinGrain"]=.06f;
        }
    }
    internal static LightLook Load(string path){
        LightLook result=File.Exists(path)?JsonSerializer.Deserialize<LightLook>(File.ReadAllText(path))??new():new();
        if(result.Slots?.Length!=3)result.Slots=new Dictionary<string,float>?[3];
        result.Apply(result.Current??new());
        return result;
    }
    internal void Save(string path){
        var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllText(tmp,JsonSerializer.Serialize(this));
            File.Move(tmp,path,true);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
}
