using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration
{
    private delegate* unmanaged<nint*,nint*,void*,char*,int> unifiedOpen;
    private delegate* unmanaged<nint,void*,int> unifiedSubmit,unifiedPlain;
    private delegate* unmanaged<nint,uint*,int> unifiedPoll;
    private delegate* unmanaged<nint,nint> unifiedCloseAsync;
    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeWaitHandle handle,uint milliseconds);
    private SafeWaitHandle? retiringWorker;
    private long retirementStarted;
    private bool retirementWarned;
    private volatile bool retiringIntel;
    private long lastXeLLFailure;
    private delegate* unmanaged<nint,uint*,int*,int> latencyError;
    internal volatile string XeLLDiagnostic="";
    internal bool ReserveLatency=>WantsXeLL||retiringIntel;
    internal static OutputMode XeLLRecovery(bool repeated,bool fsrAvailable)=>
        !repeated?OutputMode.IntelFlip:fsrAvailable?OutputMode.FsrFlip:OutputMode.Native;

    private bool RecoverXeLL(long now){
        if(!IntelActive||session==0||engine==0||pendingMode!=null||latencyError==null)return false;
        uint id=0;int stage=0;
        int code=latencyError(engine,&id,&stage);
        if(code==0)return false;
        string where=stage switch{-1=>"Sleep",-2=>"创建上下文",-3=>"启用等待",_=>$"标记 {stage}"};
        bool repeated=lastXeLLFailure!=0&&now-lastXeLLFailure<60000;
        lastXeLLFailure=now;
        var next=trialRequested?OutputMode.Native:!Combined?OutputMode.Flip:
            XeLLRecovery(repeated,Runtimes.Missing(OutputMode.FsrFlip)==null);
        if(next==OutputMode.Flip&&Runtimes.Missing(next)!=null)next=OutputMode.Native;
        string action=next switch{
            OutputMode.IntelFlip=>"重建 XeFG 与 XeLL",
            OutputMode.FsrFlip=>"本次改用 FSR FG + Flip",
            OutputMode.Flip=>"恢复 Flip",
            _=>"恢复游戏原生输出"
        };
        XeLLDiagnostic=$"XeLL {where} · 帧 {id} · 错误 {code} · {action}";
        // XeFG owns the XeLL context until its worker exits. Never replace
        // that context in place or enable a second latency provider alongside it.
        CloseCombined();
        if(next!=OutputMode.Native){
            pendingMode=next;pendingTrial=false;resizeAfter=now+350;
        }
        ComboNote(XeLLDiagnostic);
        return true;
    }

    // Poll only at framework boundaries. The window thread must keep servicing
    // messages while the old DX12 chain drains and posts WM_CLOSE.
    private bool Retiring(){
        if(retiringWorker==null)return false;
        var elapsed=Environment.TickCount64-retirementStarted;
        uint result=retiringWorker.IsInvalid?uint.MaxValue:WaitForSingleObject(retiringWorker,0);
        if(result==0){
            retiringWorker.Dispose();
            retiringWorker=null;
            retiringIntel=false;
            if(ComboStatus=="正在释放旧输出")ComboStatus="已关闭";
            log($"联合输出 · 工作线程已退出，耗时 {elapsed} ms");
            return true; // Give the window pump a turn before creating a new chain.
        }
        if(result!=258 || elapsed>=3000){
            pendingMode=null;
            if(!retirementWarned){
                retirementWarned=true;
                FlipStatus=Status="旧输出尚未释放，已取消切换并保留游戏原生输出";
                ComboNote(FlipStatus+$" · 等待结果 {result}");
            }
        }
        return true;
    }
    private nint session,sessionSource;
    private delegate* unmanaged<nint,int,int,uint*,int> latencyStart;
    internal bool WantsXeLL=>IntelActive&&Combined&&InWorld&&!Paused;
    internal int LatencyResult {get;private set;}
    internal string LatencyStats {get;private set;}="";
    private long latencyTicks,nextLatencyStats;
    private int latencyCalls;
    internal string LatencyLabel=>LatencyResult switch{
        1=>"XeLL 开",2=>"Anti-Lag 2 开",-1=>"XeLL 异常",-2=>"Anti-Lag 2 不可用",
        _=>WantsXeLL?"XeLL 等待中":"低延迟待机"
    };
    internal static bool WantsAntiLag(bool enabled,bool radeon,bool combined,bool intel,bool world,bool paused)=>
        enabled&&radeon&&combined&&!intel&&world&&!paused;
    internal void BeginLatency(bool amd,bool reflexReleased){
        bool request=WantsAntiLag(amd,Radeon,Combined,IntelActive,InWorld,Paused);
        if(session==0||(!IntelActive&&!Radeon)){
            LatencyResult=0;LatencyStats="";latencyCalls=0;latencyTicks=0;nextLatencyStats=0;return;
        }
        if(!Monitor.TryEnter(gate))return;
        try{
            if(disposed||session==0||engine==0||latencyStart==null)return;
            uint us=0;
            long start=System.Diagnostics.Stopwatch.GetTimestamp();
            int result=latencyStart(engine,(WantsXeLL||request)&&reflexReleased?1:0,request?1:0,&us);
            long ticks=System.Diagnostics.Stopwatch.GetTimestamp()-start;
            if(result!=LatencyResult){
                LatencyResult=result;
                LatencyStats="";latencyCalls=0;latencyTicks=0;nextLatencyStats=0;
                log("低延迟 · "+LatencyLabel);
            }
            if(result<=0)return;
            latencyTicks+=ticks;latencyCalls++;
            long now=Environment.TickCount64;
            if(now<nextLatencyStats)return;
            nextLatencyStats=now+1000;
            var ms=1000.0*latencyTicks/System.Diagnostics.Stopwatch.Frequency/latencyCalls;
            LatencyStats=$"{LatencyLabel} · 帧首调用平均 {ms:F2} ms"+
                (result==1&&us>0?$" · 最近标记至 Present 返回 {us/1000.0:F2} ms":"");
            latencyTicks=0;latencyCalls=0;
        }finally{Monitor.Exit(gate);}
    }
    private ImDrawCallback? submitCallback;
    internal volatile bool Combined;
    internal volatile bool IntelActive;
    private delegate* unmanaged<nint,void*,float*,int> intelSubmit;
    private Task<string>? intelCheck;
    internal void StartIntel(bool test=true){
        if(Combined||Flip||Enabled||session!=0||engine!=0)return;
        intelCheck=Task.Run(()=>{
            var file=Path.Combine(Runtimes.Intel.Current,"libxess_fg.dll");
            VerifyXe(file,Runtimes.Intel.Expected(file,RuntimeManager.XeFgHash));
            var ll=Path.Combine(Runtimes.Intel.Current,"libxell.dll");
            VerifyXe(ll,Runtimes.Intel.Expected(ll,RuntimeManager.XeLlHash));
            return file;
        });
        IntelActive=true;
        SetCombined(true,test);
        ComboNote("XeFG · 校验运行库并准备 XeLL");
    }
    private int SubmitIntel(){
        var manager=FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CameraManager.Instance();
        if(manager==null)return 0;
        var scene=manager->CurrentCamera;
        if(scene==null||scene->RenderCamera==null)return 0;
        var cam=scene->RenderCamera;
        float* data=stackalloc float[32];
        var view=cam->ViewMatrix;
        var projection=cam->ProjectionMatrix;
        if(sizeof(FFXIVClientStructs.FFXIV.Common.Math.Matrix4x4)!=64)return 0;
        Buffer.MemoryCopy(&view,data,64,64);
        Buffer.MemoryCopy(&projection,data+16,64,64);
        for(int i=0;i<32;i++)if(!float.IsFinite(data[i]))return 0;
        return intelSubmit(engine,(void*)sessionSource,data);
    }
    private long combinedDeadline,combinedSample,requestedAt;
    private bool trialRequested,showing;
    internal int RemainingSeconds=>!trialRequested||!showing?0:(int)Math.Max(0,(combinedDeadline-Environment.TickCount64+999)/1000);
    internal bool Preparing=>(Combined||Flip)&&!showing;
    private uint lastGenerated,lastReal,lastDisplay;
    private int skipped,slowSamples,hudCaptured,submittedInputs;
    private int gateSkips,busySkips;
    private bool captureBusy;
    private void ResetScheduleStats(){
        ScheduleStats="";
        captureBusy=false;
        Interlocked.Exchange(ref gateSkips,0);
        busySkips=0;
        if(session!=0&&readCadence!=null){
            uint ignored;
            readCadence(engine,&ignored);
        }
    }
    private void UpdateScheduleStats(int missed,int locked){
        uint peak;
        ulong packed=readCadence(engine,&peak);
        ulong count=packed&0xfffff;
        string latency=count==0?"采样中":$"{(packed>>20)/(1000.0*count):F2} ms";
        int missing=Math.Max(0,missed-locked-busySkips);
        string pending=IntelActive?"":$" · 估计待提交峰值 {peak} 帧";
        ScheduleStats=$"{ScheduleLabel} · 入队到 GPU 完成平均 {latency}{pending}\n跳过 {missed} 帧 · 队列忙 {busySkips} · 锁竞争 {locked} · 缺少输入 {missing}";
        busySkips=0;
    }
    internal volatile string ComboHud="";
    internal volatile string ComboStatus="已关闭";
    private volatile bool hasReShade;
    private delegate* unmanaged<nint,int> hasLayers;
    private delegate* unmanaged<nint,nint,int,int> beginLayers;
    private delegate* unmanaged<int,int> stageLayers;
    internal volatile string LayerStatus="";
    [ThreadStatic] private static FrameGeneration? staging;

    // ---- UI recognition: native UI mask (the game's HUD draws) or colour difference ----
    private delegate* unmanaged<int,void> uiSetMode;
    private delegate* unmanaged<nint,int> uiStatus;
    private delegate* unmanaged<int,void> fsrUiMode;
    private volatile int fsrUi;
    internal int FsrUi{
        get=>fsrUi;
        set{fsrUi=Math.Clamp(value,0,3);if(fsrUiMode!=null)fsrUiMode(fsrUi);}
    }
    private int uiDetect;
    /// <summary>0 auto, 1 always the native mask, 2 colour difference only.</summary>
    internal int UiDetect{
        get=>uiDetect;
        set{uiDetect=Math.Clamp(value,0,2);if(uiSetMode!=null)uiSetMode(uiDetect);}
    }
    internal volatile string UiStatusText="";
    private int uiReported=-1;
    private void ReportUiStatus(){
        if(uiStatus==null||engine==0)return;
        int s=uiStatus(engine);
        if(s==uiReported)return;
        uiReported=s;
        UiStatusText=s switch{
            8=>"FSR FG · AMD 双输入（完整画面 + 无 UI 底图）",
            9=>"FSR FG · 底图缺失，本帧使用完整画面",
            10=>"FSR FG · 双输入不可用，回退独立合成",
            1=>"UI 识别 · 原生遮罩",
            7=>"UI 识别 · 画面差异（未收到绘制事件，请检查 ReShade 完整插件支持）",
            6=>"UI 识别 · 原生遮罩（画面差异覆盖过大，已自动切换）",
            0=>"UI 识别 · 画面差异",
            2=>"UI 识别 · 画面差异（没有 ReShade 分层）",
            3=>"UI 识别 · 画面差异（这一帧没有 UI 前画面）",
            4=>"UI 识别 · 画面差异（未识别到游戏 UI 绘制，已自动回退）",
            5=>"UI 识别 · 画面差异（遮罩资源创建失败）",
            _=>""
        };
        if(UiStatusText.Length>0)log(UiStatusText);
    }

    internal bool BeginOutputLayers(){
        if(!hasReShade||staging!=null||Paused||(!Combined&&!SessionFlip)||!Monitor.TryEnter(gate))return false;
        try{
            var dev=Device.Instance();
            if(disposed||dev==null||dev->SwapChain==null||(nint)dev->SwapChain->DXGISwapChain!=sessionSource||
                session==0||engine==0||beginLayers==null||
                beginLayers(engine,sessionSource,PlainFrames?1:SeparateHud?2:0)==0)return false;
            staging=this;
            return true;
        }catch(Exception ex){ComboFail(ex.Message);return false;}
        finally{Monitor.Exit(gate);}
    }
    internal void EndOutputLayers(){
        try{
            int status=stageLayers(1);
            LayerStatus=status switch{
                4 when !IntelActive&&FsrUi==1=>"ReShade · 缺少底图，FSR FG 使用完整画面",
                4 when IntelActive=>"ReShade · 缺少游戏 UI 前画面，XeFG 使用完整画面插值",
                4=>"ReShade · 仅保护叠加层，缺少游戏 UI 前画面",
                3=>"ReShade · 特效与界面分层",
                2=>"ReShade · 已捕获叠加层",
                1=>"ReShade · 仅收到卫月画面",
                _=>"ReShade · 缺少画面"
            };
            if(status!=0)SubmitOutput();
        }finally{
            stageLayers(2);
            staging=null;
        }
    }
    private void LoadUnified(){
        latencyError=(delegate* unmanaged<nint,uint*,int*,int>)NativeLibrary.GetExport(module,"latencyError");
        hasLayers=(delegate* unmanaged<nint,int>)NativeLibrary.GetExport(module,"hasLayers");
        beginLayers=(delegate* unmanaged<nint,nint,int,int>)NativeLibrary.GetExport(module,"beginLayers");
        stageLayers=(delegate* unmanaged<int,int>)NativeLibrary.GetExport(module,"stageLayers");
        unifiedOpen=(delegate* unmanaged<nint*,nint*,void*,char*,int>)NativeLibrary.GetExport(module,"unifiedOpen");
        intelSubmit=(delegate* unmanaged<nint,void*,float*,int>)NativeLibrary.GetExport(module,"intelSubmit");
        unifiedSubmit=(delegate* unmanaged<nint,void*,int>)NativeLibrary.GetExport(module,"unifiedSubmit");
        unifiedPlain=(delegate* unmanaged<nint,void*,int>)NativeLibrary.GetExport(module,"unifiedPlain");
        unifiedPoll=(delegate* unmanaged<nint,uint*,int>)NativeLibrary.GetExport(module,"unifiedPoll");
        unifiedCloseAsync=(delegate* unmanaged<nint,nint>)NativeLibrary.GetExport(module,"unifiedCloseAsync");
        if(NativeLibrary.TryGetExport(module,"uiSetMode",out var mode))uiSetMode=(delegate* unmanaged<int,void>)mode;
        if(NativeLibrary.TryGetExport(module,"uiStatus",out var state))uiStatus=(delegate* unmanaged<nint,int>)state;
        if(uiSetMode!=null)uiSetMode(uiDetect);
        fsrUiMode=(delegate* unmanaged<int,void>)NativeLibrary.GetExport(module,"fsrUiMode");
        fsrUiMode(fsrUi);
    }
    private void ComboNote(string value){ComboStatus=value;log("联合输出 · "+value);}
    internal void SetCombined(bool enable,bool test=true){
        if(enable && (Enabled||Flip||engine!=0||session!=0)){
            ComboNote("请先关闭单独的插帧和 Flip。");
            return;
        }
        Limiter.ResetSample();
        ComboHud="";
        if(!enable&&session==0)IntelActive=false;
        Paused=false;
        Combined=enable;
        trialRequested=test;
        showing=false;
        requestedAt=Environment.TickCount64;
        combinedDeadline=0;
        ComboNote(enable?"等待前台游戏窗口和超分输入":session!=0?"正在释放旧输出":"已关闭");
    }
    private bool reportPlain;
    internal bool SessionFlip=>Flip&&session!=0;
    private bool TryKeepSwapChain(OutputMode mode){
        if(session==0||engine==0)return false;
        bool plain=mode==OutputMode.Flip;
        var currentBackend=IntelActive?OutputMode.IntelFlip:OutputMode.FsrFlip;
        if(plain ? !Combined : !SessionFlip||mode!=currentBackend)return false;
        reportPlain=plain;
        Combined=!plain;
        Flip=plain;
        trialRequested=pendingTrial;
        requestedAt=Environment.TickCount64;
        combinedDeadline=0;
        showing=afterEval=gotHud=sceneBound=false;
        Rate=ComboHud="";
        slowSamples=0;
        Limiter.ResetSample();
        FlipStatus=plain?"保留 Flip · 仅提交原始帧":"跟随游戏原生输出";
        ComboNote(plain?"保留交换链，切至原始帧":"保留交换链，恢复补帧");
        return true;
    }
    private bool FallBackToFlip(){
        if(trialRequested||pendingMode.HasValue||!Combined||session==0||engine==0)return false;
        pendingTrial=false;
        if(!TryKeepSwapChain(OutputMode.Flip))return false;
        LastRequest=OutputMode.Flip;
        FlipNote("连续两秒提交帧数低于游戏输入，已停用补帧并保留 Flip");
        return true;
    }
    private void CloseCombined(){
        if(session!=0)retiringIntel=IntelActive;
        IntelActive=false;Combined=false;combinedDeadline=0;showing=Paused=false;
        if(session==0)return;
        afterEval=gotHud=sceneBound=false;
        Flip=false;
        var old=session;
        hasReShade=false;
        uiReported=-1;
        UiStatusText=LayerStatus=HudReport="";
        hudWindow.Reset();
        session=engine=sessionSource=0;
        Rate="";
        retirementStarted=Environment.TickCount64;
        retirementWarned=false;
        retiringWorker=new SafeWaitHandle(unifiedCloseAsync(old),true);
    }
    private void ComboFail(string reason){
        if(session==0)IntelActive=false;
        Combined=false;
        if(Flip){Flip=false;FlipStatus=reason;}
        ComboNote(reason+"，已请求恢复游戏输出");
    }
    private void SetComboPaused(bool background,long now){
        if(Paused==background)return;
        Paused=background;
        showing=false;
        afterEval=gotHud=sceneBound=false;
        ComboHud=Rate="";
        Limiter.ResetSample();
        slowSamples=0;
        requestedAt=now;
        ComboNote(background?"后台暂停，保留输出会话":"已回到前台，等待新画面");
    }
    private long resizeAfter,stallSince;
    private int stallRestarts;
    // A stall that still trips the watchdog rebuilds the output a few times
    // before giving up, so a scene switch never leaves generation off.
    private bool RestartStalledOutput(long now){
        if(trialRequested||pendingMode.HasValue)return false;
        if(now-stallSince>60000){stallSince=now;stallRestarts=0;}
        if(++stallRestarts>3)return false;
        pendingMode=ActiveMode;
        pendingTrial=false;
        resizeAfter=now+1500;
        CloseCombined();
        ComboNote($"输出超时，稍后自动重建（{stallRestarts}/3）");
        return true;
    }
    private void RestartWindowOutput(long now){
        if(!trialRequested&&pendingMode==null){
            pendingMode=ActiveMode;
            pendingTrial=false;
            resizeAfter=now+450;
        }
        CloseCombined();
        ComboNote("窗口变化，等待画面尺寸稳定");
    }
    private void ComboTick(){
        lock(gate)try{
            if(disposed||(!Combined&&!Flip)){CloseCombined();return;}
            long now=Environment.TickCount64;
            if(combinedDeadline!=0 && now>=combinedDeadline){
                CloseCombined();ComboNote("限时测试结束");return;
            }
            if(session==0){
                Paused=!GameForeground();
                if(Paused)return;
            }
            var dev=Device.Instance();
            if(dev==null||dev->SwapChain==null||dev->SwapChain->DXGISwapChain==null){
                ComboFail("未找到游戏交换链");CloseCombined();return;
            }
            void* source=dev->SwapChain->DXGISwapChain;
            if(session==0){
                if(!IntelActive&&!PrepareAmd()){
                    if(now-requestedAt>10000)ComboFail("运行库检查超时");
                    return;
                }
                if(module==0)Load();
                if(IntelActive&&!intelCheck!.IsCompleted)return;
                string selected=IntelActive?intelCheck!.GetAwaiter().GetResult():runtime;
                int hr;
                fixed(nint* p=&session,q=&engine)fixed(char* file=selected)
                    hr=unifiedOpen(p,q,source,file);
                if(hr<0){
                    ComboFail(hr switch{
                        unchecked((int)0x80070005)=>"请切回游戏窗口",
                        unchecked((int)0x887A0004)=>"当前交换链不支持联合输出，请检查显示模式",
                        unchecked((int)0x80070057)=>"游戏分辨率需匹配窗口客户区，最高 3840×2160",
                        _=>$"启动失败 0x{hr:X8}"
                    });
                    return;
                }
                sessionSource=(nint)source;
                hasReShade=hasLayers(engine)!=0;
                if(hasReShade)log("ReShade · 已接入特效与叠加层回调");
                ApplyCadence();
                combinedSample=now;lastReal=lastGenerated=lastDisplay=0;skipped=slowSamples=0;
                ComboNote("后台初始化 · 原生画面保持可用");
                return;
            }
            if(RecoverXeLL(now))return;
            if(sessionSource!=(nint)source){RestartWindowOutput(now);return;}
            uint* info=stackalloc uint[4]{0,0,0,0};
            int rc=unifiedPoll(session,info);
            if(rc==-1005){RestartWindowOutput(now);return;}
            if(rc==2){
                SetComboPaused(true,now);
                return;
            }
            if(Paused)SetComboPaused(false,now);
            if(rc==3){
                // The native side hid its window until frames arrive again.
                showing=false;requestedAt=now;slowSamples=0;
                ComboHud=Rate="";
                Limiter.ResetSample();
                ComboNote("游戏暂停送帧，暂时显示原生画面");
                return;
            }
            if(rc==-1001&&RestartStalledOutput(now))return;
            if(rc<0){
                var reason=rc switch{
                    -1001=>"输出超时",
                    -1002=>"输出窗口失效或尺寸变化",
                    -1004=>"鼠标命中检查失败",
                    _=>$"错误 {rc} / 0x{detail(engine):X8}"
                };
                ComboFail($"{reason} · 阶段 {info[3]}");CloseCombined();return;
            }
            if(!showing){
                if(rc==0)return;
                showing=true;
                if(trialRequested&&combinedDeadline==0)combinedDeadline=now+15000;
                combinedSample=now;lastReal=info[0];lastGenerated=info[1];lastDisplay=info[2];
                if(PlainFrames)FlipNote("DX12 Flip 已开始提交原始帧");
                else ComboNote($"已切换 · 启动 {now-requestedAt} ms · 启动期间未插帧 {skipped} 次");
                Interlocked.Exchange(ref skipped,0);
                ResetScheduleStats();
                hudCaptured=submittedInputs=0;hudWindow.Reset();
                return;
            }
            if(now-combinedSample>=1000){
                int locked=Interlocked.Exchange(ref gateSkips,0);
                int missed=Interlocked.Exchange(ref skipped,0)+locked;
                long completed=info[0]-lastReal;
                long submissions=info[2]-lastDisplay;
                if(PlainFrames){
                    FlipStatus=$"Flip · 原始帧 {submissions*1000.0/(now-combinedSample):F1}/s · 跳过 {missed}";
                    if(reportPlain||lastGenerated!=info[1]||trialRequested)
                        log($"{FlipStatus} · 额外生成 {info[1]-lastGenerated}");
                    reportPlain=false;
                    combinedSample=now;lastReal=info[0];lastGenerated=info[1];lastDisplay=info[2];
                    hudCaptured=submittedInputs=0;hudWindow.Reset();
                    return;
                }
                ReportHud(IntelActive,now);
                UpdateScheduleStats(missed,locked);
                Limiter.ObserveWindow(completed,submissions,missed);
                double k=1000.0/(now-combinedSample);
                Rate=$"{(IntelActive?"XeFG":"FSR FG")} +{(info[1]-lastGenerated)*k:F0}/s";
                ComboHud=$"输入 {(submittedInputs+missed)*k:F0}  ·  {Rate}  ·  提交 {(info[2]-lastDisplay)*k:F0}/s";
                ComboStatus=$"{ComboHud} · 跳过 {missed}";
                if(SeparateHud){ComboStatus+=$" · 底图 {hudCaptured}/{submittedInputs}";ReportUiStatus();}
                else if(!IntelActive)ComboStatus+=" · 完整插值";
                hudCaptured=submittedInputs=0;hudWindow.Reset();
                if(trialRequested || missed>0)log($"联合输出 · {ComboStatus} · 阶段 {info[3]} · XeSS 累计 {XeFrames} · {ScheduleStats.Replace('\n',' ')}");
                // Exclude startup. Compare complete one-second windows only.
                if(SlowGeneration(lastDisplay!=0&&submissions<completed+missed)){
                    if(!FallBackToFlip()){
                        ComboFail("连续两秒提交帧数低于游戏输入");CloseCombined();
                    }
                    return;
                }
                combinedSample=now;lastReal=info[0];lastGenerated=info[1];lastDisplay=info[2];
            }
        }catch(Exception ex){ComboFail(ex.Message);CloseCombined();}
    }
    private void QueueCombined(){
        if(Paused||(!Combined&&!SessionFlip)||session==0||disposed)return;
        try{
            submitCallback??=SubmitCombined;
            ImGui.GetForegroundDrawList(ImGui.GetMainViewport()).AddCallback(submitCallback,null);
        }catch(Exception ex){ComboFail(ex.Message);}
    }
    private void SubmitCombined(ImDrawList* list,ImDrawCmd* command){
        if(staging==this){stageLayers(0);return;}
        SubmitOutput();
    }
    private void SubmitOutput(){
        if(Paused||(!Combined&&!SessionFlip)||disposed)return;
        if(!Monitor.TryEnter(gate)){
            Interlocked.Increment(ref gateSkips);
            return;
        }
        try{
            if(disposed||Paused||(!Combined&&!SessionFlip)||session==0||engine==0)return;
            var dev=Device.Instance();
            if(dev==null||dev->SwapChain==null||(nint)dev->SwapChain->DXGISwapChain!=sessionSource)return;
            int rc=PlainFrames?unifiedPlain(engine,(void*)sessionSource):IntelActive?SubmitIntel():unifiedSubmit(engine,(void*)sessionSource);
            if(rc<0)ComboFail($"取帧失败 {rc}");
            else if(rc==0){
                if(captureBusy)busySkips++;
                Interlocked.Increment(ref skipped);
            }
            else {
                submittedInputs++;
                if(gotHud)hudCaptured++;
                if(SeparateHud&&!PlainFrames)hudWindow.Add(hudProbe,gotHud);
            }
            captureBusy=false;
        }catch(Exception ex){ComboFail(ex.Message);}
        finally{Monitor.Exit(gate);}
    }
}
