namespace FramePerfect;

internal enum PresetGpu { NonRtx, Rtx20Or30, Rtx40, Rtx50, OtherRtx }

// Runtime availability is checked at Apply. A missing component should not
// silently turn the recommendation into a different engine.
internal readonly record struct PresetDevice(string Adapter,bool Rtx,bool Flip,int Hz,uint Width,uint Height,int DedicatedMiB)
{
    internal PresetGpu Gpu=>!Rtx?PresetGpu.NonRtx:
        FrameGeneration.CompatibleGpu(Adapter)?PresetGpu.Rtx20Or30:
        FrameGeneration.IsAdaGaming(Adapter)?PresetGpu.Rtx40:
        FrameGeneration.ModernGpu(Adapter)?PresetGpu.Rtx50:PresetGpu.OtherRtx;
    // Workstation RTX devices may have DLSS SR without a supported CUDA FG route.
    internal OutputMode RecommendedGeneration=>Gpu switch{
        PresetGpu.Rtx20Or30 or PresetGpu.Rtx40 or PresetGpu.Rtx50=>OutputMode.CudaFlip,
        PresetGpu.NonRtx=>OutputMode.IntelFlip,
        _=>OutputMode.Native
    };
    internal bool SmallMemory=>DedicatedMiB is >0 and <7*1024;
    internal bool HasSize=>Width>0&&Height>0;

    internal PresetOverride ModelFor(DlssMode mode)=>Gpu switch{
        PresetGpu.Rtx20Or30=>PresetOverride.K,
        PresetGpu.Rtx40 or PresetGpu.Rtx50=>mode==DlssMode.UltraPerformance?PresetOverride.L:PresetOverride.M,
        PresetGpu.OtherRtx=>PresetOverride.NvidiaDefault,
        _=>PresetOverride.Game
    };

    // The startup override is independent of the four manually applied profiles.
    private PresetScale StartupScale(){
        const string prefix="GeForce RTX 50";
        int index=Adapter.IndexOf(prefix,StringComparison.OrdinalIgnoreCase);
        bool high=Rtx&&index>=0&&Adapter.Length>=index+prefix.Length+2&&
            int.TryParse(Adapter.AsSpan(index+prefix.Length,2),out int tier)&&tier>=70;
        return Height switch{
            <936=>PresetScale.Native,
            <1300=>high?PresetScale.Native:PresetScale.Custom(.8f),
            <1800=>high?PresetScale.Custom(.85f):PresetScale.High,
            <2880=>high?PresetScale.Quality:PresetScale.Balanced,
            _=>PresetScale.Half
        };
    }

    internal bool ApplyStartupScale(Configuration c){
        if(c.StartupScaleApplied||!HasSize)return false;
        c.StartupScaleApplied=true;
        var scale=StartupScale();
        if(Rtx){
            if(c.Enabled&&c.Mode!=DlssMode.GameDefault)return false;
            if(!c.Enabled||c.Preset==PresetOverride.Game)c.Preset=ModelFor(scale.Mode);
            c.Mode=scale.Mode;
            c.CustomScalePercent=scale.Ratio*100;
            c.LockResolution=true;
            c.Enabled=true;
        }else{
            if(c.XeSpatialMode!=0)return false;
            c.XeSpatialMode=scale.XeMode;
            c.XeSpatialPercent=scale.Ratio*100;
            c.XeSpatialLock=true;
        }
        return true;
    }

    // Use the swap-chain output, never the fluctuating internal render size.
    // In particular a 5120×1440 display must not get 480-line input.
    internal PresetScale Scale(int index){
        bool uhd=Width>=3840&&Height>=2160;
        var fast=Gpu is PresetGpu.Rtx40 or PresetGpu.Rtx50?PresetScale.Ultra:PresetScale.Fast;
        var (quality,balanced,smooth,latency)=(Width,Height) switch{
            (>=5120,>=2880)=>(PresetScale.Half,fast,fast,fast),
            _ when uhd=>(PresetScale.Quality,PresetScale.Half,fast,PresetScale.Half),
            (_,>=1800)=>(PresetScale.Quality,PresetScale.Balanced,PresetScale.Half,PresetScale.Half),
            (_,>=1300)=>(PresetScale.High,PresetScale.Quality,PresetScale.Balanced,PresetScale.Balanced),
            (_,>=1080)=>(PresetScale.Native,PresetScale.High,PresetScale.Quality,PresetScale.Quality),
            (_,>=936)=>(PresetScale.Native,PresetScale.Native,PresetScale.High,PresetScale.High),
            _=>(PresetScale.Native,PresetScale.Native,PresetScale.Native,PresetScale.Native)
        };
        return index switch{0=>quality,1=>balanced,2=>smooth,3=>latency,_=>throw new ArgumentOutOfRangeException(nameof(index))};
    }
}

