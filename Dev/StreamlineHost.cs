using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration
{
    private const string OwnerKey="SodiumXIV.SM86.NativeBridge.v1";
    private const string HostDigestKey="SodiumXIV.Streamline.HostDigest.v1";
    private const string BindingKey="SodiumXIV.Streamline.BindingFailure.v1";
    private const string RestartKey="SodiumXIV.Streamline.RestartQueued.v1";
    private const string WorkerKey="SodiumXIV.Streamline.Retirement.v1";
    private const string OutputWorkerKey="SodiumXIV.Output.Retirement.v1";
    private const int HostWaitLimitMs=15000;
    private delegate* unmanaged<int> hostBusy;
    private delegate* unmanaged<uint*,uint,int> hostBindFailure;
    private nint prepareHost;
    private Task<(int Code,uint Detail)>? preparation;
    private StreamlineBinding? bindingFailure;
    private string? bindingNotice;
    internal string? TakeBindingNotice()=>Interlocked.Exchange(ref bindingNotice,null);
    internal string? BindingReport=>Volatile.Read(ref bindingFailure)?.Detail;
    internal bool ExternalNrConflict=>Volatile.Read(ref bindingFailure)?.PossibleNrConflict==true;
    internal bool CheckedCuda=>checkingMode==OutputMode.CudaFlip;
    internal static string ExternalNrBridge=>StreamlineBinding.DetectBridge(Plugin.NrModule);
    private long nextBridgeCheck;
    private bool bridgeLoaded;
    internal bool ExternalNrWarning{
        get{
            if(DlssActive||DlssError.Length!=0)return false;
            long now=Environment.TickCount64;
            if(now>=nextBridgeCheck){
                bridgeLoaded=ExternalNrBridge.Length!=0;
                nextBridgeCheck=now+1000;
            }
            return bridgeLoaded;
        }
    }

    private string? BindingFailure(uint? legacyCode=null){
        if(Volatile.Read(ref bindingFailure) is {} prior)return prior.Message;
        uint* data=stackalloc uint[3];
        StreamlineBinding failure;
        if(hostBindFailure!=null&&hostBindFailure(data,3)==1)
            failure=new(data[0],data[1],data[2],ExternalNrBridge);
        else if(legacyCode.HasValue)failure=new(0,legacyCode.Value,0,ExternalNrBridge);
        else return null;
        if(Interlocked.CompareExchange(ref bindingFailure,failure,null) is {} first)return first.Message;
        // Retain only CLR values across reloads. This also covers a legacy
        // resident host with no snapshot export and an unloaded NR bridge.
        AppDomain.CurrentDomain.SetData(BindingKey,(failure.Step,failure.Raw,failure.Flags,failure.Bridge));
        log(failure.Detail);
        if(failure.PossibleNrConflict)Interlocked.Exchange(ref bindingNotice,failure.Message);
        return failure.Message;
    }
    private long hostWaitingSince;
    // The resident host cannot be unloaded. A changed one starts with the game.
    internal bool HostOutdated {get;private set;}
    // A plugin reload cannot change the first NGX user in this process.
    internal static void QueueRestart(Configuration settings,bool cuda){
        AppDomain.CurrentDomain.SetData(RestartKey,true);
        settings.TryFgOnRestart=cuda?DlssFgEngine.XeSS:DlssFgEngine.Dlss;
    }
    internal static OutputMode? TakeRestartRequest(Configuration settings){
        var domain=AppDomain.CurrentDomain;
        if(settings.TryFgOnRestart is not {} engine||domain.GetData(OwnerKey)!=null||domain.GetData(RestartKey)!=null)return null;
        settings.TryFgOnRestart=null;
        return engine switch{
            DlssFgEngine.XeSS=>OutputMode.CudaFlip,
            DlssFgEngine.Dlss=>OutputMode.DlssFlip,
            _=>null
        };
    }

    private void AttachHost(){
        if(hostBusy!=null)return;
        if(!NativeLibrary.TryGetExport(module,"dlssgBridgeVersion",out var version)||
           ((delegate* unmanaged<int>)version)()!=2||
           !NativeLibrary.TryGetExport(module,"dlssgAttachHost",out var bind)||
           !NativeLibrary.TryGetExport(module,"dlssgHostBusy",out var busy))
            throw new IOException("渲染桥不支持独立 Streamline 宿主，请检查插件安装包");
        var attach=(delegate* unmanaged<nint,int>)bind;
        string folder=Path.Combine(flipDirectory,"Streamline");
        string digest=File.ReadAllText(Path.Combine(folder,"bridge.sha256")).Trim();
        if(digest.Length!=64||!digest.All(Uri.IsHexDigit))throw new IOException("Streamline 宿主清单无效");
        string status;
        lock(string.Intern(OwnerKey)){
            var domain=AppDomain.CurrentDomain;
            nint libraryHandle;
            if(domain.GetData(OwnerKey) is nint owner){
                if(domain.GetData(HostDigestKey) is not string resident)
                    throw new IOException("旧版渲染桥仍持有 Streamline，首次升级需重启游戏");
                if(attach(owner)==0)throw new IOException("Streamline 宿主接口不兼容，请重启游戏");
                HostOutdated=resident!=digest;
                libraryHandle=owner;
                status=resident==digest?"复用常驻宿主":"复用兼容宿主，重启游戏后更新宿主";
            }else{
                string library=Path.Combine(folder,digest+".dll");
                using var input=File.OpenRead(library);
                if(Convert.ToHexString(SHA256.HashData(input))!=digest)throw new IOException("Streamline 宿主校验失败");
                nint handle=NativeLibrary.Load(library);
                if(attach(handle)==0){
                    NativeLibrary.Free(handle);
                    throw new IOException("Streamline 宿主与渲染桥版本不匹配");
                }
                domain.SetData(OwnerKey,handle);
                domain.SetData(HostDigestKey,digest);
                libraryHandle=handle;
                status="首次加载常驻宿主";
            }
            if(NativeLibrary.TryGetExport(libraryHandle,"sodiumStreamlineBindFailureV1",out var failure))
                hostBindFailure=(delegate* unmanaged<uint*,uint,int>)failure;
            NativeLibrary.TryGetExport(libraryHandle,"sodiumStreamlinePrepareV1",out prepareHost);
            hostBusy=(delegate* unmanaged<int>)busy;
        }
        log($"Streamline · {status}");
    }

    private string? HostRetirementFailure(){
        if(DlssActive||hostBusy==null||nvTiming==null||module==0)return null;
        ulong* state=stackalloc ulong[2];
        nvTiming(0,state);
        if(state[1]==0)return null;
        log($"Streamline 上次释放失败 · 阶段 {state[0]} · 0x{state[1]:X}");
        return state[1]==0x27&&state[0] is 2 or 4?"显存不足，请重启游戏":"Streamline 释放失败，请重启游戏";
    }

    private bool HostReady(){
        AttachHost();
        if(BindingFailure() is string binding)throw new IOException(binding);
        bool available=DlssActive||hostBusy()==0;
        if(HostRetirementFailure() is string failure)throw new IOException(failure);
        if(available){hostWaitingSince=0;return true;}
        long now=Environment.TickCount64;
        if(hostWaitingSince==0){
            hostWaitingSince=now;
            ComboNote(preparation is {IsCompleted:false}?"正在检查补帧兼容性":"正在等待上一版 Streamline 会话退出");
        }
        if(now-hostWaitingSince<HostWaitLimitMs)return false;
        throw new IOException("Streamline 响应超时，请重启游戏");
    }

    private static (int,uint) PrepareHost(nint entry,string path,long adapter,int flags,uint w,uint h){
        var prepare=(delegate* unmanaged<char*,long,int,uint,uint,uint*,int>)entry;
        uint detail=0;
        fixed(char* file=path){
            int rc=prepare(file,adapter,flags,w,h,&detail);
            return (rc,detail);
        }
    }

    // Never switch away from a working output to discover a terminal bind
    // failure. The worker owns no managed callback or unloadable renderer code.
    private bool CheckExternalNr(OutputMode mode,string path){
        if(preparation==null){
            if(prepareHost==0||DlssActive||!Rtx||!AdapterReady||ExternalNrBridge.Length==0)return true;
            // Leave FP16 and unsupported buffers to the existing colour gate.
            CheckLegacyColor((void*)GameSwapChain(),out var surface);
            if(surface.Samples!=1||surface.Actual is not (28 or 24)||surface.Width==0||surface.Height==0)return true;
            var entry=prepareHost;
            long luid=AdapterLuid;
            uint width=surface.Width,height=surface.Height;
            int flags=StreamlineFlags(mode==OutputMode.CudaFlip,checkingCompat,cudaFlow);
            preparation=Task.Run(()=>PrepareHost(entry,path,luid,flags,width,height));
            log("外置 NR 已加载 · 提前检查 Streamline 绑定");
            return false;
        }
        if(!preparation.IsCompleted)return false;
        var (rc,code)=preparation.GetAwaiter().GetResult();
        if(rc==0)return true;
        log($"Streamline 预绑定失败 · {rc} · 0x{code:X8}");
        throw new IOException(SupportError(rc)?SupportReason(rc,code,mode==OutputMode.CudaFlip):
            StartupError(rc)??"帧生成准备失败，请导出诊断包");
    }

    private void HandOffWorker(){
        if(retiringWorker==null)return;
        if(retiringStreamline&&!retiringWorker.IsInvalid){
            lock(string.Intern(WorkerKey)){
                AppDomain.CurrentDomain.SetData(WorkerKey,(retiringWorker,retirementStarted,cancelledBeforeChain));
            }
        }else if(!retiringWorker.IsInvalid){
            lock(string.Intern(WorkerKey)){
                AppDomain.CurrentDomain.SetData(OutputWorkerKey,(retiringWorker,retirementStarted,retiringIntel));
            }
        }else retiringWorker.Dispose();
        retiringWorker=null;
    }

    internal void AdoptWorker(){
        if(AppDomain.CurrentDomain.GetData(BindingKey) is ValueTuple<uint,uint,uint,string> snapshot)
            bindingFailure=new(snapshot.Item1,snapshot.Item2,snapshot.Item3,snapshot.Item4);
        lock(string.Intern(WorkerKey)){
            var domain=AppDomain.CurrentDomain;
            if(domain.GetData(OutputWorkerKey) is ValueTuple<SafeWaitHandle,long,bool> output){
                domain.SetData(OutputWorkerKey,null);
                (retiringWorker,retirementStarted,retiringIntel)=output;
                log("接续上一版输出线程的退出检查");
                return;
            }
            if(domain.GetData(WorkerKey) is not ValueTuple<SafeWaitHandle,long,bool> worker)return;
            domain.SetData(WorkerKey,null);
            (retiringWorker,retirementStarted,cancelledBeforeChain)=worker;
            retiringIntel=retiringStreamline=true;
        }
        log("Streamline · 接续上一版输出线程的退出检查");
    }
}
