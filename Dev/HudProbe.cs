namespace FramePerfect;

// Follow one accepted input, without retaining game resources or logging every draw.
internal struct SceneTarget
{
    private nint candidate;
    private bool seenBack;
    // Keep only an identity for this input. Never dereference an old texture.
    internal bool Match(nint target,bool back,bool full,bool depth,bool swapDepth)
    {
        if(back){seenBack=true;return false;}
        if(seenBack||target==0||!full)return false;
        if(!depth){candidate=target;return false;}
        return swapDepth&&candidate==target;
    }
}

internal struct HudProbe
{
    internal bool Offscreen;
    internal SceneTarget Scene;
    internal bool Armed,Color,Depth,OtherDepth,Multiple;
    internal int Commands,Result;
    internal void Target(bool single,bool back,bool depth)
    {
        Commands++;
        if(!single){Multiple=true;return;}
        if(!back){OtherDepth|=depth;return;}
        if(depth)Depth=true;
        else Color=true;
    }

    internal string Reason => Result switch{
        1=>"已捕获",
        -1=>"输入未就绪",
        -2=>"重复保存",
        -3=>"读取后缓冲失败",
        -4=>"尺寸或格式不匹配",
        -5=>"设备不匹配",
        -8=>"离屏纹理格式不支持",
        -9=>"离屏纹理转换失败",
        -6=>"捕获条件变化",
        -7=>"目标回调异常",
        _ when !Armed=>"未接入目标回调",
        _ when Commands==0=>"超分后无目标切换",
        _ when Color&&Depth=>"深度早于颜色",
        _ when Color=>"颜色后未绑定同目标深度",
        _ when Depth=>"只有深度绑定",
        _=>"未匹配单个后缓冲"
    };
}

internal sealed class HudWindow
{
    private int count,success,offscreen,armed,observed,color,attempted;
    private HudProbe missed;
    internal void Add(HudProbe probe,bool captured)
    {
        count++;
        if(probe.Armed)armed++;
        if(probe.Commands>0)observed++;
        if(probe.Color)color++;
        if(probe.Result!=0&&probe.Result!=-7)attempted++;
        if(captured){success++;if(probe.Offscreen)offscreen++;}
        else missed=probe;
    }
    internal string Finish()
    {
        if(count==0)return "";
        var result=$"游戏 UI 前底图 {success}/{count}";
        if(offscreen>0)result+=$" · 离屏 {offscreen}";
        if(count!=success)
            result+=$" · 监听 {armed} / 有命令 {observed} / 颜色 {color} / 匹配 {attempted} · 末次失败 {missed.Reason} · 目标命令 {missed.Commands} · 其他目标带深度 {missed.OtherDepth} · 非单目标 {missed.Multiple}";
        Reset();
        return result;
    }
    internal void Reset(){count=success=offscreen=armed=observed=color=attempted=0;missed=default;}
}