// Pair the two engines by input size, not by their different quality labels.
internal readonly record struct PresetScale(DlssMode Mode,int XeMode,float Ratio)
{
    internal static PresetScale Custom(float ratio)=>new(DlssMode.Custom,XeScale.Custom,ratio);
    internal static readonly PresetScale Native=new(DlssMode.Dlaa,1,1);
    internal static readonly PresetScale High=new(DlssMode.Custom,2,1/1.3f);
    internal static readonly PresetScale Quality=new(DlssMode.Quality,3,2f/3);
    internal static readonly PresetScale Balanced=new(DlssMode.Balanced,4,.58f);
    internal static readonly PresetScale Half=new(DlssMode.Performance,5,.5f);
    internal static readonly PresetScale Fast=new(DlssMode.Custom,6,1/2.3f);
    internal static readonly PresetScale Ultra=new(DlssMode.UltraPerformance,7,1f/3);
    internal static float RatioFor(DlssMode mode)=>mode switch{
        DlssMode.Dlaa=>Native.Ratio,DlssMode.Quality=>Quality.Ratio,DlssMode.Balanced=>Balanced.Ratio,
        DlssMode.Performance=>Half.Ratio,DlssMode.UltraPerformance=>Ultra.Ratio,_=>0
    };
}

// Null leaves the corresponding module untouched, including on older profiles.
public sealed record NrProfile(bool Enabled,string Settings,bool RenoDx=false);
public sealed record LightProfile(bool Enabled,string Settings,int Mix);
public sealed record GraphicsPreset
{
    public string Name {get;init;}="";
    public DlssMode Mode {get;init;}
    public PresetOverride Model {get;init;}=PresetOverride.Game;
    public bool Locked {get;init;}=true;
    public float Percent {get;init;}=66.7f;
    public float Sharpness {get;init;}
    public MotionVectorScale Motion {get;init;}
    public bool ForceXeSS {get;init;}
    public bool FsrUpscaling {get;init;}
    internal bool SkipsDlss=>ForceXeSS||FsrUpscaling;
    public int XeMode {get;init;}
    public float XePercent {get;init;}=66.7f;
    public bool XeLocked {get;init;}=true;
    public float XeSharpness {get;init;}
    public bool EarlyWait {get;init;}
    public bool AntiLag {get;init;}
    public ReflexMode Reflex {get;init;}
    public OutputSettings Output {get;init;}
    public NrProfile? Nr {get;init;}
    public LightProfile? Light {get;init;}
    // Restore the first-run startup policy only when undoing a preset.
    public bool? AutomaticGeneration {get;init;}
    public bool RestoreResolutionOnly {get;init;}

    internal static readonly string[] Names=["画质优先","均衡","流畅优先","低延迟"];
    internal static bool ValidName(string name)=>!string.IsNullOrWhiteSpace(name)&&name.Length<=24&&
        !name.Contains("##")&&!name.Any(char.IsControl)&&!Names.Contains(name,StringComparer.OrdinalIgnoreCase);

    internal static GraphicsPreset Capture(string name,Configuration c,OutputMode mode)=>new(){
        Name=name,Mode=c.Mode,Model=c.Preset,Locked=c.LockResolution,Percent=c.CustomScalePercent,
        Sharpness=c.Sharpness,Motion=c.MvScale,ForceXeSS=c.ForceXeSS,FsrUpscaling=c.FsrUpscaling,
        XeMode=c.XeSpatialMode,XeLocked=c.XeSpatialLock,XePercent=c.XeSpatialPercent,XeSharpness=c.XeSpatialSharpness,
        EarlyWait=c.EarlyFrameWait,AntiLag=c.AntiLag2,Reflex=c.Reflex,
        Output=OutputSettings.Panel(c,mode)
    };
    internal XeScale Spatial=>XeScale.From(XeMode,XePercent,XeLocked,XeSharpness);
    internal float RenderRatio(bool rtx)=>!rtx?Spatial.Ratio:Mode==DlssMode.Custom?Percent/100:PresetScale.RatioFor(Mode);

