namespace FramePerfect;

// See BindFailure in DlssG/Backend.h. Older resident hosts have no snapshot.
internal sealed record StreamlineBinding(uint Step,uint Raw,uint Flags,string Bridge)
{
    internal static string DetectBridge(Func<string,nint> module){
        const string dx11="dlss5-dx11-bridge.addon64",legacy="dlss5-bridge.addon64";
        return module(dx11)!=0?dx11:module(legacy)!=0?legacy:"";
    }

    private bool MissingPointer=>(Flags&4)!=0;
    private bool Dropped=>(Flags&3)==1;
    internal bool PossibleNrConflict=>Bridge.Length!=0&&!MissingPointer&&
        (Step==0&&Raw==19||Step is 3 or 4&&(Dropped||Raw is 15 or 31 or 34 or 36));

    internal string Message=>PossibleNrConflict
        ? "疑似外置 NR 冲突，可停用外置 NR 后重启游戏或改用 FSR FG"
        : MissingPointer?"补帧接口缺失，请更新运行库并重启游戏"
        : Step switch{
            3 or 4=>"帧生成组件启动失败，请重启游戏或改用 FSR FG",
            5 or 6 or 7=>"Reflex 启动失败，请重启游戏或改用 FSR FG",
            _=>"Streamline 设备不可用，请换引擎或重启游戏"
        };

    private string Operation=>Step switch{
        1=>"QueryInterface(IDXGIFactory2)",2=>"slSetD3DDevice",
        3=>"slDLSSGSetOptions",4=>"slDLSSGGetState",5=>"slReflexSetOptions",
        6=>"slReflexSleep",7=>"slPCLSetMarker",8=>"slUpgradeInterface",
        9=>"slGetFeatureFunction",10=>"slGetNewFrameToken",11=>"slSetConstants",
        12=>"slSetTagForFrame",0=>"旧宿主未记录步骤",_=>$"步骤 {Step}"
    };
    private string Result=>MissingPointer?"接口为空":Step==1?"HRESULT":Step==0?"旧桥返回值":Raw switch{
        15=>"eErrorNGXFailed",19=>"eErrorInvalidIntegration",21=>"eErrorNotInitialized",
        28=>"eErrorMissingOrInvalidAPI",31=>"eErrorFeatureMissing",32=>"eErrorFeatureNotSupported",
        33=>"eErrorFeatureMissingHooks",34=>"eErrorFeatureFailedToLoad",36=>"eErrorFeatureMissingDependency",
        _=>"sl::Result"
    };
    private string Stage=>Step is >=3 and <=7?$"slGetFeatureFunction({Operation})":Operation;
    internal string Detail=>$"Streamline 绑定失败 · -3106 · {Stage} · {Result} 0x{Raw:X8}"+
        (Step==0?"":$" · sl.dlss_g.dll {(Flags&1)!=0} → {(Flags&2)!=0}")+
        $" · 外置 NR 桥 {(Bridge.Length==0?"未加载":Bridge)}";
}
