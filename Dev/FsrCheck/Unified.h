#pragma once
#include <memory>
// A session is stopped asynchronously. The worker never calls managed code.
// A module reference keeps the native worker alive across Dalamud hot reload.
struct UnifiedSession {
    std::unique_ptr<Engine> e{new Engine};
    HANDLE worker{};
    HWND owner{};
    HWND popup{};
    RECT bounds{};
    bool shown{},paused{};
    OutputFocus focus;
    UINT resumeCount{},resumeFrame{};
    bool resuming{};
    ULONGLONG resumeUntil{},drainStarted{};
    ULONGLONG progress=GetTickCount64();
    UINT lastCount{};
    ULONGLONG inputAt=GetTickCount64();
    UINT inputFrame{};
    ~UnifiedSession(){
        if(worker)CloseHandle(worker);
        if(popup && IsWindow(popup)){
            if(GetWindowThreadProcessId(popup,nullptr)==GetCurrentThreadId())DestroyWindow(popup);
            else PostMessageW(popup,WM_CLOSE,0,0);
        }
    }
};
using UnifiedRef=std::shared_ptr<UnifiedSession>;
struct UnifiedWorker {
    UnifiedRef ref;
    std::wstring path;
    ComPtr<ID3D11Device> device;
    HMODULE library;
    UINT width,height;
    static DWORD WINAPI start(void* raw){
        auto data=static_cast<UnifiedWorker*>(raw);
        auto library=data->library;
        data->ref->e->run(data->device.Get(),data->path.c_str(),data->width,data->height);
#ifdef SODIUM_DLSSG
        if(data->ref->e->quarantine)return 0; // Deliberately retain the failed device and module.
#endif
        delete data;
        if(library)FreeLibraryAndExitThread(library,0);
        return 0;
    }
};
static HRESULT launchUnified(UnifiedRef& ref,ID3D11Device* device,UINT w,UINT h,const wchar_t* path,bool unified=true){
    auto& e=*ref->e;
    if(!e.wake||!e.completed||(device->GetCreationFlags()&D3D11_CREATE_DEVICE_SINGLETHREADED))return E_FAIL;
    e.window=ref->popup;
    e.unified=unified;
    auto data=std::make_unique<UnifiedWorker>(UnifiedWorker{ref,path,device,nullptr,w,h});
#ifndef FPCN_COMBO_TEST
    if(!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
        reinterpret_cast<LPCWSTR>(&UnifiedWorker::start),&data->library))return E_FAIL;
