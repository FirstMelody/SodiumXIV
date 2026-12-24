using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration
{
    private const string OwnerKey="SodiumXIV.SM86.NativeBridge.v1";
    private const string HostDigestKey="SodiumXIV.Streamline.HostDigest.v1";
    private const string WorkerKey="SodiumXIV.Streamline.Retirement.v1";
    private const string OutputWorkerKey="SodiumXIV.Output.Retirement.v1";
    private const int HostWaitLimitMs=15000;
    private delegate* unmanaged<int> hostBusy;
    private long hostWaitingSince;
    // The resident host cannot be unloaded. A changed one starts with the game.
    internal bool HostOutdated {get;private set;}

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
            if(domain.GetData(OwnerKey) is nint owner){
                if(domain.GetData(HostDigestKey) is not string resident)
                    throw new IOException("旧版渲染桥仍持有 Streamline，首次升级需重启游戏");
                if(attach(owner)==0)throw new IOException("Streamline 宿主接口不兼容，请重启游戏");
                HostOutdated=resident!=digest;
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
                status="首次加载常驻宿主";
            }
            hostBusy=(delegate* unmanaged<int>)busy;
        }
        log($"Streamline · {status}");
    }

    private string? HostRetirementFailure(){
        if(DlssActive||hostBusy==null||nvTiming==null||module==0)return null;
        ulong* state=stackalloc ulong[2];
        nvTiming(0,state);
        if(state[1]==0x27&&state[0] is 2 or 4)
            return "显存不足，Streamline 未能安全释放，请重启游戏";
        if(state[1]!=0)
            return $"Streamline 上次释放失败（阶段 {state[0]}，0x{state[1]:X}），请重启游戏";
        return null;
    }

    private bool HostReady(){
        AttachHost();
        bool available=DlssActive||hostBusy()==0;
        if(HostRetirementFailure() is string failure)throw new IOException(failure);
        if(available){hostWaitingSince=0;return true;}
        long now=Environment.TickCount64;
        if(hostWaitingSince==0){
            hostWaitingSince=now;
            ComboNote("正在等待上一版 Streamline 会话退出");
        }
        if(now-hostWaitingSince<HostWaitLimitMs)return false;
        throw new IOException("Streamline 旧会话未退出，已取消启动，请重启游戏");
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