    internal GraphicsPreset BuiltIn(int index,PresetDevice device){
        var scale=device.Scale(index);
        var model=device.ModelFor(scale.Mode);
        var engine=device.RecommendedGeneration;
        // Leave at least 50/45 real frames per second in the x2 limiter
        // budget. Only offer x4 adaptive when even x4 leaves 40 FPS.
        int hz=device.Hz;
        bool generate=device.Flip&&engine!=OutputMode.Native&&(index switch{1=>hz>=100,2=>hz>=90,_=>false});
        bool adaptive=generate&&device.Rtx&&!device.SmallMemory&&index==2&&hz>=160;
        var output=ForDevice(device.Rtx,device.Flip,hz).Output with {
            Generation=generate,Multiplier=adaptive?0:2,XeMultiplier=2,
            Cadence=index switch{2=>FrameCadence.Smooth,3=>FrameCadence.LowLatency,_=>FrameCadence.Balanced},
            Limit=!generate&&index!=3&&hz is >=30 and <=360,Original=Math.Clamp(hz,30,360),
            Target=hz,Adaptive=false,FollowRefresh=generate,BalanceQueue=true,StopSlow=true,
            Protect=true,UiDetect=0,FsrUi=0
        };
        output.SelectEngine(engine switch{OutputMode.DlssFlip=>2,OutputMode.Native=>0,_=>1},device.Rtx);
        if(output.Cuda)output.Flow=device.SmallMemory?0:3; // coarse on small cards, otherwise automatic 4K reduction
        return this with {
            Name=Names[index],Nr=null,Light=null,Mode=device.Rtx?scale.Mode:DlssMode.GameDefault,Model=model,
            Percent=scale.Ratio*100,XeMode=scale.XeMode,XePercent=scale.Ratio*100,
            // DLSS is the recommendation on RTX. Elsewhere keep the chosen upscaler.
            ForceXeSS=false,FsrUpscaling=!device.Rtx&&FsrUpscaling,XeLocked=true,Locked=true,Motion=MotionVectorScale.Game,
            Sharpness=0,XeSharpness=0,EarlyWait=true,
            Reflex=Reflex==ReflexMode.Boost?ReflexMode.Boost:ReflexMode.On,Output=output
        };
    }

    internal GraphicsPreset ForDevice(bool rtx,bool flip,int refresh){
        var output=Output;
        output.Flip=flip;
        if(output.Generation){
            if(!flip)output.SelectEngine(0,rtx);
            else output.SelectEngine(!rtx&&output.EngineIndex==2?0:output.EngineIndex,rtx);
        }
        output.Multiplier=OutputSettings.ClampMultiplier(output.Multiplier);
        output.XeMultiplier=OutputSettings.ClampMultiplier(output.XeMultiplier);
        output.Flow=Math.Clamp(output.Flow,0,3);
        output.UiDetect=Math.Clamp(output.UiDetect,0,2);
        output.FsrUi=Math.Clamp(output.FsrUi,0,3);
        output.Rgb10=Math.Clamp(output.Rgb10,0,2);
        output.Original=Math.Clamp(output.Original,30,360);
        output.BackgroundLimit=OriginalFrameLimiter.ClampBackground(output.BackgroundLimit);
        output.Target=output.Adaptive?Math.Clamp(output.Target,60,480):refresh;
        output.FollowRefresh&=!output.Adaptive;
        if(!Enum.IsDefined(output.Cadence))output.Cadence=FrameCadence.Balanced;
        return NormalizeQuality() with{Output=output};
    }

    internal GraphicsPreset NormalizeQuality(){
        var xe=Spatial;
        return this with{
            Mode=Enum.IsDefined(Mode)?Mode:DlssMode.GameDefault,
            Model=Enum.IsDefined(Model)?Model:PresetOverride.Game,
            Motion=Enum.IsDefined(Motion)?Motion:MotionVectorScale.Game,
            Reflex=Enum.IsDefined(Reflex)?Reflex:ReflexMode.On,
            Sharpness=float.IsFinite(Sharpness)?Math.Clamp(Sharpness,0,1):0,
            Percent=float.IsFinite(Percent)?Math.Clamp(Percent,33,100):66.7f,
            XeMode=xe.Mode,XePercent=xe.Percent,XeLocked=xe.Locked,XeSharpness=xe.Sharpness
        };
    }
}