#endif
    auto raw=data.release();
    HANDLE thread=CreateThread(nullptr,0,UnifiedWorker::start,raw,0,nullptr);
    if(!thread){
        if(raw->library)FreeLibrary(raw->library);
        delete raw;
        return E_FAIL;
    }
    ref->worker=thread;
    return S_OK;
}
API HRESULT standaloneOpenColor(UnifiedRef** out,Engine** engine,ID3D11Texture2D* depth,const wchar_t* path,
                                 IDXGISwapChain* source,fgcolor::Info* info,UINT rgb10=0){
    if(!out||!engine||!depth||!path||*out||*engine)return E_INVALIDARG;
    try{
        D3D11_TEXTURE2D_DESC desc{};depth->GetDesc(&desc);
        if(int rc=fgsize::validate(desc.Width,desc.Height,false))return rc;
        ComPtr<ID3D11Device> device;depth->GetDevice(&device);
        auto handle=std::make_unique<UnifiedRef>(std::make_shared<UnifiedSession>());
        if(source){
            DXGI_SWAP_CHAIN_DESC d{};
            if(FAILED(source->GetDesc(&d)))return E_INVALIDARG;
            if(d.BufferDesc.Width!=desc.Width||d.BufferDesc.Height!=desc.Height)return fgsize::sizeMismatch;
            auto& s=**handle;
            auto hr=fgcolor::probe(source,d,s.e->color,s.e->display,info,rgb10);
            if(FAILED(hr))return hr;
        }
        HRESULT result=launchUnified(*handle,device.Get(),desc.Width,desc.Height,path,false);
        if(FAILED(result))return result;
        *engine=(*handle)->e.get();
        *out=handle.release();
        return S_OK;
    }catch(...){return E_FAIL;}
}
API HRESULT standaloneOpen(UnifiedRef** out,Engine** engine,ID3D11Texture2D* depth,const wchar_t* path){
    return standaloneOpenColor(out,engine,depth,path,nullptr,nullptr);
}
static HWND makeComboWindow(HWND owner,RECT bounds){
    // A layered window cannot be promoted to Independent Flip, which also keeps
    // G-Sync/FreeSync from tracking this swap chain. WS_EX_TRANSPARENT already
    // passes mouse input through, so the window can stay a plain flip surface.
    return CreateWindowExW(WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW|WS_EX_TRANSPARENT,
        L"STATIC",L"",WS_POPUP,bounds.left,bounds.top,bounds.right-bounds.left,bounds.bottom-bounds.top,
        owner,nullptr,GetModuleHandleW(nullptr),nullptr);
}
static bool mousePasses(HWND owner,HWND popup,POINT p){
    auto target=WindowFromPoint(p);
    return target && target!=popup && GetAncestor(target,GA_ROOT)==owner;
}
API HRESULT unifiedOpenColor(UnifiedRef** out,Engine** engine,IDXGISwapChain* source,const wchar_t* file,int multiplier,fgcolor::Info* info,UINT rgb10=0){
    try{
        if(!out||!engine||!source||!file||*out||*engine||multiplier<2||multiplier>4)return E_INVALIDARG;
        DXGI_SWAP_CHAIN_DESC d{};
        if(FAILED(source->GetDesc(&d))||!d.Windowed||!Borderless::supportsEffect(d.SwapEffect))return DXGI_ERROR_UNSUPPORTED;
        auto handle=std::make_unique<UnifiedRef>(std::make_shared<UnifiedSession>());
        auto& s=**handle;
        s.owner=d.OutputWindow;
        if(!Borderless::active(s.owner,s.bounds)||GetWindowThreadProcessId(s.owner,nullptr)!=GetCurrentThreadId())return E_ACCESSDENIED;
        s.focus.stable(GetTickCount64());
        UINT w=s.bounds.right-s.bounds.left,h=s.bounds.bottom-s.bounds.top;
        if(int rc=fgsize::window(w,h,d.BufferDesc.Width,d.BufferDesc.Height))return rc;
        ComPtr<ID3D11Device> dev;
        if(FAILED(source->GetDevice(IID_PPV_ARGS(&dev))))return E_NOINTERFACE;
        HRESULT hr=fgcolor::probe(source,d,s.e->color,s.e->display,info,rgb10);
        if(FAILED(hr))return hr;
        s.e->intel.requested=multiplier;
        s.e->useIntel=std::wstring_view(file).ends_with(L"libxess_fg.dll");
#ifdef SODIUM_DLSSG
        s.e->useNv=std::wstring_view(file).ends_with(L"sl.interposer.dll");
        if(s.e->useNv){
            s.e->nv=streamline.load();
            if(!s.e->nv)return E_NOINTERFACE;
            s.e->nvFlags=streamlineFlags.load();
            unsigned choice=(s.e->nvFlags>>8)&3;
            s.e->nvFlow=choice==0||(choice==3&&UINT64(w)*h>=8294400)?0x410:choice==2?0x208:0x408;
        }
#endif
        // Both the Intel SDK and the CUDA XeFG runtime exclude scRGB.
        // Reject before opening either runtime, especially the strict CUDA path.
        bool xe=s.e->useIntel,compatDlss=false;
#ifdef SODIUM_DLSSG
        xe|=s.e->useNv&&(s.e->nvFlags&1);
        compatDlss=s.e->useNv&&(s.e->nvFlags&4);
#endif
        if(!s.e->color.supports(xe,compatDlss))return fgcolor::incompatibleBackend;
        s.popup=makeComboWindow(s.owner,s.bounds);
        if(!s.popup||SendMessageW(s.popup,WM_NCHITTEST,0,MAKELPARAM(s.bounds.left+4,s.bounds.top+4))!=HTTRANSPARENT)return E_FAIL;
        s.e->hasLayers=layers::connect(source);
        HRESULT result=launchUnified(*handle,dev.Get(),w,h,file);
        if(FAILED(result))return result;
        *engine=s.e.get();
        *out=handle.release();
        return S_OK;
    }catch(...){return E_FAIL;}
}
API HRESULT unifiedOpenXe(UnifiedRef** out,Engine** engine,IDXGISwapChain* source,const wchar_t* file,int multiplier){
    return unifiedOpenColor(out,engine,source,file,multiplier,nullptr);
}
#ifdef SODIUM_DLSSG
API int dlssgBridgeVersion(){return 2;}
API int dlssgAttachHost(HMODULE library){
    auto api=sodium::queryHost(library);
    if(!api)return 0;
    const sodium::HostApi* expected=nullptr;
    if(!streamline.compare_exchange_strong(expected,api)&&expected!=api)return 0;
    return 1;
}
API int dlssgHostBusy(){
    auto api=streamline.load();
    return api&&api->busy();
}
API void nvReadyTiming(Engine* e,UINT64* out){
    if(!e||!out)return;
    out[0]=e->nvProducerWait.exchange(0,std::memory_order_relaxed);
    out[1]=e->nvCopyWait.exchange(0,std::memory_order_relaxed);
}
// Reflex sleep per frame, wherever it ran, and producer waits for the worker.
API void nvReflexTiming(Engine* e,UINT64* out){
    if(!e||!out)return;
    out[0]=e->nvReflexSleep.exchange(0,std::memory_order_relaxed);
    out[1]=e->nvEarlyWait.exchange(0,std::memory_order_relaxed);
}
API void nvTiming(Engine* e,UINT64* out){
    if(!out)return;
    if(!e){
        if(auto api=streamline.load())api->retirement(out);
        else out[0]=out[1]=0;
        return;
    }
    out[0]=e->nvSamples.exchange(0);out[1]=e->nvPresentUs.exchange(0);
    out[2]=e->nvWaitUs.exchange(0);out[3]=e->nvEarly.exchange(0);out[4]=e->nvLimit.load();
}
API int nvStartup(Engine* e,UINT* timings){
    if(!e||!e->useNv)return 0;
    if(!timings){
        return InterlockedCompareExchange(&e->nvOpening,2,0)==0?1:0;
    }
    timings[0]=e->nvInitMs;timings[1]=e->nvBindMs;
    return (e->nvReused?2:1)|(e->nvModel?4:0);
}
API UINT64 nvPresentMixV1(Engine* e){
    return e&&e->useNv?e->nvMix.exchange(0):0;
}
API int nvRetryMultiplierV1(Engine* e,UINT multiplier){
    if(!multiplier)return e?int(e->nvRetryState.load()):0;
    if(!e||!e->useNv||!(e->nvFlags&1)||multiplier<3||multiplier>4||
       e->nvPolicy.load()!=multiplier||e->nvActual.load()!=multiplier||e->nvLimit.load()<multiplier)return 0;
    if(!e->nvEnableAt)return -1; // Resident host predates this extension.
    e->nvRetryState=1;
    e->nvRetry=multiplier;
    return 1;
}
API int nvOptions(Engine* e,int multiplier,int target){
    if(!e||!e->useNv)return 2;
    if(multiplier>0||target>0){
        const unsigned cap=multiplier==0?4u:unsigned(std::clamp(multiplier,2,4));
        unsigned policy=cap|(unsigned(std::clamp(target,0,480))<<8);
        if(e->nvPolicy.exchange(policy)!=policy){
            e->nvRetry=0;
            e->nvRetryState=0;
            e->nvMix=0;
        }
    }
    return int(e->nvActual.load());
}
API void dlssgEngine(int engine){
    streamlineFlags=UINT(engine);
}
#endif
API HRESULT unifiedOpen(UnifiedRef** out,Engine** engine,IDXGISwapChain* source,const wchar_t* file){
    return unifiedOpenXe(out,engine,source,file,2);
}
// -1: telemetry unavailable, -2: protection active / not eligible to probe.
API void adaptiveLoad(Engine* e,int load){
    if(e)e->adaptiveLoad.store((GetTickCount64()<<8)|UINT(std::clamp(load,-2,100)+2),std::memory_order_relaxed);
}
API int xeOptions(Engine* e,int multiplier,int target){
    if(!e||!e->useIntel)return 0;
    if(multiplier>0||target>0){
        const unsigned cap=multiplier==0?4u:unsigned(std::clamp(multiplier,2,4));
        e->xePolicy=cap|(unsigned(std::clamp(target,0,480))<<8);
    }
    return e->intel.applied;
}
API int plateMotion(Engine* e,const PlateMotion::Box* boxes,int count){
    if(!e||(count>=0&&!e->canSmoothPlates()))return -1;
    e->plates.set(boxes,count);
    return e->plates.failed?-1:e->plates.moved;
}
API int worldGuideCapture(Engine* e,IDXGISwapChain* sc,int begin){
    if(!e||!sc||!e->unified||!e->ready||e->busy||!e->guideShader)return 0;
    ComPtr<ID3D11Texture2D> back;
    if(FAILED(sc->GetBuffer(0,IID_PPV_ARGS(&back))))return 0;
    return e->guides.mark(e->a.Get(),e->ctx.Get(),back.Get(),e->W,e->H,begin!=0);
}
API int intelSubmit(Engine* e,IDXGISwapChain* sc,const float* camera){
    if(!e||(!e->useIntel&&!e->useNv)||!camera)return -1;
    if(!e->ready)return 0;
    memcpy(e->camera,camera,sizeof(e->camera));
    try{return e->enqueue(sc);}catch(...){return -5216;}
}
API int unifiedPlain(Engine* e,IDXGISwapChain* sc){
    try{return e&&e->unified?e->enqueue(sc,true):-1;}catch(...){return -5217;}
}
API int unifiedSubmit(Engine* e,IDXGISwapChain* sc){
    try{return e&&e->unified?e->enqueue(sc):-1;}catch(...){return -5218;}
}
// Only the owner thread changes visibility. Keep the worker and swap chain alive
// through Alt+Tab, without presenting stale content or charging idle time to the watchdog.
static void pauseUnified(UnifiedSession& s){
    // Windows may re-show owned popups when their owner is restored.
    if(s.popup&&(s.shown||IsWindowVisible(s.popup)))ShowWindow(s.popup,SW_HIDE);
    s.shown=false;
    if(s.paused)return;
    s.paused=true;
    s.e->adaptiveLoad=0;
    s.e->closeEvents();
    s.e->offscreen.Reset();
    s.e->ready=false;
    s.e->skipped=true;
}
// Called by the owner under the same gate as unifiedPoll. Keep the worker
// running to retire queued GPU work, without blocking the game or changing focus.
API int unifiedRecover(UnifiedRef* ref){
    if(!ref||!*ref)return 0;
    auto& s=**ref;
    if(!s.shown||s.paused||s.drainStarted||s.e->fault)return 0;
    pauseUnified(s);
    s.drainStarted=GetTickCount64();
    return 1;
}
static int progressStatus(UnifiedSession& s,UINT* info,ULONGLONG now){
    auto& e=*s.e;
    info[0]=e.realCount;info[1]=e.generatedCount;info[2]=e.displayCount;info[3]=e.phase;
    if(int rc=e.fault.load())return rc;
    if(s.drainStarted){
        const auto elapsed=now-s.drainStarted;
        if(e.busy||e.rendering||info[0]!=UINT(e.frame))return elapsed>=1500?-1001:4;
        if(elapsed<200)return 4;
#ifdef SODIUM_DLSSG
        if(e.useNv&&(e.nvFlags&1))e.refreshCuda=true;
#endif
        s.drainStarted=0;
    }
    if(s.paused){
        s.paused=false;
        s.resumeUntil=now+2500;
        s.progress=now;
        s.resumeCount=info[2];
        s.resumeFrame=UINT(e.frame)+1;
        s.resuming=true;
    }
    if(info[2]!=s.lastCount){s.progress=now;s.lastCount=info[2];}
    // No new input and nothing in flight: the game stopped feeding frames
    // (GPose, loading, render target rebuild). The output has not failed.
    const UINT frame=UINT(e.frame);
    if(frame!=s.inputFrame){
        // Everything queued at the last poll has completed, so nothing was
        // stuck during the gap. A long hitch on the game thread is not a stall.
        if(info[0]==s.inputFrame||info[0]==frame)s.progress=now;
        s.inputFrame=frame;s.inputAt=now;
    }
    else if((frame||e.initialized) && info[0]==frame && !e.busy){
        s.progress=now;
        if(s.shown && now-s.inputAt>600){
            // Uncover the game instead of holding a stale picture over it.
            s.resuming=true;
            s.resumeCount=info[2];
            s.resumeFrame=frame+1;
            return 3;
        }
    }
    if(s.shown&&e.nvWarming&&now-s.progress>150){
        s.resuming=true;s.resumeCount=info[2];s.resumeFrame=info[0]+1;
        return 3;
    }
    // After Alt+Tab the compositor can stall even after the first two presents.
    // Uncover the game while the same queue drains. Do not extend a hung session.
    if(e.useNv && s.resumeUntil && now-s.progress>250){
        if(now>=s.resumeUntil && now-s.progress>600)return -1001;
        if(now<s.resumeUntil && s.shown){
            s.resuming=true;s.resumeCount=info[2];s.resumeFrame=info[0]+1;
            return 3;
        }
    }
    if(now-s.progress>(s.shown?600u:(e.useIntel||e.useNv?15000u:4000u)))return -1001;
    if(now>=s.resumeUntil)s.resumeUntil=0;
    if(s.resuming && INT(info[0]-s.resumeFrame)<0)return 0;
    if(info[2]-s.resumeCount<2)return 0;
    s.resuming=false;
    return 1;
}
static int trackWindow(UnifiedSession& s,const RECT& r){
    if(!EqualRect(&r,&s.bounds)){
        if(r.right-r.left!=s.bounds.right-s.bounds.left||r.bottom-r.top!=s.bounds.bottom-s.bounds.top){
            pauseUnified(s);
            return -1005;
        }
        if(!SetWindowPos(s.popup,nullptr,r.left,r.top,0,0,
            SWP_NOZORDER|SWP_NOSIZE|SWP_NOACTIVATE|SWP_NOOWNERZORDER))return -1003;
        s.bounds=r;
    }
    return 0;
}
static int backgroundUnified(UnifiedSession& s){
    s.focus.lost();
    s.drainStarted=0;
    pauseUnified(s);
    return 2;
}
template<class ReadActive>
static int pollUnifiedWindow(UnifiedSession& s,UINT* info,ULONGLONG now,ReadActive readActive){
    if(!IsWindow(s.owner)||!IsWindow(s.popup))return -1002;
    RECT r{};
    if(!readActive(r))return backgroundUnified(s);
    // An owner restore can also re-show the popup after the focus check
    // has settled but before the first fresh frame has been submitted.
    if(!s.shown&&IsWindowVisible(s.popup))ShowWindow(s.popup,SW_HIDE);
    // A brief focus return must not restart the worker, reset the watchdog,
    // or consume the post-resume frame gate. A queue drain is not focus loss.
    bool stable=s.focus.stable(now);
    if(!stable&&s.paused)return 2;
    if(int change=trackWindow(s,r))return change;
    if(s.e->color.wide()&&s.e->display.stale(s.owner,now)){
        pauseUnified(s);
        return fgcolor::changed;
    }
    auto rc=progressStatus(s,info,now);
    if(rc<0||rc==4)return rc;
    if(rc==3){
        ShowWindow(s.popup,SW_HIDE);
        s.shown=false;
        return 3;
    }
    if(rc>0&&!s.shown){
        if(!stable)return 0;
        auto shown=Borderless::reveal(s.popup,r,readActive);
        if(shown==S_FALSE)return backgroundUnified(s);
        if(FAILED(shown))return -1003;
        s.shown=true;
        POINT center{r.left+(r.right-r.left)/2,r.top+(r.bottom-r.top)/2};
        if(WindowFromPoint(center)==s.popup){
            if(!readActive(r))return backgroundUnified(s);
            return -1004;
        }
    }
    POINT p{};
    if(s.shown && GetCursorPos(&p) && PtInRect(&r,p) && WindowFromPoint(p)==s.popup)return -1004;
    return rc;
}
API int unifiedPoll(UnifiedRef* ref,UINT* info){
    auto& s=**ref;
    return pollUnifiedWindow(s,info,GetTickCount64(),[&](RECT& r){return Borderless::active(s.owner,r);});
}
// Transfer the worker handle to the caller. The thread signals only after
// cleanup, including release of its shared session and native module reference.
API HANDLE unifiedCloseAsync(UnifiedRef* ref){
    if(!ref)return nullptr;
    auto& s=**ref;
    if(s.shown)ShowWindowAsync(s.popup,SW_HIDE);
    HANDLE worker=s.worker;
    s.worker=nullptr;
    s.e->closeEvents();
    s.e->stopping=true;
    SetEvent(s.e->wake);
    delete ref;
    return worker;
}
