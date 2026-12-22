namespace FramePerfect;

// Follow one accepted input, without retaining game resources or logging every draw.
internal struct SceneTarget
{
    private nint candidate;
    private bool seenBack;
    internal bool LatePair,FullDepth,SameColor,UiDepth;
    // Keep only an identity for this input. Never dereference an old texture.
    internal bool Match(nint target,bool back,bool full,bool depth,bool uiDepth,bool allowLate=false)
    {
        if(back){seenBack=true;return false;}
        if(target==0||!full)return false;
        if(!depth){candidate=target;return false;}
        FullDepth=true;
        SameColor|=candidate==target;
        UiDepth|=uiDepth;
        if(!uiDepth||candidate!=target)return false;
        if(!seenBack)return true;
        LatePair=true;
        return allowLate;
    }
}

internal enum HudRoute { None,Direct,Offscreen,Late,Bound,Draw,Difference }

internal struct HudRouter
{
    private int misses,late,stable,backoff;
    private HudRoute candidate;
    private (nint Engine,uint Width,uint Height,int Channel,int Mode) key;
    internal HudRoute Locked=>stable>=30?candidate:HudRoute.None;
    internal bool Enabled=>late>=3;
    internal bool CheckOffscreen=>Locked!=HudRoute.Direct;
    internal bool CheckBound=>candidate==HudRoute.Bound||misses>=3&&backoff==0;
    internal bool CheckDraw=>candidate==HudRoute.Draw||misses>=3&&backoff==0;
    internal bool CheckDifference=>candidate==HudRoute.Difference||misses>=6&&backoff==0;
    internal void Begin(nint engine,uint width,uint height,int channel,int mode,bool reset)
    {
        var next=(engine,width,height,channel,mode);
        if(reset||key!=next){this=default;key=next;}
    }
    internal void Complete(HudProbe probe,bool captured)
    {
        if(captured){
            var route=probe.DrawCapture?HudRoute.Draw:probe.Difference?HudRoute.Difference:probe.BoundCapture?HudRoute.Bound:probe.LateCapture?HudRoute.Late:
                probe.Offscreen?HudRoute.Offscreen:HudRoute.Direct;
            stable=probe.Unverified?0:candidate==route?Math.Min(30,stable+1):1;
            candidate=route;
            if(route!=HudRoute.Difference)late=route==HudRoute.Late?3:0;
            misses=backoff=0;
            return;
        }
        if(probe.Color&&!probe.Depth&&probe.Scene.LatePair&&probe.Result==0)late=Math.Min(3,late+1);
        else if(Locked!=HudRoute.Late)late=0;
        if(backoff>0){--backoff;return;}
        if(++misses>=3){
            stable=0;candidate=HudRoute.None;
            if(misses>=15){backoff=60;misses=3;}
        }else if(Locked==HudRoute.None)stable=0;
    }
}

internal struct HudProbe
{
    internal bool Offscreen,LateCapture,BoundCapture,DrawCapture,Difference;
    internal bool Unverified=>(DrawCapture||Difference)&&Result==-10;
    private bool boundChecked;
    internal bool TryCheckBinding(){
        if(boundChecked||Scene.LatePair)return false;
        boundChecked=true;
        return true;
    }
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
        -10=>"候选底图尚未通过 GPU 验证",
        -11=>"后台准备离屏底图资源",
        -12=>"ReShade 组件接管了后缓冲，取不到 UI 前画面",
        -6=>"捕获条件变化",
        -7=>"目标回调异常",
        _ when !Armed=>"未接入目标回调",
        _ when Commands==0=>"超分后无目标切换",
        _ when Color&&Depth=>"深度早于颜色",
        _ when Scene.LatePair=>"等待确认延后离屏匹配",
        _ when Scene.FullDepth=>$"离屏深度未匹配（同颜色 {Scene.SameColor} / 界面深度 {Scene.UiDepth}）",
        _ when Color=>"颜色后未绑定同目标深度",
        _ when Depth=>"只有深度绑定",
        _=>"未匹配单个后缓冲"
    };
}

internal sealed class HudWindow
{
    private int count,success,offscreen,late,bound,draw,difference,armed,observed,color,attempted;
    private HudProbe missed;
    internal void Add(HudProbe probe,bool captured)
    {
        count++;
        if(probe.Armed)armed++;
        if(probe.Commands>0)observed++;
        if(probe.Color)color++;
        if(probe.Result!=0&&probe.Result!=-7)attempted++;
        if(captured){success++;if(probe.Offscreen)offscreen++;if(probe.LateCapture)late++;}
        else missed=probe;
        if(captured&&probe.BoundCapture)bound++;
        if(captured&&probe.DrawCapture)draw++;
        if(captured&&probe.Difference)difference++;
    }
    internal string Finish()
    {
        if(count==0)return "";
        var result=$"游戏 UI 前底图 {success}/{count}";
        if(offscreen>0)result+=$" · 离屏 {offscreen}";
        if(late>0)result+=$" · 延后匹配 {late}";
        if(bound>0)result+=$" · D3D11 绑定 {bound}";
        if(draw>0)result+=$" · D3D11 绘制 {draw}";
        if(difference>0)result+=$" · 超分候选 {difference}";
        if(count!=success)
            result+=$" · 监听 {armed} / 有命令 {observed} / 颜色 {color} / 匹配 {attempted} · 末次失败 {missed.Reason} · 目标命令 {missed.Commands} · 其他目标带深度 {missed.OtherDepth} · 非单目标 {missed.Multiple}";
        Reset();
        return result;
    }
    internal void Reset(){count=success=offscreen=late=bound=draw=difference=armed=observed=color=attempted=0;missed=default;}
}
