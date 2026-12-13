using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration
{
    private delegate* unmanaged<nint*,nint*,void*,char*,int> unifiedOpen;
    private delegate* unmanaged<nint,void*,int> unifiedSubmit;
    private delegate* unmanaged<nint,uint*,int> unifiedPoll;
    private delegate* unmanaged<nint,void> unifiedClose;
    private nint session,sessionSource;
    private ImDrawCallback? submitCallback;
    internal volatile bool Combined;
    internal volatile bool IntelActive;
    private delegate* unmanaged<nint,void*,float*,int> intelSubmit;
    private Task<string>? intelCheck;
    internal void StartIntel(bool test=true){
        if(Combined||Flip||Enabled||session!=0||engine!=0||output!=0)return;
        intelCheck=Task.Run(()=>{
            var file=Path.Combine(Runtimes.Intel.Current,"libxess_fg.dll");
            VerifyXe(file,Runtimes.Intel.Expected(file,"EC5E0C65E075570C6EDE72618BB666D0BE0C2E10B2EA9762C0FE8CB8E375AB27"));
            var ll=Path.Combine(Runtimes.Intel.Current,"libxell.dll");
            VerifyXe(ll,Runtimes.Intel.Expected(ll,"D2030DCD694FDA8F2EC7E044B13E6DB8F0B56D4BA9113A5EFAD334E3F3DED8C7"));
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
    internal bool Preparing=>Combined&&!showing;
    private uint lastGenerated,lastReal,lastDisplay;
    private int skipped,slowSamples,hudCaptured,submittedInputs;
    internal volatile string ComboHud="";
    internal volatile string ComboStatus="已关闭";
    private void LoadUnified(){
        unifiedOpen=(delegate* unmanaged<nint*,nint*,void*,char*,int>)NativeLibrary.GetExport(module,"unifiedOpen");
        intelSubmit=(delegate* unmanaged<nint,void*,float*,int>)NativeLibrary.GetExport(module,"intelSubmit");
        unifiedSubmit=(delegate* unmanaged<nint,void*,int>)NativeLibrary.GetExport(module,"unifiedSubmit");
        unifiedPoll=(delegate* unmanaged<nint,uint*,int>)NativeLibrary.GetExport(module,"unifiedPoll");
        unifiedClose=(delegate* unmanaged<nint,void>)NativeLibrary.GetExport(module,"unifiedClose");
    }
    private void ComboNote(string value){ComboStatus=value;log("联合输出 · "+value);}
    internal void SetCombined(bool enable,bool test=true){
        if(enable && (Enabled||Flip||engine!=0||output!=0||session!=0)){
            ComboNote("请先关闭单独的插帧和无边框 Flip。");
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
        ComboNote(enable?"等待前台无边框游戏和超分输入":"已关闭");
    }
    private void CloseCombined(){
        IntelActive=false;Combined=false;combinedDeadline=0;showing=Paused=false;
        if(session==0)return;
        afterEval=gotHud=sceneBound=false;
        var old=session;
        session=engine=sessionSource=0;
        Rate="";
        unifiedClose(old);
    }
    private void ComboFail(string reason){
        IntelActive=false;Combined=false;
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
        ComboNote(background?"后台暂停，保留补帧会话":"已回到前台，等待新画面");
    }
    private void ComboTick(){
        lock(gate)try{
            if(disposed||!Combined){CloseCombined();return;}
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
                if(!IntelActive&&!PrepareAmd())return;
                if(module==0)Load();
                if(IntelActive&&!intelCheck!.IsCompleted)return;
                string selected=IntelActive?intelCheck!.GetAwaiter().GetResult():runtime;
                int hr;
                fixed(nint* p=&session,q=&engine)fixed(char* file=selected)
                    hr=unifiedOpen(p,q,source,file);
                if(hr<0){
                    ComboFail(hr switch{
                        unchecked((int)0x80070005)=>"请切回游戏并使用无边框全屏",
                        unchecked((int)0x887A0004)=>"当前交换链不支持联合输出，请检查显示模式",
                        unchecked((int)0x80070057)=>"请将游戏分辨率设为显示器分辨率，最高 3840×2160",
                        _=>$"启动失败 0x{hr:X8}"
                    });
                    return;
                }
                sessionSource=(nint)source;
                combinedSample=now;lastReal=lastGenerated=lastDisplay=0;skipped=slowSamples=0;
                ComboNote("后台初始化 · 原生画面保持可用");
                return;
            }
            if(sessionSource!=(nint)source){ComboFail("交换链已变化");CloseCombined();return;}
            uint* info=stackalloc uint[4]{0,0,0,0};
            int rc=unifiedPoll(session,info);
            if(rc==2){
                SetComboPaused(true,now);
                return;
            }
            if(Paused)SetComboPaused(false,now);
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
                ComboNote($"已切换 · 启动 {now-requestedAt} ms · 启动期间未插帧 {skipped} 次");
                Interlocked.Exchange(ref skipped,0);
                hudCaptured=submittedInputs=0;
                return;
            }
            if(now-combinedSample>=1000){
                int missed=Interlocked.Exchange(ref skipped,0);
                long completed=info[0]-lastReal;
                long submissions=info[2]-lastDisplay;
                Limiter.ObserveWindow(completed,submissions,missed);
                double k=1000.0/(now-combinedSample);
                Rate=$"{(IntelActive?"XeFG":"FSR FG")} +{(info[1]-lastGenerated)*k:F0}/s";
                ComboHud=$"输入 {(submittedInputs+missed)*k:F0}  ·  {Rate}  ·  提交 {(info[2]-lastDisplay)*k:F0}/s";
                ComboStatus=$"{ComboHud} · 跳过 {missed}";
                if(SeparateHud)ComboStatus+=$" · UI 分离 {hudCaptured}/{submittedInputs}";
                hudCaptured=submittedInputs=0;
                if(trialRequested || missed>0)log($"联合输出 · {ComboStatus} · 阶段 {info[3]} · XeSS 累计 {XeFrames}");
                // Exclude startup. Compare complete one-second windows only.
                if(lastDisplay!=0 && submissions < completed+missed)
                    slowSamples++;
                else slowSamples=0;
                if(slowSamples>=2){
                    ComboFail("连续两秒提交帧数低于游戏输入");CloseCombined();return;
                }
                combinedSample=now;lastReal=info[0];lastGenerated=info[1];lastDisplay=info[2];
            }
        }catch(Exception ex){ComboFail(ex.Message);CloseCombined();}
    }
    private void QueueCombined(){
        if(Paused||!Combined||session==0||disposed)return;
        try{
            submitCallback??=SubmitCombined;
            ImGui.GetForegroundDrawList(ImGui.GetMainViewport()).AddCallback(submitCallback,null);
        }catch(Exception ex){ComboFail(ex.Message);}
    }
    private void SubmitCombined(ImDrawList* list,ImDrawCmd* command){
        if(Paused||!Combined||disposed)return;
        if(!Monitor.TryEnter(gate)){
            Interlocked.Increment(ref skipped);
            return;
        }
        try{
            if(disposed||Paused||!Combined||session==0||engine==0)return;
            var dev=Device.Instance();
            if(dev==null||dev->SwapChain==null||(nint)dev->SwapChain->DXGISwapChain!=sessionSource)return;
            int rc=IntelActive?SubmitIntel():unifiedSubmit(engine,(void*)sessionSource);
            if(rc<0)ComboFail($"取帧失败 {rc}");
            else if(rc==0)Interlocked.Increment(ref skipped);
            else {submittedInputs++;if(gotHud)hudCaptured++;}
        }catch(Exception ex){ComboFail(ex.Message);}
        finally{Monitor.Exit(gate);}
    }
}
