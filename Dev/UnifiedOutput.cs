using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration
{
    private delegate* unmanaged<nint*,nint*,void*,char*,int> unifiedOpen;
    private delegate* unmanaged<nint,void*,int> unifiedSubmit,unifiedPlain;
    private delegate* unmanaged<nint,uint*,int> unifiedPoll;
    private delegate* unmanaged<nint,int> unifiedRecover;
    private readonly OutputCongestion congestion=new();
    internal volatile bool Recovering;
    internal long AreaReadyAt;
    private delegate* unmanaged<nint,nint> unifiedCloseAsync;
    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeWaitHandle handle,uint milliseconds);
    private SafeWaitHandle? retiringWorker;
    private long retirementStarted;
    private bool retirementWarned;
    internal bool WaitingForVram {get;private set;}
    private long nextRetireProbe;
    private volatile bool retiringIntel;
    private long lastXeLLFailure;
    private bool cameraLogged;
    private delegate* unmanaged<nint,uint*,int*,int> latencyError;
    internal volatile string XeLLDiagnostic="";
    internal bool ReserveLatency=>WantsStreamline||WantsXeLL||retiringIntel;
    internal static OutputMode XeLLRecovery(bool repeated,bool fsrAvailable)=>
        !repeated?OutputMode.IntelFlip:fsrAvailable?OutputMode.FsrFlip:OutputMode.Native;
    private static string SupportFailure(uint code)=>code switch{
        2=>"显卡驱动版本过旧",
        3=>"Windows 版本过旧",
        4=>"请开启 Windows 硬件加速 GPU 计划（HAGS）并重启电脑",
        6=>"未找到支持的显卡",
        7=>"显卡不受支持",
        8=>"Streamline 插件文件不完整",
        31=>"缺少 DLSS FG 功能组件",
        32=>"当前功能不受支持",
        33=>"缺少必要的 API 挂钩",
        34=>"功能组件加载失败",
        36=>"功能依赖缺失",
        _=>$"Streamline 返回 0x{code:X}"
    };

    private static string SupportMessage(int rc,uint code,bool cuda){
        if(rc==-3123)return "NGX 补帧运行库冲突，请关闭帧生成覆盖后重启游戏";
        if(rc==-3118)return "Streamline 设备或运行库已改变，请重启游戏";
        var feature=rc==-3105?"Streamline Reflex":cuda?"CUDA XeFG":"DLSS FG";
        return $"{feature} 不可用 · {SupportFailure(code)}";
    }

    private string RecordSupportFailure(int rc){
        uint code=detail(engine);
        DlssError=SupportMessage(rc,code,DlssXefg);
        return $"{DlssError}（{rc} / 0x{code:X8}）";
    }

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
            WaitingForVram=false;
            if(retiringStreamline&&!cancelledBeforeChain&&hostBusy!=null&&nvTiming!=null&&module!=0){
                ulong* data=stackalloc ulong[2];
                nvTiming(0,data);
                if(data[1]!=0){
                    if(pendingMode is OutputMode.DlssFlip or OutputMode.CudaFlip){
                        pendingMode=null;
                        pendingTrial=false;
                    }
                    CancelMemoryResume();
                    ForgetStreamline();
                    DlssError=data[1]==0x27&&data[0] is 2 or 4
                        ?"显存不足，Streamline 未能安全释放，请重启游戏"
                        :$"Streamline 释放失败（阶段 {data[0]}，0x{data[1]:X}），已取消重新启用，请重启游戏";
                    ComboNote(DlssError);
                }
                log($"Streamline 释放 · 阶段 {data[0]}/5 · 结果 0x{data[1]:X} · {elapsed} ms");
            }
            retiringStreamline=cancelledBeforeChain=false;
            retiringWorker.Dispose();
            retiringWorker=null;
            retiringIntel=false;
            if(ComboStatus=="正在释放旧输出")ComboStatus="已关闭";
            log($"输出 · 工作线程已退出，耗时 {elapsed} ms");
            return true; // Give the window pump a turn before creating a new chain.
        }
        if(!isolatingDlss&&result==258&&retiringStreamline&&cancelledBeforeChain&&
           pendingMode is OutputMode.IntelFlip or OutputMode.FsrFlip or OutputMode.Flip or OutputMode.Fsr){
            // Native worker owns its session until it exits. Cancellation prevents
            // it from creating a popup swap chain or starting Reflex later.
            retiringWorker.Dispose();
            retiringWorker=null;
            retiringIntel=retiringStreamline=cancelledBeforeChain=false;
            log("已取消旧 Streamline 初始化，允许其他引擎启动");
            return true;
        }
        if(result==258&&retiringStreamline){
            // A budget retry owns the old proxy. Continue showing the native
            // game and keep the worker barrier across reloads and mode changes.
            if(elapsed>=3000&&elapsed>=nextRetireProbe&&hostBusy!=null&&nvTiming!=null&&module!=0){
                nextRetireProbe=elapsed+500;
                ulong* data=stackalloc ulong[2];
                nvTiming(0,data);
                if(data[1]==0x27&&data[0] is 2 or 4&&!WaitingForVram){
                    WaitingForVram=true;
                    ComboNote($"显存不足，正在重试释放 Streamline（阶段 {data[0]}）");
                }
            }
            if(WaitingForVram&&elapsed<255000)return true;
            if(!isolatingDlss&&elapsed>=HostWaitLimitMs&&pendingMode is OutputMode.DlssFlip or OutputMode.CudaFlip){
                pendingMode=null;
                pendingTrial=false;
                retirementWarned=true;
                FinishFlipCheck(true);
                DlssError="Streamline 旧线程未退出，已取消恢复并保留游戏原生输出，请重启游戏";
                ComboNote(DlssError);
                return true;
            }
            if(elapsed>=3000&&!retirementWarned){
                retirementWarned=true;
                if(hostBusy!=null&&nvTiming!=null&&module!=0){
                    ulong* data=stackalloc ulong[2];
                    nvTiming(0,data);
                    log($"Streamline 释放等待 · 阶段 {data[0]}/5 · 结果 0x{data[1]:X}");
                }
                ComboNote("正在等待 Streamline 释放，保留最新的切换请求");
            }
            return true;
        }
        // During a rebuild the common retirement deadline owns cancellation.
        // Preserve the requested backend even if a non-NV worker takes >3s.
        if(isolatingDlss)return true;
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
    internal bool WantsStreamline=>DlssActive&&Combined&&!PlainFrames&&!Paused;
    internal bool WantsXeLL=>IntelActive&&Combined&&!PlainFrames&&!Paused;
    internal int LatencyResult {get;private set;}
    internal string LatencyStats {get;private set;}="";
    private long latencyTicks,nextLatencyStats;
    private readonly ReflexPlacement latencyPolicy=new();
    private readonly QueuePressure pressure=new();
    private readonly FrameBudget frameBudget=new();
    internal bool OriginalOnly=>Combined&&frameBudget.Bypass;
    internal int Relief=>Combined&&InWorld?frameBudget.Level:0;
    internal bool RequestScaleStep {get;private set;}
    internal bool ExternalPacing;
    internal volatile bool ReflexWorkerOnly;
    internal PresentHistory? SourceTiming;
    private int latencyCalls,earlyCount,frameCount,workerOnlyCount;
    private long maxReflexStartTicks;
    private void ResetReflexSample(){
        earlyCount=frameCount=workerOnlyCount=0;
        maxReflexStartTicks=0;
    }
    // A missed spatial pass blocks generation only if no verified game
    // input was available. Plain Flip does not depend on the upscaler.
    internal bool MissingXeScene=>UseXe&&!Rtx&&currentChannel==1&&seenSpatial&&xeCode==3;
    internal bool WaitingForXeScene=>!Paused&&!PlainFrames&&(Combined&&!showing||Enabled&&Rate.Length==0)&&
        MissingXeScene&&!SpatialGameInput;
    internal const string XeSceneWaitLabel="等待超分场景输入";
    internal string LatencyLabel=>WantsStreamline?(LatencyResult==3?"Reflex · 帧首":"Reflex · 输出线程"):LatencyResult switch{
        3=>"Streamline Reflex 开",1=>"XeLL 开",2=>"Anti-Lag 2 开",-1=>"XeLL 异常",-2=>"Anti-Lag 2 不可用",
        0 when WantsXeLL&&WaitingForXeScene=>"XeLL 等待场景输入",
        0 when Radeon&&Combined&&WaitingForXeScene=>"Anti-Lag 2 等待场景输入",
        _=>WantsXeLL?"XeLL 等待中":"低延迟待机"
    };
    internal static bool WantsAntiLag(bool enabled,bool radeon,bool combined,bool intel,bool world,bool paused)=>
        enabled&&radeon&&combined&&!intel&&world&&!paused;
    internal void BeginLatency(bool amd,bool reflexReleased){
        bool request=WantsAntiLag(amd,Radeon,Combined,IntelActive,!PlainFrames,Paused);
        if(session==0||(!IntelActive&&!Radeon&&!DlssActive)){
            LatencyResult=0;LatencyStats="";latencyCalls=0;latencyTicks=0;nextLatencyStats=0;return;
        }
        if(!Monitor.TryEnter(gate))return;
        try{
            if(disposed||session==0||engine==0||latencyStart==null)return;
            uint us=0;
            long start=System.Diagnostics.Stopwatch.GetTimestamp();
            bool nv=WantsStreamline && reflexReleased;
            bool workerOnly=ReflexWorkerOnly;
            bool attempt=nv && !ExternalPacing && latencyPolicy.TryEarly(Environment.TickCount64,workerOnly);
            bool active=attempt || ((WantsXeLL||request)&&reflexReleased);
            int result=latencyStart(engine,active?1:0,request?1:0,&us);
            long ticks=System.Diagnostics.Stopwatch.GetTimestamp()-start;
            if(nv){
                frameCount++;
                if(workerOnly)workerOnlyCount++;
                if(result==3)earlyCount++;
                if(attempt)maxReflexStartTicks=Math.Max(maxReflexStartTicks,ticks);
            }else ResetReflexSample();
            if(attempt)latencyPolicy.Report(result==3,Environment.TickCount64);
            else if(!nv)latencyPolicy.Reset();
            if(result!=LatencyResult){
                LatencyResult=result;
                LatencyStats="";latencyCalls=0;latencyTicks=0;nextLatencyStats=0;
                if(!nv)log("低延迟 · "+LatencyLabel);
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
    private UiTail? uiTail;
    internal volatile bool Combined;
    internal volatile bool DlssActive;
    internal volatile bool DlssXefg;
    private delegate* unmanaged<int,void> dlssgEngine;
    private Task<string>? dlssCheck;
    private Task<NvidiaFrameProfile>? profileCheck;
    internal NvidiaFrameProfile? FrameProfile=>profileCheck is {IsCompletedSuccessfully:true} task?task.Result:null;
    private void CheckFrameProfile(){
        if(profileCheck is {IsCompleted:false})return;
        profileCheck=Task.Run(static ()=>NvidiaFrameProfile.Read(Environment.ProcessPath));
    }
    // Production binaries from the pinned Streamline 2.14.16 archive only.
    private const string OfficialNvngxHash="8D59D49B36410DD6B62FEF2503A5871D347415BD85D943FA0848563A95DD50C7";
    private const string Sm86NvngxHash="CADEE1AA6DB3907BABDC3285DA2AEBC4553D92B89C38BA3EAE8ABD8BBA1BEA72";
    private const string XefgKernelHash="00BF4D9A07BA9E855C9AF2CDF76037C55ED14AB42A19E7F78917413CA846E73F";
    private static readonly (string Name,string Hash)[] DlssFiles=[
        ("sl.interposer.dll","B1D7395AEBD7B9722841D64DCF7433680020B6A8E421F851C16D5BA0C2182EDF"),
        ("sl.common.dll","38EEA3B4209AFC455636EA372B5933D65FCC13BECEC6C84D101DCFC4D8648F75"),
        ("sl.reflex.dll","443577E869352436FF7EC8F4D9C90418D3E95368436CE219261E0F4F07A38122"),
        ("sl.pcl.dll","5698C38E722318681F215C9FE68E45B9BEDD51378ACC699D8EEE26E961E57770"),
        ("sl.dlss_g.dll","3ED9538DF724993BEA8A050195A6A78B9C8C8A566D5B05ADE477AAB3C390E90F"),
    ];
    // Optional dlssg_for_sm86 0.4.3-bugfix2 package in DLSSG/sm86/dlssg_sm86.
    // When present, the SM86 runtime replaces DLSSG/nvngx_dlssg.dll.
    private static readonly (string Name,string Hash)[] Sm86Files=[
        (@"dlssg_sm86\backend\sm86_backend.dll","2E73FF16DB16CF75BD9AECFDBE918520C112DB4595572602BAB0BE311E472FDB"),
        (@"dlssg_sm86\kernels\fg_kernels.dll","1B98A185873EDEFBFAC0FBC2874B1DA85289B84C963D340F87C7CC5E7EAFF7B3"),
        (@"dlssg_sm86\runtime\nvngx_dlssg.dll","CADEE1AA6DB3907BABDC3285DA2AEBC4553D92B89C38BA3EAE8ABD8BBA1BEA72"),
    ];
    private static void VerifyDlssFile(string folder,string name,string hash){
        if(!File.Exists(Path.Combine(folder,name)))throw new IOException($"缺少 {name}，请在「运行库」中补装");
        using var file=File.OpenRead(Path.Combine(folder,name));
        if(!StringComparer.OrdinalIgnoreCase.Equals(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file)),hash))
            throw new IOException($"DLSS FG 校验失败 · {name}");
    }
    private bool sessionCompat,checkingCompat;
    private string sessionPath="";
    internal static bool IsAdaGaming(string name)=>name.Contains("GeForce RTX 40",StringComparison.OrdinalIgnoreCase);
    internal static bool ModernGpu(string name)=>IsAdaGaming(name)||name.Contains("GeForce RTX 50",StringComparison.OrdinalIgnoreCase);
    // Select a runtime family by GPU and engine only. Adaptive/fixed multiplier
    // changes must never unload a process-bound Streamline host.
    private bool WantsCompat(OutputMode mode)=>CompatibleGpu(AdapterName)||IsAdaGaming(AdapterName)||
        (ModernGpu(AdapterName)&&mode==OutputMode.CudaFlip);
    private int cudaFlow=1,sessionFlow=1;
    // An official DLSSG proxy that presented plain frames must retire before
    // reactivation. Keep the bound device, never resume the old proxy queue.
    private bool NeedsFreshProxy=>DlssActive&&(DlssXefg?congestion.SuspectCuda:!sessionCompat);
    private bool CanBypass=>!NeedsFreshProxy&&!budget.AvoidRebuild&&(!IntelActive||CanReuseXe);
    private bool CanReuseNv(OutputMode mode)=>DlssActive&&!(SessionFlip&&NeedsFreshProxy)&&NvMode==mode&&sessionCompat==WantsCompat(mode)&&(!DlssXefg||sessionFlow==cudaFlow);
    private OutputMode NvMode=>DlssXefg?OutputMode.CudaFlip:OutputMode.DlssFlip;
    private OutputMode checkingMode;
    private delegate* unmanaged<nint,int,int,int> nvOptions;
    private delegate* unmanaged<nint,ulong> nvPresentMix;
    private delegate* unmanaged<nint,int,int> nvRetryMultiplier;
    private CudaMultiplierRecovery multiplierRecovery;
    private delegate* unmanaged<nint,int,void> adaptiveLoad;
    private int requestedMultiplier=2,adaptiveTarget;
    private delegate* unmanaged<nint*,nint*,void*,char*,int,int> unifiedOpenXe;
    private delegate* unmanaged<nint,int,int,int> xeOptions;
    private int requestedXe=2;
    private bool xeMfgSession;
    internal volatile int ActiveXe=2;
    internal volatile string XeFallback="";
    private bool WantsXeMfg=>Radeon&&(requestedXe>2||requestedXe==0)&&XeFallback.Length==0;
    private bool CanReuseXe=>xeMfgSession==WantsXeMfg;
    private bool balanceFsrQueue;
    internal void ConfigureGeneration(Configuration c){
        var draft=PendingSettings;
        rgb10Mode=Math.Clamp(draft?.Rgb10??c.Rgb10,0,2);
        bool balance=draft?.BalanceQueue??c.BalanceFsrQueue;
        bool balanceChanged=balanceFsrQueue!=balance;
        cudaFlow=Math.Clamp(draft?.Flow??c.CudaFlow,0,3);
        int xe=OutputSettings.ClampMultiplier(draft?.XeMultiplier??c.XeFgMultiplier);
        int n=OutputSettings.ClampMultiplier(draft?.Multiplier??c.FgMultiplier);
        int target=draft is {} d ? (d.Adaptive?Math.Clamp(d.Target,60,480):OutputSettings.CachedRefreshTarget())
            :OutputSettings.ResolveTarget(c,OutputSettings.CachedRefreshTarget());
        int nvTarget=n==0?target:0,xeTarget=xe==0?target:0;
        bool multiplierChanged=requestedXe!=xe||n!=requestedMultiplier;
        bool changed=multiplierChanged||target!=adaptiveTarget;
        if(changed||balanceChanged){
            lock(gate){
                balanceFsrQueue=balance;
                if(balanceChanged||multiplierChanged){
                    bool resume=frameBudget.Bypass;
                    frameBudget.Reset();
                    pressure.Reset();
                    if(resume)BudgetTransition(Environment.TickCount64);
                }
                if(!changed)return;
                if(multiplierChanged)Limiter.ResetSample();
                if(requestedMultiplier!=n)multiplierRecovery=default;
                requestedXe=xe;
                requestedMultiplier=n;adaptiveTarget=target;
                if(xeMfgSession&&IntelActive&&engine!=0&&xeOptions!=null)xeOptions(engine,xe,xeTarget);
                if(DlssActive&&engine!=0&&nvOptions!=null&&sessionCompat==WantsCompat(NvMode))nvOptions(engine,n,nvTarget);
            }
        }
    }
    internal static bool CompatibleGpu(string name)=>
        !name.Contains("Ada",StringComparison.OrdinalIgnoreCase)&&
        !name.Contains("Blackwell",StringComparison.OrdinalIgnoreCase)&&
        (name.Contains("GeForce RTX 30",StringComparison.OrdinalIgnoreCase)||
         name.Contains("GeForce RTX 20",StringComparison.OrdinalIgnoreCase));
    internal bool KeepsFlip(OutputMode mode)=>mode==OutputMode.Flip&&session!=0&&engine!=0&&(Combined||Flip);
    internal string DlssError {get;private set;}="";
    private bool retiringStreamline,cancelledBeforeChain;
    private delegate* unmanaged<nint,ulong*,void> nvTiming,nvReadyTiming,nvReflexTiming;
    private delegate* unmanaged<nint,uint*,int> nvStartup;
    private long nvStarted;
    private void CheckDlss(OutputMode mode){
        CheckFrameProfile();
        hostWaitingSince=0;
        DlssError="";checkingMode=mode;
        bool xefg=mode==OutputMode.CudaFlip;
        bool compatible=checkingCompat=WantsCompat(mode);
        if(HostRetirementFailure() is string fault){
            dlssCheck=Task.FromException<string>(new IOException(fault));
            return;
        }
        var installer=Installer(xefg);
        var folder=installer.DirectoryFor(compatible);
        bool switching=DlssActive&&sessionCompat!=compatible;
        dlssCheck=Task.Run(()=>{
            if(installer.Installing)throw new IOException("运行库正在安装，请稍后重试");
            if(compatible&&!Directory.Exists(Path.Combine(folder,"sm86")))
                throw new IOException("请在「运行库」中安装第三方兼容包");
            if(xefg&&!compatible)throw new IOException("CUDA XeFG 需要受支持的 GeForce RTX 20/30/40/50 显卡");
            if(!compatible&&Directory.Exists(Path.Combine(folder,"sm86")))
                throw new IOException("请将 NVIDIA 官方运行库放入 DLSSG/official，不能混用 SM86 文件");
            if(switching)throw new IOException("官方与第三方运行库不能热切换。请完全重启游戏");
            if(NvidiaDriver.CompatibilityError(compatible,NvidiaDriver.Query,log) is string driverError)
                throw new IOException(driverError);
            foreach(var (name,hash) in DlssFiles)VerifyDlssFile(folder,name,hash);
            foreach(var file in Directory.EnumerateFiles(folder,"*.dll"))
                if(!DlssFiles.Any(x=>StringComparer.OrdinalIgnoreCase.Equals(x.Name,Path.GetFileName(file))) &&
                   !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(file),"nvngx_dlssg.dll") &&
                   !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(file),"SodiumDlssg.dll"))
                    throw new IOException("DLSSG 目录包含额外 DLL");
            var sm86=Path.Combine(folder,"sm86");
            if(Directory.Exists(sm86)){
                foreach(var (name,hash) in Sm86Files)VerifyDlssFile(sm86,name,hash);
                VerifyDlssFile(folder,"nvngx_dlssg.dll",Sm86NvngxHash);
                if(xefg)VerifyDlssFile(sm86,@"dlssg_sm86\xefg\xefg_kernels.dll",XefgKernelHash);
            }else{
                VerifyDlssFile(folder,"nvngx_dlssg.dll",OfficialNvngxHash);
            }
            return Path.Combine(folder,"sl.interposer.dll");
        });
    }
    private bool DlssReady(OutputMode mode){
        if(dlssCheck==null||checkingMode!=mode||checkingCompat!=WantsCompat(mode)){CheckDlss(mode);return false;}
        if(!dlssCheck.IsCompleted)return false;
        try{
            dlssCheck.GetAwaiter().GetResult();
            if(module==0)Load();
            if(!HostReady())return false;
            if(nvOptions==null)throw new IOException("请更新补帧原生桥并重启游戏");
            if(mode==OutputMode.CudaFlip&&dlssgEngine==null)throw new IOException("当前原生桥不支持 CUDA XeFG");
            return true;
        }catch(Exception ex){
            pendingMode=null;
            dlssCheck=null;
            if(session==0&&engine==0)FinishFlipCheck(true);
            DlssError="补帧未启动 · "+ex.Message;
            ComboNote(DlssError);
            return false;
        }
    }
    private void StartDlss(OutputMode mode){
        DlssXefg=mode==OutputMode.CudaFlip;
        SetCombined(true,false);
        DlssActive=Combined;
        StreamlineLimit=0;
        sessionCompat=checkingCompat;
        sessionPath=dlssCheck?.GetAwaiter().GetResult()??"";
        sessionFlow=cudaFlow;
        if(dlssgEngine!=null)dlssgEngine((ModernGpu(AdapterName)?2:0)|(sessionCompat?4:0)|(DlssXefg?1+(sessionFlow<<8):0));
        ComboNote(DlssXefg?"CUDA XeFG · 正在初始化兼容后端":sessionCompat?"DLSS FG · 正在初始化兼容后端":"DLSS FG · 正在初始化官方运行库");
    }
    internal volatile bool IntelActive;
    private delegate* unmanaged<nint,void*,float*,int> intelSubmit;
    private Task<(string Path,string Failure)>? intelCheck;
    internal void StartIntel(bool test=true){
        if(Combined||Flip||Enabled||session!=0||engine!=0)return;
        ActiveXe=2;
        xeMfgSession=WantsXeMfg;
        bool usePort=xeMfgSession;
        intelCheck=Task.Run(()=>{
            var file=Path.Combine(Runtimes.Intel.Current,"libxess_fg.dll");
            VerifyXe(file,Runtimes.Intel.Expected(file,RuntimeManager.XeFgHash));
            var ll=Path.Combine(Runtimes.Intel.Current,"libxell.dll");
            VerifyXe(ll,Runtimes.Intel.Expected(ll,RuntimeManager.XeLlHash));
            if(usePort){
                try{return (XeMfg.Prepare(Runtimes.Intel.Current),"");}
                catch(Exception ex){
                    return (file,$"XeMFG 回退 ×2 · {ex.Message}");
                }
            }
            return (file,"");
        });
        IntelActive=true;
        SetCombined(true,test);
        ComboNote("XeFG · 校验运行库并准备 XeLL");
    }
    // Render.Camera stores XYZ in each 16-byte row. W contains padding,
    // which may even be NaN. Expand only the copied view, never the projection.
    private static System.Numerics.Matrix4x4 ExpandCameraView(System.Numerics.Matrix4x4 view){
        view.M14=view.M24=view.M34=0;
        view.M44=1;
        return view;
    }
    private readonly float[] frameCamera=new float[32];
    private bool cameraReady;
    private CameraContinuity continuity;

    // Sample camera, velocity and depth at the same render boundary. Present may
    // run after the game has already begun setting up the next camera.
    private bool SampleCamera(out bool cut){
        cut=false;
        fixed(float* data=frameCamera){
            var manager=FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CameraManager.Instance();
            if(manager==null)return false;
            var scene=manager->CurrentCamera;
            if(scene==null||scene->RenderCamera==null)return false;
            var cam=scene->RenderCamera;
            var view=cam->ViewMatrix;
            var projection=cam->ProjectionMatrix;
            if(sizeof(FFXIVClientStructs.FFXIV.Common.Math.Matrix4x4)!=64)return false;
            *(System.Numerics.Matrix4x4*)data=ExpandCameraView(*(System.Numerics.Matrix4x4*)&view);
            Buffer.MemoryCopy(&projection,data+16,64,64);
            for(int i=0;i<32;i++)if(!float.IsFinite(data[i]))return false;
            if(!cameraLogged){cameraLogged=true;log("FG camera "+string.Join(",",frameCamera));}
            cut=continuity.Observe(*(System.Numerics.Matrix4x4*)data);
            return true;
        }
    }
    private int SubmitIntel(){
        if(!cameraReady){resetInput=true;return 0;}
        cameraReady=false;
        fixed(float* data=frameCamera)return intelSubmit(engine,(void*)sessionSource,data);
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
        ResetReflexSample();
        multiplierRecovery.Hold();
        if(DlssActive&&engine!=0&&nvPresentMix!=null)nvPresentMix(engine);
        ScheduleStats="";
        captureBusy=false;
        Interlocked.Exchange(ref gateSkips,0);
        busySkips=0;
        if(session!=0&&readCadence!=null){
            uint ignored;
            readCadence(engine,&ignored);
        }
    }
    internal int StreamlineLimit {get;private set;}
    internal GpuLoad? GpuMonitor;
    internal float QueueCap=>pressure.Cap;
    internal float GpuCap=>pressure.Gpu.Cap;
    private float UpdateScheduleStats(int missed,int locked,out double? presentMs,out double workerMs,out double? producerWaitMs,out ulong nvAttempts){
        nvAttempts=0;
        producerWaitMs=DlssActive?0:null;
        presentMs=null;
        uint peak;
        ulong packed=readCadence(engine,&peak);
        ulong count=packed&0xfffff;
        workerMs=count==0?0:(packed>>20)/(1000.0*count);
        string latency=count==0?"采样中":$"{(packed>>20)/(1000.0*count):F2} ms";
        int missing=Math.Max(0,missed-locked-busySkips);
        string pending=IntelActive?"":$" · 估计待提交峰值 {peak} 帧";
        ScheduleStats=$"{ScheduleLabel} · 入队到 GPU 完成平均 {latency}{pending}\n跳过 {missed} 帧 · 队列忙 {busySkips} · 锁竞争 {locked} · 缺少输入 {missing}";
        if(DlssActive&&nvTiming!=null&&engine!=0){
            ulong* data=stackalloc ulong[5];
            nvTiming(engine,data);
            nvAttempts=data[0]; // Worker completions excluding intentional plain presents.
            StreamlineLimit=(int)data[4];
            if(data[0]>0){
                double scale=0.001/data[0];
                presentMs=data[1]*scale;
                string ready="";
                if(nvReadyTiming!=null){
                    static string Mean(ulong packed)=>(packed&0xfffff)==0?"--":$"{(packed>>20)/(1000.0*(packed&0xfffff)):F3}";
                    ulong* waits=stackalloc ulong[2];
                    nvReadyTiming(engine,waits);
                    // Total wall time spent on the producer fence in this window.
                    producerWaitMs=(waits[0]>>20)/1000.0;
                    ready=$" · 输入等待 {Mean(waits[0])} ms · 复制等待 {Mean(waits[1])} ms";
                    if(nvReflexTiming!=null){
                        nvReflexTiming(engine,waits);
                        ready+=$" · Reflex 睡眠 {Mean(waits[0])} ms · 帧首等待 {Mean(waits[1])} ms";
                    }
                }
                ScheduleStats=$"{ScheduleLabel} · 入队至输入可复用 {latency} · Present {data[1]*scale:F2} ms · 等待 {data[2]*scale:F2} ms · SDK 围栏 {data[3]}/{data[0]}{ready}\n跳过 {missed} 帧 · 队列忙 {busySkips} · 锁竞争 {locked} · 缺少输入 {missing}";
            }
        }
        busySkips=0;
        return count<10?0:(float)((packed>>20)/(1000.0*count));
    }
    internal volatile string ComboHud="",ActualRate="";
    internal volatile string ComboStatus="已关闭";
    private volatile bool hasReShade;
    private delegate* unmanaged<nint,int> hasLayers;
    private delegate* unmanaged<nint,nint,int,int> beginLayers;
    private delegate* unmanaged<int,int> stageLayers;
    internal volatile string LayerStatus="";
    [ThreadStatic] private static FrameGeneration? staging;
    private readonly TailGuard tail=new();
    private bool tailSeen,tailDrawn;
    private long tailBegan,tailPrevious;
    private int tailLogs;
    internal string TailReport=>tail.Report;

    // ---- UI recognition: native UI mask (the game's HUD draws) or colour difference ----
    private delegate* unmanaged<int,void> uiSetMode;
    private delegate* unmanaged<nint,int> uiStatus;
    private delegate* unmanaged<nint,ulong> uiSamples,effectCopies,takeUiFailure;
    internal long MidframeCopies;
    internal volatile string UiSampleText="";
    private delegate* unmanaged<int,void> fsrUiMode;
    private volatile int fsrUi;
    internal int FsrUi{
        get=>fsrUi;
        set{fsrUi=Math.Clamp(value,0,3);if(fsrUiMode!=null)fsrUiMode(fsrUi);}
    }
    private volatile int uiDetect;
    private int appliedUiDetect=-1;
    private bool frameAcrylic;
    /// <summary>0 auto, 1 always the native mask, 2 colour difference only.</summary>
    internal int UiDetect{
        get=>uiDetect;
        set=>uiDetect=Math.Clamp(value,0,2);
    }
    // Capture freezes the native mode for a whole input frame. Use the same
    // snapshot for HUD routing and finishHud, without changing the saved choice.
    private int BeginUiDetection(){
        frameAcrylic=AcrylicLoaded;
        int mode=UiDetect;
        if(mode==0&&frameAcrylic&&hasReShade&&ProtectInput&&uiSetMode!=null)mode=1;
        if(mode!=appliedUiDetect&&uiSetMode!=null){
            uiSetMode(mode);
            appliedUiDetect=mode;
        }
        return mode;
    }
    internal volatile string UiStatusText="";
    private int uiReported=-1;
    private bool ReportUiStatus(){
        if(uiStatus==null||engine==0)return false;
        if(effectCopies!=null)Interlocked.Exchange(ref MidframeCopies,(long)effectCopies(engine));
        int s=uiStatus(engine);
        ulong failure=takeUiFailure==null?0:takeUiFailure(engine);
        if(failure!=0)
            log($"UI 保护触发样本 · 变化 {failure&65535} · Alpha 异常 {(failure>>16)&65535} · 重建偏差 {(failure>>32)&65535} · 微色差 {(failure>>48)&32767}");
        bool guarded=QueuePressure.UiWindow(uiReported,s,failure!=0);
        ulong stats=uiSamples==null?0:uiSamples(engine);
        UiSampleText=stats==0?"":Combined
            ?$"UI 抽样 2304 点 · 变化 {stats&65535} · Alpha 异常 {(stats>>16)&65535} · 重建偏差 {(stats>>32)&65535} · 微色差 {(stats>>48)&32767}"
            :$"UI 抽样 2304 点 · 覆盖 {stats&65535} · 原帧与补帧偏差 {(stats>>32)&65535}";
        if(s==uiReported)return guarded;
        uiReported=s;
        UiStatusText=s switch{
            8=>"FSR FG · AMD 双输入（完整画面 + 无 UI 底图）",
            9 when DlssActive=>$"{NvLabel} · 缺少 UI 前底图，暂停补帧，仅提交原始帧",
            9=>"FSR FG · 底图缺失，本帧使用完整画面",
            10=>"FSR FG · 双输入不可用，回退独立合成",
            11=>"UI 识别 · 画面差异（绘制有额外输出，已停用本帧的原生遮罩）",
            12=>"UI 识别 · 画面差异（正在准备原生遮罩）",
            13=>"UI 保护 · 底图缺失，仅显示原始帧",
            14=>"UI 保护 · 等待连续 8 帧有效底图后恢复补帧",
            15=>"UI 保护 · Alpha 或重建异常，改用不透明遮罩",
            16=>"UI 保护 · 合成结果持续异常，仅显示原始帧",
            17=>"UI 保护 · 输入重建误差交替出现，仅显示原始帧",
            18=>"UI 保护 · 正在验证候选底图与最终画面的差异，仅显示原始帧",
            19=>"UI 识别 · 超分底图已通过 GPU 差异验证",
            20=>"UI 保护 · 原帧与补帧 UI 持续不一致，暂时透传",
            21=>"UI 保护 · 原帧与补帧 UI 偏差交替出现，暂时透传",
            22=>"UI 保护 · 候选底图与最终画面不匹配，暂停探测，仅显示原始帧",
            23=>"UI 识别 · D3D11 绘制前底图已通过 GPU 差异验证",
            24=>"UI 保护 · 高精度输出保留界面原色，使用不透明遮罩",
            25=>"UI 识别 · 原生遮罩（AcrylicXIV，仅叠加层）",
            1=>"UI 识别 · 原生遮罩",
            7=>"UI 识别 · 画面差异（未收到绘制事件，请检查 ReShade 完整插件支持）",
            6=>"UI 识别 · 原生遮罩（画面差异覆盖过大，已自动切换）",
            0=>"UI 识别 · 画面差异",
            2=>"UI 识别 · 画面差异（没有 ReShade 分层）",
            3=>"UI 识别 · 画面差异（本帧未取得完整的界面分层）",
            4=>"UI 识别 · 画面差异（未识别到游戏 UI 绘制，已自动回退）",
            5=>"UI 识别 · 画面差异（遮罩资源创建失败）",
            _=>""
        };
        if(UiStatusText.Length>0)log(UiStatusText);
        return guarded;
    }

    internal bool BeginOutputLayers(){
        if(isolatingDlss||!hasReShade||staging!=null||Paused||(!Combined&&!SessionFlip)||!Monitor.TryEnter(gate))return false;
        try{
            var dev=Device.Instance();
            if(disposed||dev==null||dev->SwapChain==null||(nint)dev->SwapChain->DXGISwapChain!=sessionSource||
                session==0||engine==0||beginLayers==null||
                beginLayers(engine,sessionSource,PlainFrames?1:SeparateHud?2:0)==0)return false;
            Interlocked.Increment(ref layerScopes);
            staging=this;
            tailSeen=tailDrawn=false;
            tailPrevious=tailBegan;
            tailBegan=System.Diagnostics.Stopwatch.GetTimestamp();
            return true;
        }catch(Exception ex){ComboFail(ex.Message);return false;}
        finally{Monitor.Exit(gate);}
    }
    internal void EndOutputLayers(){
        try{
            int status=stageLayers(1);
            if(status>0)tail.Observe(tailSeen,tailDrawn,
                tailPrevious==0?0:System.Diagnostics.Stopwatch.GetElapsedTime(tailPrevious,tailBegan).TotalMilliseconds,
                System.Diagnostics.Stopwatch.GetElapsedTime(tailBegan).TotalMilliseconds);
            bool hold=status>0&&tail.Hold(tailSeen,Environment.TickCount64);
            if(hold)stageLayers(3);
            else if(status>0&&tail.Ended>0&&tailLogs<20){
                tailLogs++;
                log($"卫月画面标记恢复 · 连续缺失 {tail.Ended} 帧 · 切图 {(Environment.TickCount64<Volatile.Read(ref AreaReadyAt)?1:0)} · 在场 {(InWorld?1:0)} · {tail.Report}");
            }
            LayerStatus=hold?"ReShade · 缺少卫月画面，保留上一帧":status switch{
                -1=>"ReShade · 后缓冲已更换或不可用，跳过本帧",
                4 when ProtectInput&&protectCapture!=null=>"ReShade · 底图缺失，仅提交原始帧",
                4 when DlssActive=>$"ReShade · {NvLabel} 缺少底图，仅提交原始帧",
                4 when !IntelActive&&FsrUi==1=>"ReShade · 缺少底图，FSR FG 使用完整画面",
                4 when IntelActive=>"ReShade · 缺少游戏 UI 前画面，XeFG 使用完整画面插值",
                4=>"ReShade · 仅保护叠加层，缺少游戏 UI 前画面",
                3=>"ReShade · 特效与界面分层",
                2=>"ReShade · 已捕获叠加层",
                1=>"ReShade · 仅收到卫月画面",
                _=>"ReShade · 缺少画面"
            };
            if(status!=0)SubmitOutput(hold);
        }finally{
            try{stageLayers(2);}
            finally{staging=null;Interlocked.Decrement(ref layerScopes);}
        }
    }
    private void LoadUnified(){
        latencyError=(delegate* unmanaged<nint,uint*,int*,int>)NativeLibrary.GetExport(module,"latencyError");
        hasLayers=(delegate* unmanaged<nint,int>)NativeLibrary.GetExport(module,"hasLayers");
        beginLayers=(delegate* unmanaged<nint,nint,int,int>)NativeLibrary.GetExport(module,"beginLayers");
        stageLayers=(delegate* unmanaged<int,int>)NativeLibrary.GetExport(module,"stageLayers");
        unifiedOpen=(delegate* unmanaged<nint*,nint*,void*,char*,int>)NativeLibrary.GetExport(module,"unifiedOpen");
        if(NativeLibrary.TryGetExport(module,"unifiedOpenColor",out var colorOpen))
            unifiedOpenColor=(delegate* unmanaged<nint*,nint*,void*,char*,int,ColorInfo*,int,int>)colorOpen;
        intelSubmit=(delegate* unmanaged<nint,void*,float*,int>)NativeLibrary.GetExport(module,"intelSubmit");
        unifiedSubmit=(delegate* unmanaged<nint,void*,int>)NativeLibrary.GetExport(module,"unifiedSubmit");
        unifiedPlain=(delegate* unmanaged<nint,void*,int>)NativeLibrary.GetExport(module,"unifiedPlain");
        unifiedRecover=NativeLibrary.TryGetExport(module,"unifiedRecover",out var recover)?(delegate* unmanaged<nint,int>)recover:null;
        adaptiveLoad=NativeLibrary.TryGetExport(module,"adaptiveLoad",out var load)?(delegate* unmanaged<nint,int,void>)load:null;
        plateMotion=NativeLibrary.TryGetExport(module,"plateMotion",out var plates)?(delegate* unmanaged<nint,PlateBox*,int,int>)plates:null;
        worldGuideCapture=NativeLibrary.TryGetExport(module,"worldGuideCapture",out var guides)?(delegate* unmanaged<nint,nint,int,int>)guides:null;
        unifiedPoll=(delegate* unmanaged<nint,uint*,int>)NativeLibrary.GetExport(module,"unifiedPoll");
        unifiedCloseAsync=(delegate* unmanaged<nint,nint>)NativeLibrary.GetExport(module,"unifiedCloseAsync");
        uiSetMode=NativeLibrary.TryGetExport(module,"uiSetMode",out var mode)?(delegate* unmanaged<int,void>)mode:null;
        appliedUiDetect=-1;
        if(NativeLibrary.TryGetExport(module,"uiStatus",out var state))uiStatus=(delegate* unmanaged<nint,int>)state;
        effectCopies=NativeLibrary.TryGetExport(module,"effectCopies",out var copies)?(delegate* unmanaged<nint,ulong>)copies:null;
        if(NativeLibrary.TryGetExport(module,"uiSamples",out var samples))uiSamples=(delegate* unmanaged<nint,ulong>)samples;
        takeUiFailure=NativeLibrary.TryGetExport(module,"takeUiFailure",out var failure)
            ?(delegate* unmanaged<nint,ulong>)failure:null;
        nvReadyTiming=NativeLibrary.TryGetExport(module,"nvReadyTiming",out var readyTiming)
            ?(delegate* unmanaged<nint,ulong*,void>)readyTiming:null;
        nvReflexTiming=NativeLibrary.TryGetExport(module,"nvReflexTiming",out var reflexTiming)
            ?(delegate* unmanaged<nint,ulong*,void>)reflexTiming:null;
        if(NativeLibrary.TryGetExport(module,"nvTiming",out var timing))nvTiming=(delegate* unmanaged<nint,ulong*,void>)timing;
        if(NativeLibrary.TryGetExport(module,"nvStartup",out var startup))nvStartup=(delegate* unmanaged<nint,uint*,int>)startup;
        if(NativeLibrary.TryGetExport(module,"unifiedOpenXe",out var xeOpen)&&NativeLibrary.TryGetExport(module,"xeOptions",out var xeSet)){
            unifiedOpenXe=(delegate* unmanaged<nint*,nint*,void*,char*,int,int>)xeOpen;
            xeOptions=(delegate* unmanaged<nint,int,int,int>)xeSet;
        }
        traceFrameOrder=NativeLibrary.TryGetExport(module,"traceFrameOrder",out var traceExport)
            ?(delegate* unmanaged<nint,int,void>)traceExport:null;
        if(NativeLibrary.TryGetExport(module,"nvOptions",out var options))nvOptions=(delegate* unmanaged<nint,int,int,int>)options;
        nvPresentMix=NativeLibrary.TryGetExport(module,"nvPresentMixV1",out var mix)
            ?(delegate* unmanaged<nint,ulong>)mix:null;
        nvRetryMultiplier=NativeLibrary.TryGetExport(module,"nvRetryMultiplierV1",out var retry)
            ?(delegate* unmanaged<nint,int,int>)retry:null;
        if(NativeLibrary.TryGetExport(module,"dlssgEngine",out var engineSetter))dlssgEngine=(delegate* unmanaged<int,void>)engineSetter;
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
        if(!enable&&session==0)IntelActive=DlssActive=false;
        Paused=false;
        TrackDeficit(0,0,0);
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
        if(!plain&&DlssActive&&!CanReuseNv(mode)){
            if(SessionFlip&&!sessionCompat&&mode==OutputMode.DlssFlip)
                log("DLSSG 恢复 · 等待旧队列退出，再重建交换链");
            return false;
        }
        if(!plain&&IntelActive&&!CanReuseXe)return false;
        if(DlssActive)DlssError="";
        var currentBackend=DlssActive?NvMode:IntelActive?OutputMode.IntelFlip:OutputMode.FsrFlip;
        if(plain ? !Combined : !SessionFlip||mode!=currentBackend)return false;
        frameBudget.Reset();
        reportPlain=plain;
        pressure.Reset();latencyPolicy.Reset();
        cameraReady=false;continuity=default;resetInput=true;
        TrackDeficit(0,0,0);
        Combined=!plain;
        confirmedGeneration=false;
        multiplierRecovery=default;
        Flip=plain;
        ResetPlateSnapshot();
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
    private int emptyGenerationWindows;
    // A working proxy can submit exactly one original per input indefinitely.
    // Count only sustained SDK work. HUD protection and intentional passthrough
    // must not time out a pending settings change.
    private bool CheckEmptyGeneration(bool eligible,bool guarded,long elapsed,long completed,ulong attempts,long generated){
        bool pending=PendingSettings is { Generation:true };
        if(!eligible||guarded||!DlssActive||(!pending&&!stopSlow)||elapsed>2000||
            completed<10||attempts<(ulong)completed/2||generated!=0){
            emptyGenerationWindows=0;
            return false;
        }
        if(++emptyGenerationWindows<5)return false;
        emptyGenerationWindows=0;
        string reason=$"{NvLabel} 未生成帧";
        if(!FallBackToFlip(reason))return false;
        DlssError=DlssXefg&&HasOptionalFg
            ?reason+"，请检查 NVIDIA App 帧生成覆盖"
            :reason+"，已保留 Flip";
        log(DlssError);
        return true;
    }
    // #19: a ReShade add-on can own the back buffer for the whole session, so
    // the pre-UI image never arrives and Streamline would wait forever. Real
    // sessions recovered within 21 s; one that never generated needs less proof.
    private int missingBaseWindows;
    private (bool Protect,int Ui)? separateHud;
    internal string FallbackNote {get;private set;}="";
    private bool CheckMissingBase(bool eligible,long elapsed,int inputs,int captured,long generated){
        if(!eligible||!SeparateHud||elapsed>2000||inputs<10||captured!=0||generated!=0){
            missingBaseWindows=0;
            return false;
        }
        if(++missingBaseWindows<(confirmedGeneration?30:10))return false;
        missingBaseWindows=0;
        const string reason="取不到界面底图";
        if(!DlssActive){
            UseFullFrame(reason+"，暂用完整插值");
            return false;
        }
        if(Runtimes.Missing(OutputMode.FsrFlip)==null&&!budget.Blocked&&!budget.AvoidRebuild){
            RequestMode(OutputMode.FsrFlip);
            UseFullFrame(reason+"，暂用 FSR FG");
            return true;
        }
        if(!FallBackToFlip(reason))return false;
        DlssError=reason+"，已保留 Flip";
        return true;
    }
    // Runtime only. The saved UI choice returns with the next output request.
    private void UseFullFrame(string note){
        separateHud??=(protectHud,FsrUi);
        protectHud=false;
        FsrUi=3;
        FallbackNote=note;
        log(note);
    }
    private void UseSeparateHud(){
        if(separateHud is not {} saved)return;
        separateHud=null;
        FallbackNote="";
        protectHud=saved.Protect;
        FsrUi=saved.Ui;
    }
    private static bool GameUiAway()=>Plugin.GameGui.GameUiHidden||Plugin.ClientState.IsGPosing||
        Plugin.Condition[ConditionFlag.OccupiedInCutSceneEvent]||Plugin.Condition[ConditionFlag.WatchingCutscene]||
        Plugin.Condition[ConditionFlag.WatchingCutscene78];
    private bool FallBackToFlip(string reason="连续两秒提交帧数低于游戏输入"){
        if(trialRequested||pendingMode.HasValue||!Combined||session==0||engine==0)return false;
        pendingTrial=false;
        if(!TryKeepSwapChain(OutputMode.Flip))return false;
        LastRequest=OutputMode.Flip;
        FlipNote(reason+"，已停用补帧并保留 Flip");
        return true;
    }
    private void CloseCombined(){
        confirmedGeneration=false;
        multiplierRecovery=default;
        frameBudget.Reset();
        Recovering=false;
        if(session!=0){
            cancelledBeforeChain=DlssActive&&engine!=0&&nvStartup!=null&&nvStartup(engine,null)!=0;
            retiringStreamline=DlssActive;retiringIntel=IntelActive||DlssActive;
        }
        latencyPolicy.Reset();
        pressure.Reset();
        DlssActive=false;
        IntelActive=false;Combined=false;combinedDeadline=0;showing=Paused=false;
        ColorLabel="";
        pendingColorChange=false;
        PlatesEnabled=sentPlates=false;
        if(session==0)return;
        Flip=false;
        var old=session;
        hasReShade=false;
        ResetUiSession();
        session=engine=sessionSource=0;
        cameraReady=false;continuity=default;resetInput=true;
        Rate="";
        Retire(old);
    }
    private void ResetUiSession(){
        ResetPlateSnapshot();
        afterEval=gotHud=sceneBound=candidatePending=drawPending=false;
        Interlocked.Exchange(ref MidframeCopies,0);
        uiReported=-1;
        UiSampleText=UiStatusText=LayerStatus=HudReport="";
        hudRouter=default;
        hudWindow.Reset();
        tail.Reset();
        tailBegan=0;
    }
    private void Retire(nint old){
        retirementStarted=Environment.TickCount64;
        nextRetireProbe=0;
        WaitingForVram=false;
        retirementWarned=false;
        retiringWorker=new SafeWaitHandle(unifiedCloseAsync(old),true);
    }
    private void ComboFail(string reason,bool transient=false){
        if(transient)KeepGeneration();
        if(session==0)IntelActive=DlssActive=false;
        Combined=false;
        if(Flip){Flip=false;FlipStatus=reason;}
        ComboNote(reason+"，已请求恢复游戏输出");
    }
    // Keep the output worker and the user's engine/multiplier. The existing
    // plain-frame path composites the full image and invalidates FG history.
    private void BudgetTransition(long now){
        resetInput=true;cameraReady=captureBusy=false;continuity=default;
        ResetUiSession();
        pressure.Reset();
        latencyPolicy.Reset();
        Limiter.ResetSample();
        TrackDeficit(0,0,0);
        slowSamples=0;
        showing=false;
        requestedAt=now;
        ComboHud=Rate=ActualRate=ScheduleStats="";
        ComboNote(frameBudget.Bypass?"GPU 持续过载，暂时仅输出原帧":"恢复补帧，等待新画面");
    }
    private void SetComboPaused(bool background,long now){
        if(Paused==background)return;
        frameBudget.Hold();
        TrackDeficit(0,0,0);
        resetInput=true;cameraReady=false;continuity=default;
        latencyPolicy.Reset();
        bool keep=pressure.ChangeFocus(background,now,
            Combined&&!PlainFrames&&!Recovering&&!trialRequested&&!pendingMode.HasValue,
            Volatile.Read(ref AreaReadyAt));
        showing=false;
        afterEval=gotHud=sceneBound=false;
        ComboHud=Rate="";
        Limiter.ResetSample(keep);
        Paused=background;
        if(!background&&keep&&pressure.Limit(0)>0)log($"前台恢复 · 保留原帧上限 {pressure.Limit(0):F1} FPS");
        slowSamples=0;
        requestedAt=now;
        ComboNote(Recovering?(background?"输出拥堵，正在排空队列":"队列已排空，等待新画面"):
            background?"后台暂停，保留输出会话":"已回到前台，等待新画面");
    }
    private long resizeAfter,stallSince;
    private int stallRestarts;
    // A stall that still trips the watchdog rebuilds the output a few times
    // before giving up, so a scene switch never leaves generation off.
    private bool RestartStalledOutput(long now){
        if(trialRequested||pendingMode.HasValue)return false;
        if(Combined&&budget.AvoidRebuild){
            budget.Exhausted(now);
            StopForMemory();
            return true;
        }
        if(now-stallSince>60000){stallSince=now;stallRestarts=0;}
        if(++stallRestarts>3)return false;
        pendingMode=ActiveMode;
        pendingTrial=false;
        resizeAfter=now+1500;
        CloseCombined();
        ComboNote($"输出超时或持续拥堵，稍后自动重建（{stallRestarts}/3）");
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
            if(retiringWorker!=null)return;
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
                ComboFail("未找到游戏交换链",true);CloseCombined();return;
            }
            void* source=dev->SwapChain->DXGISwapChain;
            if(session==0){
                if(!DlssActive&&!IntelActive&&!PrepareAmd()){
                    if(now-requestedAt>10000)ComboFail("运行库检查超时");
                    return;
                }
                if(module==0)Load();
                if(IntelActive&&!intelCheck!.IsCompleted)return;
                string selected=DlssActive?sessionPath:runtime;
                if(IntelActive){
                    var check=intelCheck!.GetAwaiter().GetResult();
                    selected=check.Path;
                    if(check.Failure.Length!=0){
                        XeFallback=check.Failure;
                        xeMfgSession=false;
                    }
                    if(xeMfgSession&&(unifiedOpenXe==null||requestedXe==2||!Radeon)){
                        if(unifiedOpenXe==null)XeFallback="请更新原生桥，已回退 ×2";
                        xeMfgSession=false;
                        selected=Path.Combine(Runtimes.Intel.Current,"libxess_fg.dll");
                    }
                }
                int openXe=requestedXe==0?4:requestedXe;
                ColorInfo color=default;
                int encoding=rgb10Mode;
                int hr=unifiedOpenColor==null?CheckLegacyColor(source,out color):0;
                if(hr==0){
                    fixed(nint* p=&session,q=&engine)fixed(char* file=selected)
                        hr=unifiedOpenColor!=null
                            ? unifiedOpenColor(p,q,source,file,IntelActive&&xeMfgSession?openXe:2,&color,encoding)
                            : IntelActive&&xeMfgSession
                            ? unifiedOpenXe(p,q,source,file,openXe)
                            : unifiedOpen(p,q,source,file);
                }
                RecordColor(color,hr,encoding);
                if(hr<0){
                    if(TryScRgbFallback(hr,color))return;
                    if(ColorError(hr).Length!=0){StopColorOutput(hr);return;}
                    ComboFail(hr switch{
                        unchecked((int)0x80070005)=>"请切回游戏窗口",
                        unchecked((int)0x887A0004)=>"当前交换链不支持联合输出，请检查显示模式",
                        unchecked((int)0x80070057)=>"输出参数无效，请检查游戏分辨率与窗口客户区是否一致",
                        _=>$"启动失败 0x{hr:X8}"
                    },hr==unchecked((int)0x80070005));
                    return;
                }
                congestion.NewSession();
                nvStarted=DlssActive?now:0;
                if(DlssActive&&nvOptions!=null)nvOptions(engine,requestedMultiplier,requestedMultiplier==0?adaptiveTarget:0);
                if(IntelActive&&xeMfgSession&&xeOptions!=null)xeOptions(engine,requestedXe,requestedXe==0?adaptiveTarget:0);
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
            if(pendingColorChange){RebuildColorOutput(now);return;}
            uint* info=stackalloc uint[4]{0,0,0,0};
            int rc=unifiedPoll(session,info);
            if(rc==-3122){
                Interlocked.Exchange(ref budgetFault,1);
                return;
            }
            if(rc==-1005){RestartWindowOutput(now);return;}
            if(rc==ColorChanged){RebuildColorOutput(now);return;}
            if(rc<0&&ColorError(rc).Length!=0){StopColorOutput(rc);return;}
            if(rc==4)return; // Still draining. Do not feed the native worker.
            if(rc==2){
                Recovering=false;
                SetComboPaused(true,now);
                return;
            }
            if(Recovering&&rc==-1001){
                Recovering=false;
                congestion.Rebuilt(now);
                if(RestartStalledOutput(now))return;
                ComboFail("队列排空超时");CloseCombined();return;
            }
            if(Paused)SetComboPaused(false,now);
            Recovering=false;
            if(rc==3){
                frameBudget.Hold();
                // The native side hid its window until frames arrive again.
                showing=false;requestedAt=now;slowSamples=0;
                ComboHud=Rate="";
                Limiter.ResetSample(pressure.Resuming);
                ComboNote("游戏暂停送帧，暂时显示原生画面");
                return;
            }
            if(rc==-1001&&RestartStalledOutput(now))return;
            if(rc<0){
                if(IntelActive&&xeMfgSession&&rc<=-2000&&rc>=-2199){
                    XeFallback=$"XeMFG 启动或运行失败（{rc}），回退 ×2";
                    log(XeFallback);
                    bool trial=trialRequested;
                    CloseCombined();
                    pendingMode=OutputMode.IntelFlip;
                    pendingTrial=trial;
                    return;
                }
                var reason=rc switch{
                    -3101=>"其他组件已加载 Streamline，无法创建第二个输出会话",
                    -3102=>"Streamline 运行库加载失败",
                    -3103=>$"Streamline 初始化失败 0x{detail(engine):X}，重启游戏前请使用其他引擎",
                    -3104 or -3105 or -3118 or -3123=>RecordSupportFailure(rc),
                    -3106=>$"Streamline 设备绑定失败 0x{detail(engine):X}，重启游戏前请使用其他引擎",
                    -3121=>$"DLSSG GPU 围栏等待超时（{detail(engine)} ms）",
                    -3120=>"Streamline 资源未安全释放，请切换其他引擎或重启游戏",
                    -3119=>"旧 Streamline 会话尚未退出，请稍后重试",
                    -3107=>"DLSS FG 交换链创建失败",
                    -3108=>"DLSS FG 相机或纹理提交失败",
                    -3109=>"DLSS FG 启用失败",
                    -3110=>"DLSS FG 帧标记失败",
                    -3111=>$"DLSS FG 运行异常 · 状态 0x{detail(engine):X}",
                    -3112=>"SM86 后端加载失败",
                    -3113=>"SM86 后端安装失败",
                    -3114=>"SM86 内核包校验失败",
                    -3115=>"SM86 显卡架构适配失败",
                    -3116=>"CUDA XeFG 引擎配置失败",
                    -3117=>"DLSS FG / CUDA XeFG 引擎切换未完成",
                    -1001=>"输出超时",
                    -1002=>"输出窗口失效或尺寸变化",
                    -1004=>"鼠标命中检查失败",
                    _=>$"错误 {NativeError.Describe(rc)} / 0x{detail(engine):X8}"
                };
                ComboFail($"{reason} · 阶段 {info[3]}",rc==-1002);CloseCombined();return;
            }
            // A working proxy may still be presenting only original frames.
            // Confirm a new generated frame after startup or a hot switch.
            if(showing&&Combined&&!PlainFrames&&info[1]!=lastGenerated)confirmedGeneration=true;
            if(!showing){
                if(rc==0)return;
                frameBudget.Hold();
                outputSample=null;
                showing=true;
                emptyGenerationWindows=missingBaseWindows=0;
                congestion.Start(now);
                if(trialRequested&&combinedDeadline==0)combinedDeadline=now+15000;
                combinedSample=now;lastReal=info[0];lastGenerated=info[1];lastDisplay=info[2];
                if(nvStarted!=0&&nvStartup!=null){
                    uint* ms=stackalloc uint[2];
                    int route=nvStartup(engine,ms);
                    if(route>0)log($"Streamline · {((route&3)==2?"复用设备":"首次绑定")}{((route&4)!=0?" · XeFG 绑定 NGX 模型库":"")} · 初始化 {ms[0]} ms · 绑定与交换链 {ms[1]} ms · 含后台等待 {now-nvStarted} ms");
                    nvStarted=0;
                }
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
                RecordOutput(now,submissions,now-combinedSample);
                bool eligible=Combined&&!trialRequested&&lastDisplay!=0&&InWorld&&!Paused&&
                    combinedSample>=Volatile.Read(ref AreaReadyAt)&&!pendingMode.HasValue&&GameForeground();
                if(PlainFrames){
                    emptyGenerationWindows=0;
                    pressure.Reset();
                    FlipStatus=$"Flip · 原始帧 {submissions*1000.0/(now-combinedSample):F1}/s · 跳过 {missed}";
                    if(frameBudget.Bypass){
                        int load=GpuMonitor?.Read(AdapterLuid)?.Percent??-1;
                        ActualRate=$"实际 {submissions*1000.0/(now-combinedSample):F0} FPS";
                        Rate="过载保护 · 仅原帧";
                        ComboStatus=ComboHud=$"{ActualRate}  ·  {Rate}";
                        ScheduleStats=$"过载保护 · GPU {load}% · 跳过 {missed}";
                        frameBudget.ObservePlain(now,now-combinedSample,eligible&&CanBypass,submissions,missed,load);
                        if(!frameBudget.Bypass){BudgetTransition(now);return;}
                    }
                    if(reportPlain||lastGenerated!=info[1]||trialRequested)
                        log($"{FlipStatus} · 额外生成 {info[1]-lastGenerated}");
                    reportPlain=false;
                    combinedSample=now;lastReal=info[0];lastGenerated=info[1];lastDisplay=info[2];
                    hudCaptured=submittedInputs=0;hudWindow.Reset();
                    return;
                }
                ReportHud(IntelActive,now);
                bool guarded=SeparateHud&&ReportUiStatus();
                int busy=busySkips;
                int offered=submittedInputs+missed;
                float service=UpdateScheduleStats(missed,locked,out double? presentMs,out double workerMs,out double? producerWaitMs,out ulong nvAttempts);
                if(frameCount!=0){
                    ScheduleStats+=$" · Reflex 帧首 {earlyCount}/{frameCount}";
                    if(maxReflexStartTicks>0)ScheduleStats+=$" · 帧首调用最长 {1000.0*maxReflexStartTicks/System.Diagnostics.Stopwatch.Frequency:F2} ms";
                    if(workerOnlyCount>0)ScheduleStats+=$" · 固定输出线程 {workerOnlyCount}/{frameCount}";
                }
                ResetReflexSample();
                bool protect=balanceFsrQueue&&lastDisplay!=0&&InWorld&&!Paused&&submissions>completed;
                bool adaptive=(DlssActive&&requestedMultiplier==0)||(IntelActive&&xeMfgSession&&requestedXe==0);
                var sample=(protect||adaptive)?GpuMonitor?.Read(AdapterLuid):null;
                int gpu=sample?.Percent??-1;
                float previousCap=GpuCap;
                pressure.Observe(balanceFsrQueue&&lastDisplay!=0,completed,busy,now-combinedSample,guarded,
                    protect?gpu:-1,service,missed);
                if(!guarded||pressure.Cap>0)pressure.Gpu.Observe(protect&&pressure.Cap==0,completed,now-combinedSample,gpu,service);
                if(gpu>=0)ScheduleStats+=$" · GPU {gpu}% {(sample!.Board?"NVML":"PDH")}";
                if(GpuCap>0)ScheduleStats+=$" · GPU 保护 {GpuCap:F1} FPS";
                if(previousCap!=GpuCap)log($"GPU 保护 · 原帧上限 {previousCap:F1} → {GpuCap:F1} · 利用率 {gpu} · 输入耗时 {service:F2} ms");
                TrackDeficit(now,lastDisplay!=0?offered:0,submissions);
                if(!guarded)Limiter.ObserveWindow(completed,submissions,missed);
                else Limiter.ResetSample(keepRatio:true);
                double k=1000.0/(now-combinedSample);
                if(IntelActive)ActiveXe=xeOptions==null?2:xeOptions(engine,0,0);
                int activeMultiplier=DlssActive&&nvOptions!=null?nvOptions(engine,0,0):2;
                if(adaptive&&adaptiveLoad!=null){
                    bool ready=eligible&&!guarded&&GpuCap==0&&pressure.Cap==0&&Relief==0&&slowSamples==0;
                    // GPU sampling and output reporting are independent 1 Hz clocks.
                    int load=sample!=null&&now-sample.Time<1400?gpu:-1;
                    adaptiveLoad(engine,ready?load:-2);
                }
                int factor=IntelActive?ActiveXe:activeMultiplier;
                ulong mix=DlssActive&&nvPresentMix!=null?nvPresentMix(engine):0;
                bool fixedCuda=DlssActive&&DlssXefg&&requestedMultiplier is 3 or 4;
                if(multiplierRecovery.Observe(requestedMultiplier,activeMultiplier,StreamlineLimit,
                        fixedCuda&&eligible&&!guarded&&!Recovering&&busy==0&&missed==0&&showing,
                        !budget.AvoidRebuild&&pressure.Cap==0&&GpuCap==0&&Relief==0&&slowSamples==0,
                        now-combinedSample,completed,nvAttempts,mix)){
                    int retry=nvRetryMultiplier==null?-1:nvRetryMultiplier(engine,requestedMultiplier);
                    log($"CUDA XeFG · 固定 ×{requestedMultiplier} 连续提交 ×{multiplierRecovery.Observed} · "+
                        (retry==1?"已请求按指定倍率重新启用":retry<0?"宿主版本较旧，需重启游戏后重试":"输出状态变化，跳过重试"));
                }
                if(fixedCuda&&mix!=0)
                    ScheduleStats+=$" · SDK 上限 ×{StreamlineLimit} · 各倍率次数 ×1/2/3/4 {mix&65535}/{(mix>>16)&65535}/{(mix>>32)&65535}/{mix>>48}";
                if(fixedCuda&&nvRetryMultiplier!=null)
                    ScheduleStats+=nvRetryMultiplier(engine,0) switch{
                        1=>" · 等待重启倍率",2=>" · 已按设置倍率重新启用",3=>" · 重新启用被拒绝",4=>" · 已跳过倍率重试",_=>""
                    };
                Limiter.ProbeCapacity(!guarded&&GpuCap==0&&pressure.Cap==0&&adaptive,factor,adaptiveTarget,missed,now);
                string nvRate=multiplierRecovery.Observed is >0 and var measured
                    ?$"{NvLabel} ×{measured}（设置 ×{requestedMultiplier}）":$"{NvLabel} ×{activeMultiplier}";
                Rate=DlssActive&&submittedInputs>0&&info[1]==lastGenerated
                    ?$"{NvLabel} +0/s · {(SeparateHud&&hudCaptured==0?"缺底图，补帧暂停":"未生成")}"
                    :$"{(DlssActive?nvRate:IntelActive?$"XeFG ×{ActiveXe}":"FSR FG")} +{(info[1]-lastGenerated)*k:F0}/s";
                ActualRate=$"实际 {(info[2]-lastDisplay)*k:F0} FPS";
                ComboHud=$"{ActualRate}  ·  {Rate}";
                ComboStatus=$"{ComboHud} · 输入 {(submittedInputs+missed)*k:F0} · 跳过 {missed}";
                if(Limiter.Current>0)ComboStatus+=$" · 原始帧上限 {Limiter.Current:F1} FPS";
                if(IntelActive&&(requestedXe>2||requestedXe==0)&&XeFallback.Length>0)ComboStatus+=" · "+XeFallback;
                if(DlssActive&&StreamlineLimit>0&&requestedMultiplier>StreamlineLimit)
                    ComboStatus+=$" · 请求 ×{requestedMultiplier}，当前后端上限 ×{StreamlineLimit}";
                if(DlssActive&&completed>=10&&info[1]!=lastGenerated&&Math.Abs(submissions/(double)completed-factor)>.25)
                    ScheduleStats+=$" · SDK 提交倍率 {submissions/(double)completed:F2}（引擎 ×{factor}）";
                if(SeparateHud)ComboStatus+=$" · 底图 {hudCaptured}/{submittedInputs}";
                else if(!IntelActive&&!DlssActive)ComboStatus+=" · 完整插值";
                int captured=hudCaptured,inputs=submittedInputs;
                hudCaptured=submittedInputs=0;hudWindow.Reset();
                if(SourceTiming is { } timing){
                    Span<float> intervals=stackalloc float[512];
                    if(timing.Read(intervals,out float avg,out float p95,out float p99)>0)
                        ScheduleStats+=$" · 原帧间隔 avg/P95/P99 {avg:F2}/{p95:F2}/{p99:F2} ms";
                }
                ScheduleStats+=$" · 输入重置 {inputResets} · 渲染 {renderW}×{renderH} · MV {sourceMx:F2}/{sourceMy:F2} → {usedMx:F2}/{usedMy:F2}";
                inputResets=0;
                if(pressure.Cap>0)ScheduleStats+=$" · 队列限速 {pressure.Cap:F1}";
                if(frameBudget.MinBurstCap>0)ScheduleStats+=$" · 短时保护最低上限 {frameBudget.MinBurstCap:F1} FPS";
                if(Relief>0)ScheduleStats+=$" · 过载保护 {Relief}";
                if(trialRequested || DlssActive || missed>0)log($"联合输出 · {ComboStatus} · 阶段 {info[3]} · {SrName} 累计 {XeFrames} · {ScheduleStats.Replace('\n',' ')} · 原帧完成 {completed}/{offered}");
                if(CheckEmptyGeneration(eligible,guarded,now-combinedSample,completed,nvAttempts,info[1]-lastGenerated))return;
                if(CheckMissingBase(eligible&&(captured!=0||!GameUiAway()),now-combinedSample,inputs,captured,info[1]-lastGenerated))return;
                // A frame accepted late in this window may complete in the next.
                // Compare submissions against actual offers, not completions + misses.
                if(SlowGeneration(lastDisplay!=0&&submissions<offered)){
                    if(!FallBackToFlip()){
                        ComboFail("连续两秒提交帧数低于游戏输入");CloseCombined();
                    }
                    return;
                }
                // Give the optional two-window stop priority while it is counting.
                // It cannot detect a source deficit masked by generated frames.
                var recovery=congestion.Observe(now,now-combinedSample,
                    eligible,offered,completed,submissions,busy,missed,presentMs,workerMs,
                    stopPending:slowSamples!=0,cudaMultiplier:DlssActive&&DlssXefg?activeMultiplier:0,gpu:gpu);
                if(recovery!=CongestionAction.None){
                    log($"持续拥堵 · {recovery} · 输入 {offered} · 原帧完成 {completed} · 提交 {submissions} · 倍率 ×{factor} · 忙 {busy}/{missed} · Present {presentMs?.ToString("F2")??"--"} ms · 队列 {workerMs:F2} ms");
                    if(recovery==CongestionAction.Drain&&unifiedRecover!=null&&unifiedRecover(session)==1){
                        Recovering=true;
                        SetComboPaused(true,now);
                        ResetUiSession();
                        return;
                    }
                    if(recovery!=CongestionAction.Original&&RestartStalledOutput(now)){
                        congestion.Rebuilt(now);
                        return;
                    }
                    if(!FallBackToFlip("输出持续拥堵")){
                        ComboFail("输出持续拥堵");CloseCombined();
                    }
                    return;
                }
                int before=frameBudget.Level;
                frameBudget.Observe(now,now-combinedSample,eligible&&protect&&!guarded&&slowSamples==0&&
                    combinedSample>=requestedAt+1500,offered,completed,submissions,busy,missed,gpu,workerMs,CanBypass,adaptive&&factor>2,producerWaitMs);
                RequestScaleStep=frameBudget.ScaleRequested;
                if(before!=frameBudget.Level||frameBudget.Bypass)log($"过载保护 · {(frameBudget.SourceStarved?"输入受限":frameBudget.Bypass?"仅原帧":"队列或恢复")} · {before} → {frameBudget.Level} · GPU {gpu}% · 原帧 {completed}/{offered} · 忙 {busy} · 队列 {workerMs:F2} ms");
                if(frameBudget.Bypass){BudgetTransition(now);return;}
                combinedSample=now;lastReal=info[0];lastGenerated=info[1];lastDisplay=info[2];
            }
        }catch(Exception ex){ComboFail(ex.Message);CloseCombined();}
    }
    private delegate* unmanaged<nint,int,void> traceFrameOrder;
    private long traceUntil;
    private bool traceApplied;
    private bool FrameTraceVisible => traceUntil>Environment.TickCount64 && !Plugin.GameGui.GameUiHidden;
    internal void ToggleFrameTrace(){
        long now=Environment.TickCount64;
        traceUntil=traceUntil>now?0:now+60000;
        log(traceUntil==0?"帧序诊断 · 关闭":"帧序诊断 · 开启 60 秒");
    }
    private void DrawFrameTrace(){
        var viewport=ImGui.GetMainViewport();
        var draw=ImGui.GetForegroundDrawList(viewport);
        var origin=viewport.Pos+new System.Numerics.Vector2(MathF.Floor(viewport.Size.X/2)-132,8);
        int code=0xd000|(ImGui.GetFrameCount()&4095);
        for(int i=0;i<16;i++){
            var p=origin+new System.Numerics.Vector2(8*i,0);
            uint color=((code>>(15-i))&1)!=0?0xffffffffu:0xff000000u;
            draw.AddRectFilled(p,p+new System.Numerics.Vector2(8,6),color);
            draw.AddRectFilled(p+new System.Numerics.Vector2(0,6),p+new System.Numerics.Vector2(8,12),color^0xffffffu);
        }
    }
    private void QueueCombined(){
        tailDrawn=true;
        if(Paused||(!Combined&&!SessionFlip)||session==0||disposed)return;
        try{
            if(FrameTraceVisible)DrawFrameTrace();
            uiTail??=new UiTail(SubmitCombined,log);
            RegisterGuides();
            uiTail.Queue();
        }catch(Exception ex){ComboFail(ex.Message);}
    }
    private void SubmitCombined(ImDrawList* list,ImDrawCmd* command){
        if(staging==this){tailSeen=true;stageLayers(0);return;}
        SubmitOutput();
    }
    private void SubmitOutput(bool held=false){
        if(Paused||(!Combined&&!SessionFlip)||disposed)return;
        if(!Monitor.TryEnter(gate)){
            Interlocked.Increment(ref gateSkips);
            return;
        }
        try{
            if(disposed||Paused||pendingColorChange||(!Combined&&!SessionFlip)||session==0||engine==0)return;
            var dev=Device.Instance();
            if(dev==null||dev->SwapChain==null||(nint)dev->SwapChain->DXGISwapChain!=sessionSource)return;
            bool trace=FrameTraceVisible;
            if(traceFrameOrder!=null&&(trace||traceApplied)){
                traceFrameOrder(engine,trace?1:0);
                traceApplied=trace;
            }
            if(DlssActive&&DlssXefg)SubmitPlates();
            int rc=PlainFrames?unifiedPlain(engine,(void*)sessionSource):(IntelActive||DlssActive)?SubmitIntel():unifiedSubmit(engine,(void*)sessionSource);
            if(rc==-3122)Interlocked.Exchange(ref budgetFault,1);
            else if(rc==ColorChanged)pendingColorChange=true;
            else if(rc==-1001)return; // Owner poll handles bounded stall recovery.
            else if(DlssActive&&(rc is -3104 or -3105 or -3118 or -3123))ComboFail(RecordSupportFailure(rc));
            else if(rc<0)ComboFail($"取帧失败 {NativeError.Describe(rc)}",NativeError.Stage(rc).Length!=0);
            else if(rc==0){
                // A deliberate hold is not lost throughput.
                if(held&&!captureBusy)return;
                if(captureBusy)busySkips++;
                Interlocked.Increment(ref skipped);
            }
            else {
                submittedInputs++;
                if(SeparateHud&&!PlainFrames){
                    if(gotHud&&(hudProbe.Difference||hudProbe.DrawCapture)&&(uiStatus==null||uiStatus(engine) is not (19 or 23)))hudProbe.Result=-10;
                    hudRouter.Complete(hudProbe,gotHud);
                    bool confirmed=gotHud&&!hudProbe.Unverified;
                    if(confirmed)hudCaptured++;
                    hudWindow.Add(hudProbe,confirmed);
                }
            }
            if((rc>0||rc==0&&captureBusy)&&balanceFsrQueue&&!PlainFrames){
                long now=Environment.TickCount64;
                if(now>=Volatile.Read(ref AreaReadyAt))frameBudget.Record(now,rc==0,pressure.Cap);
                else frameBudget.Hold();
            }
            captureBusy=false;
        }catch(Exception ex){ComboFail(ex.Message);}
        finally{Monitor.Exit(gate);}
    }
}
