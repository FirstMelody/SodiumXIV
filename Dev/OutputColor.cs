using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static TerraFX.Interop.Windows.Windows;

namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration
{
    // Matches fgcolor::Info. Keep the reported DXGI format separate from
    // the actual buffer even on failure, so reports can diagnose wrappers.
    [StructLayout(LayoutKind.Sequential)]
    private struct ColorInfo {
        public uint Reported,Actual,Samples,Space,Width,Height;
    }
    private delegate* unmanaged<nint*,nint*,void*,char*,int,ColorInfo*,int,int> unifiedOpenColor;
    private delegate* unmanaged<nint*,nint*,void*,char*,void*,ColorInfo*,int,int> standaloneOpenColor;
    private volatile int rgb10Mode;
    private int sessionRgb10;
    internal volatile bool SawRgb10,ScRgb;
    private bool ColorNeedsRestart=>engine!=0&&SawRgb10&&sessionRgb10!=rgb10Mode;
    private const int ColorChanged=-4102;
    private const int OutputSizeMismatch=-4109;
    private int resizeRetries;
    private long resizeWindow;
    private const int LegacyBridgeMismatch=-4107;
    private bool pendingColorChange;
    private long colorWindow;
    private int colorRestarts;
    internal volatile string ColorReport="";
    internal volatile string ColorLabel="";
    internal bool WideColor=>ColorLabel.Length!=0;
    // Pre-colour bridges only accept single-sampled RGBA8. A wrapper can
    // advertise exactly that while supplying RGB10 even on an SDR desktop.
    // Detect it before the old worker starts, never by its build-specific
    // negative source line number (e.g. -1116 on 0.16.15).
    private static int LegacyColorError(uint format,uint samples)=>samples!=1?-4101:format switch{
        28=>0,24 or 10=>LegacyBridgeMismatch,_=>-4101
    };
    private static int CheckLegacyColor(void* source,out ColorInfo info){
        info=default;
        var chain=(IDXGISwapChain*)source;
        DXGI_SWAP_CHAIN_DESC declared;
        if(chain==null||chain->GetDesc(&declared)<0)return 0;
        ID3D11Texture2D* buffer=null;
        if(chain->GetBuffer(0,__uuidof<ID3D11Texture2D>(),(void**)&buffer)<0||buffer==null)return 0;
        try{
            D3D11_TEXTURE2D_DESC d;
            buffer->GetDesc(&d);
            // Do not turn a resize race into a persistent rejection.
            if(d.Width!=declared.BufferDesc.Width||d.Height!=declared.BufferDesc.Height)return 0;
            info=new(){Reported=(uint)declared.BufferDesc.Format,Actual=(uint)d.Format,
                Samples=d.SampleDesc.Count,Width=d.Width,Height=d.Height};
            return LegacyColorError(info.Actual,info.Samples);
        }finally{buffer->Release();}
    }
    private static string FormatName(uint format)=>format switch{
        28=>"RGBA8",24=>"RGB10A2",10=>"RGBA16F",87=>"BGRA8",_=>$"DXGI {format}"
    };
    private static string ColorName(uint format,uint space)=>(format,space) switch{
        (24,12)=>"HDR10 · PQ / BT.2020",
        (24,0)=>"10 位 SDR",
        (10,1)=>"scRGB · FP16",
        (28,0)=>"8 位 SDR",
        _=>"未识别色彩空间"
    };
    private void RecordColor(ColorInfo info,int result,int mode){
        ColorLabel="";
        SawRgb10=info.Actual==24;
        ScRgb=result==0&&info.Actual==10&&info.Space==1;
        sessionRgb10=mode;
        if(info.Width==0){ColorReport="";return;}
        var label=ColorName(info.Actual,info.Space);
        if(result==0&&info.Actual!=28)ColorLabel=label;
        var selected=result==0?"请求 "+label+(SawRgb10&&mode!=0?"（手动）":""):"预检未通过";
        ColorReport=$"交换链声明 {FormatName(info.Reported)} · 实际后缓冲 {FormatName(info.Actual)} {info.Width}×{info.Height} ×{info.Samples} 采样 · {selected}";
        log(ColorReport);
    }
    private static string ColorError(int code)=>code switch{
        -4101=>"后缓冲格式或采样不支持，请使用单采样 RGBA8、RGB10A2 或 RGBA16F",
        ColorChanged=>"游戏后缓冲或显示器色彩模式已变化，请重新启用输出",
        -4103=>"显示器或补帧运行库无法启用目标色彩空间，请检查 Windows HDR 设置",
        -4104=>"XeFG 和兼容版 DLSSG 暂不支持 FP16 scRGB，请改用 HDR10 或 FSR FG",
        -4105=>"输出交换链的真实格式或尺寸不匹配，请检查其他画面插件",
        -4106=>"无法判断 10 位后缓冲的显示模式，请检查当前显示器后重试",
        -4108=>"输出尺寸超出 Direct3D 纹理范围或原窗口尺寸小于 640×360",
        OutputSizeMismatch=>"游戏输出分辨率与窗口客户区或深度纹理尺寸不匹配，请检查窗口设置",
        -4110=>"当前显卡不支持补帧所需的 Direct3D 功能或输出纹理格式",
        -4111=>"ReShade 组件（如 RenoDX HDR10）接管了后缓冲，当前方式取不到画面，请在 ReShade 中启用 SodiumXIV 并改用常驻 Flip",
        LegacyBridgeMismatch=>"当前补帧桥仅支持 8 位 RGBA8，请更新 SodiumXIV 及其原生桥并重启游戏",
        _=>""
    };
    // The native colour gate runs before launching the presentation worker.
    // Retry once with an installed FP16-capable engine, never mutate preferences.
    private bool TryScRgbFallback(int code,ColorInfo info){
        if(code!=-4104||info.Actual!=10||info.Space!=1||info.Samples!=1||trialRequested||
           !Combined||(!IntelActive&&!DlssActive)||pendingMode!=null||session!=0||engine!=0||
           Runtimes.Missing(OutputMode.FsrFlip)!=null)return false;
        CloseCombined();
        pendingMode=OutputMode.FsrFlip;
        pendingTrial=false;
        ComboNote("当前引擎不支持 FP16 scRGB，本次改用 FSR FG + Flip，保留已保存的引擎设置");
        return true;
    }
    private void StopColorOutput(int code){
        if(code==OutputSizeMismatch){
            // During a resize the HWND and the swap chain can update in
            // different frames. Preserve the requested mode, with a limit.
            long now=Environment.TickCount64;
            if(now-resizeWindow>=60000){resizeWindow=now;resizeRetries=0;}
            if(!trialRequested&&pendingMode==null&&WantsFlip(ActiveMode)&&resizeRetries<3){
                ++resizeRetries;
                RestartWindowOutput(now);
                Flip=false; // No session exists yet on the open failure path.
            }else{
                ComboFail(ColorError(code));
                CloseCombined();
            }
            return;
        }
        // Never re-open the same unsupported surface once per auto-recovery
        // window. An explicit request re-arms Flip without changing preferences.
        flipBlocked=true;
        string reason=ColorError(code);
        if(ColorReport.Length!=0)reason+=" · "+ColorReport;
        if(engine!=0)reason+=$" · 0x{detail(engine):X8}";
        ComboFail(reason);
        CloseCombined();
    }
    private void RebuildColorOutput(long now){
        if(now-colorWindow>=60000){colorWindow=now;colorRestarts=0;}
        if(++colorRestarts>3){StopColorOutput(ColorChanged);return;}
        RestartWindowOutput(now);
        ComboNote("后缓冲或显示器色彩模式变化，正在重新检测输出");
    }
}
