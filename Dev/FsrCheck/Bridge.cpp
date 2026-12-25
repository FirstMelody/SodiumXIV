#include "AdaptiveMultiplier.h"
#include "EarlyWait.h"
#include "OutputSize.h"
#include <windows.h>
#include "../FlipTest/Borderless.h"
#include <d3d11_1.h>
#include <d3d12.h>
#include <dxgi1_6.h>
#include <wrl/client.h>
#include <cstdio>
#include <atomic>
#include <string_view>
#include <cmath>
#include <stdexcept>
#include <vector>
#include <api/include/ffx_api_loader.h>
#include <api/include/dx12/ffx_api_dx12.h>
#include <framegeneration/include/ffx_framegeneration.h>
#include <framegeneration/include/dx12/ffx_api_framegeneration_dx12.h>
using Microsoft::WRL::ComPtr;
#include <d3d11_4.h>
#include <d3dcompiler.h>
#include <algorithm>
#include <chrono>
#include <thread>
#include <string>
using namespace std::chrono;
// ReShade's IID_UnwrappedObject (com_utils.hpp). The returned object owns
// a reference but is not guaranteed to expose the requested interface version.
static constexpr GUID unwrapped={0x7f2c9a11,0x3b4e,0x4d6a,{0x81,0x2f,0x5e,0x9c,0xd3,0x7a,0x1b,0x42}};
#if defined(FPCN_COMBO_TEST) || defined(FPCN_SMOKE_TEST) || defined(FPCN_COLOR_TEST)
static bool testLegacyDevice=false;
#endif
// Keep the secondary presentation device independent of the game's
// D3D11 effect runtime. Never change the process-wide SDK configuration.
static HRESULT createOutputDevice(IDXGIAdapter* adapter,ID3D12Device** out){
#ifdef __ID3D12DeviceFactory_INTERFACE_DEFINED__
#if defined(FPCN_COMBO_TEST) || defined(FPCN_SMOKE_TEST) || defined(FPCN_COLOR_TEST)
    if(testLegacyDevice)return D3D12CreateDevice(adapter,D3D_FEATURE_LEVEL_12_0,IID_PPV_ARGS(out));
#endif
    auto getInterface=reinterpret_cast<decltype(&D3D12GetInterface)>(
        GetProcAddress(GetModuleHandleW(L"d3d12.dll"),"D3D12GetInterface"));
    ComPtr<ID3D12DeviceFactory> factory;
    if(getInterface&&SUCCEEDED(getInterface(CLSID_D3D12DeviceFactory,IID_PPV_ARGS(&factory)))){
        auto hr=factory->CreateDevice(adapter,D3D_FEATURE_LEVEL_12_0,IID_PPV_ARGS(out));
        if(SUCCEEDED(hr)){
#ifdef FPCN_COMBO_TEST
            printf(" DX12 factory");
#endif
            return hr;
        }
    }
#endif
    return D3D12CreateDevice(adapter,D3D_FEATURE_LEVEL_12_0,IID_PPV_ARGS(out));
}
// Failures cross the bridge as fixed numbers. Append within a hundred and never
// reuse one: old logs must keep their meaning. Names are in NativeError.cs.
// 50xx open, 51xx input, 52xx submit, 53xx output, 54xx generate, 55xx UI, 56xx XeSS.
#define STEP(id,x) do { auto rc_=(x); if(rc_!=0){error=(unsigned)rc_;return -(id);} }while(0)
struct Surface {
    ComPtr<ID3D11Texture2D> image;
    ComPtr<ID3D11UnorderedAccessView> uav;
    ComPtr<ID3D12Resource> shared;
    ComPtr<ID3D11CommandList> overlay;
    ComPtr<ID3D11ShaderResourceView> finalView;
};
#ifdef FPCN_COMBO_TEST
static void simulateUiPresent();
static bool simulateStall=false,serialTest=false;
static double timings[5];
static steady_clock::time_point enqueued[512];
static double gpuLatency[512],submitTimes[512];
static bool legacyPacing=false;
static UINT peakPending;
static steady_clock::time_point benchStart,stamp;
static void markTime(int i){
    auto now=steady_clock::now();
    timings[i]+=duration<double,std::milli>(now-stamp).count();stamp=now;
}
#endif
// ReShade lists an add-on by its exported NAME/DESCRIPTION instead of the (hash) file name.
extern "C" __declspec(dllexport) const char* NAME="SodiumXIV";
extern "C" __declspec(dllexport) const char* DESCRIPTION="SodiumXIV frame generation: separates ReShade effects from the game UI.";
// Native UI mask: thread ID between the pre-HUD snapshot and Present, so the draw hook stays cheap otherwise.
static std::atomic<DWORD> g_uiPhase{};
// UI recognition: 0 auto, 1 always the native mask, 2 colour difference only (the original path).
static std::atomic<int> g_uiMode{};
// 0 automatic, 1 AMD HUD-less input, 2 separate UI surface, 3 full frame.
static std::atomic<int> g_fsrUi{};
#include "OutputColor.h"
#include "ReShadeLayers.h"
#include "ShaderCache.h"
#include "UiComposition.h"
#include "PlateMotion.h"
#include "WorldGuides.h"
#include "HudResolve.h"
#include "HiddenScene.h"
#include "IntelFG.h"
#ifdef SODIUM_DLSSG
#include "../DlssG/HostApi.h"
static std::atomic<const sodium::HostApi*> streamline{};
static std::atomic<UINT> streamlineFlags{1u<<8};
#endif
#include <mutex>
struct Engine;
static std::mutex fxLock; // guards fxEngine for ReShade mid-frame callbacks
static Engine* fxEngine{};
#include "ffx_antilag2_dx12.h"
namespace al2=AMD::AntiLag2DX12;
// GPUOpen AntiLag2-SDK 390aa4a8, FSR swap chain frame classification.
static constexpr GUID antiLagGuid={0x5083ae5b,0x8070,0x4fca,{0x8e,0xe5,0x35,0x82,0xdd,0x36,0x7d,0x13}};
struct AntiLagData { al2::Context* context; bool enabled; };
enum class Cadence : UINT { LowLatency, Balanced, Smooth };
// Worker only. Reserve time for Present + GPU completion based on recent
// actual costs. React to spikes immediately, release the reserve gradually.
struct SubmitBudget {
    float tailMs{};
    void observe(float cost){
        tailMs=std::min(50.f,std::max(cost,tailMs*.875f));
    }
    float spare(float interval,float age)const{
        return std::max(0.f,interval*.95f-age-tailMs);
    }
};
struct Engine {
    // Release last, after the native queues, devices and vendor swap chains.
    ComPtr<ID3D12Device> outputProxy;
    fgcolor::Color color;
    fgcolor::Display display;
    SubmitBudget budget;
    std::atomic<Cadence> cadence{Cadence::Balanced};
    Cadence lastCadence=Cadence::Balanced;
    steady_clock::time_point queuedAt{},workAt{};
    // Publish count and elapsed microseconds together for consistent samples.
    std::atomic<UINT64> latencySamples{};
    std::atomic<UINT> pendingPeak{};
    UINT backlog{};
    bool useIntel{};
#ifdef SODIUM_DLSSG
    const sodium::HostApi* nv{};
    sodium::PresentStats nvStats{};
    UINT nvFlags{},nvFlow{};
    LONG nvOpening{};
    bool nvCancelled(){return InterlockedCompareExchange(&nvOpening,0,0)==2;}
    std::atomic<unsigned> nvInitMs{},nvBindMs{};
    std::atomic<UINT64> nvPresentUs{},nvWaitUs{},nvSamples{},nvEarly{};
    // Each packed total has its own sample count so a poll mid-frame
    // cannot divide a wait by the number of presents from another interval.
    std::atomic<UINT64> nvProducerWait{},nvCopyWait{};
    std::atomic<UINT64> nvReflexSleep{},nvEarlyWait{};
    std::atomic<UINT> nvSleepUs{},nvLeadUs{};
    static UINT64 packed(long long us){return (UINT64(us)<<20)+1;}
    int beginNv(){
        const auto start=steady_clock::now();
        int rc=nv->begin();
        if(!rc){
            const auto us=duration_cast<microseconds>(steady_clock::now()-start).count();
            nvSleepUs=EarlyWait::average(nvSleepUs,us);
            nvReflexSleep.fetch_add(packed(us),std::memory_order_relaxed);
        }
        return rc;
    }
    // Producer only, bounded to 2 ms. Yield instead of using a timer whose
    // resolution could turn a short wait into a whole system tick.
    bool awaitPresented(){
        auto done=[&]{return !busy&&(!rendering||nvPresented);};
        if(done())return true;
        const auto start=steady_clock::now();
        const UINT budget=EarlyWait::budgetUs(nvSleepUs,nvLeadUs,duration_cast<microseconds>(start-queuedAt).count());
        if(!budget)return false;
        const auto deadline=start+microseconds(budget);
        bool ready=false;
        while(!(ready=done())&&!stopping&&!fault&&steady_clock::now()<deadline)
            if(!SwitchToThread())YieldProcessor();
        nvEarlyWait.fetch_add(packed(duration_cast<microseconds>(steady_clock::now()-start).count()),std::memory_order_relaxed);
        return ready;
    }
    int timedReady(ID3D12Fence* source,UINT64 value,std::atomic<UINT64>& total){
        const auto start=steady_clock::now();
        int rc=awaitInput(source,value);
        if(!rc){
            auto us=duration_cast<microseconds>(steady_clock::now()-start).count();
            total.fetch_add((UINT64(us)<<20)+1,std::memory_order_relaxed);
        }
        return rc;
    }
    UINT64 lastInputValue{};
    ID3D12Fence* lastInputFence{};
    bool quarantine{};
    std::atomic<bool> nvReused{},nvModel{};
    std::atomic<bool> refreshCuda{};
    using EnableAt=int(*)(UINT);
    EnableAt nvEnableAt{};
    std::atomic<UINT> nvRetry{},nvRetryState{};
    std::atomic<UINT64> nvMix{};
    std::atomic<unsigned> nvPolicy{2},nvActual{2},nvLimit{};
    unsigned acceptedMax=2;
    bool multiplierRejected{};
    steady_clock::time_point earlyAt{};
    bool useNv{};
#else
#ifdef FPCN_COMBO_TEST
    bool useNv{};
#else
    static constexpr bool useNv=false;
#endif
#endif
    IntelFG intel;
    // XeMFG multiplier policy: low byte is the cap (0 means adaptive -> 4),
    // upper bits are the requested output rate. Mirrors nvPolicy.
    std::atomic<unsigned> xePolicy{4};
    AdaptiveMultiplier adaptive;
    std::atomic<unsigned> busyInputs{};
    // One owner-thread telemetry update per second. Never query the driver
    // on the output thread or carry idle GPU samples across a pause.
    std::atomic<UINT64> adaptiveLoad{};
    unsigned previousPresents{};
    unsigned chooseMultiplier(unsigned policy,unsigned cap,float dt){
        auto sample=adaptiveLoad.load(std::memory_order_relaxed);
        int gpu=sample && GetTickCount64()-(sample>>8)<1700 ? int(sample&255)-2 : -1;
        return adaptive.choose(policy,cap,dt,busyInputs.exchange(0),gpu,previousPresents);
    }
    // Sleep belongs to the producer. Only shutdown waits for an outstanding
    // call. The worker never holds this mutex while rendering or presenting.
    std::mutex latencyLifetime;
    al2::Context anti{};
    bool amdAdapter{};
    std::atomic<bool> antiReady{};
    std::atomic<bool> antiOn{},antiFailed{},sampleComplete{};
    UINT nextMarker{},openMarker{},queuedMarker{},workMarker{};
    steady_clock::time_point beginTime{},queuedBegin{},workBegin{};
    std::atomic<UINT> submitUs{};
    int startLatency(bool active,bool requestAmd){
        std::unique_lock lock(latencyLifetime,std::try_to_lock);
        if(!lock||!initialized||stopping||fault||!unified)return 0;
#ifdef SODIUM_DLSSG
        if(useNv){
            // Once Present consumes the token, only fence retirement remains.
            // The producer cannot publish another frame until this call returns.
            if(!active||!awaitPresented()||fault||!nv->active()||nv->pending())return 0;
            if(int r=beginNv()){fault=r==sodium::outOfVram?-3122:-3110;return 0;}
            earlyAt=steady_clock::now();
            return 3;
        }
#endif
        if(useIntel){
            if(!active){openMarker=0;sampleComplete=false;return 0;}
            if(intel.markerError)return -1;
            // The worker may release its slot between frame start and capture.
            // Keep one open marker even under backpressure, never synthesize an ID.
            // An input gap (loading/GPose) must not turn into a multi-second
            // simulation sample once the first real frame arrives.
            if(openMarker&&steady_clock::now()-beginTime>milliseconds(250)){
                openMarker=0;sampleComplete=false;
            }
            if(!openMarker){
                UINT id=nextMarker+1;
                int rc=intel.xellSleep(intel.latency,id);
                if(rc!=XELL_RESULT_SUCCESS){intel.fail(rc,id,-1);return -1;}
                nextMarker=id;
                beginTime=steady_clock::now();
                intel.mark(id,XELL_SIMULATION_START);
                openMarker=id;
            }
            return intel.markerError?-1:sampleComplete?1:0;
        }
        bool enable=active&&requestAmd&&amdAdapter&&!antiFailed;
        if(enable&&!antiReady){
            antiReady=al2::Initialize(&anti,b.Get())==S_OK;
            if(!antiReady){antiFailed=true;return -2;}
        }
        if(antiReady&&(enable||antiOn)){
            if(FAILED(al2::Update(&anti,enable,0))){
                antiFailed=true;enable=false;
                al2::Update(&anti,false,0);
            }
            antiOn=enable;
            if(!enable)sampleComplete=false;
        }
        return requestAmd&&antiFailed?-2:enable&&sampleComplete?2:0;
    }
    void latencyBeforePresent(){
        if(!antiReady)return;
        const bool on=antiOn&&!plainOutput&&!antiFailed;
        AntiLagData data{&anti,on};
        if(FAILED(chain->SetPrivateData(antiLagGuid,sizeof(data),&data))||
           (on&&FAILED(al2::MarkEndOfFrameRendering(&anti)))){
            antiFailed=true;sampleComplete=false;
        }else sampleComplete=on;
    }
    float camera[32]{},workCamera[32]{};
    std::atomic<unsigned> error{};
    unsigned W{},H{};
    std::thread worker;
    HANDLE wake=CreateEventW(nullptr,FALSE,FALSE,nullptr);
    HANDLE recorded{};
#ifdef FPCN_SMOKE_TEST
    std::atomic<bool> stallRecording{};
    std::atomic<bool> alignPacing{};
    std::atomic<unsigned> pacingWakes{};
#endif
    std::atomic<bool> stopping{},initialized{},busy{};
    std::atomic<int> fault{};
    bool skipped{};
    float dt{};
    bool pendingReal{};
    DWORD workerId{};
    HMODULE lib{};
    HWND window{};
    ffxFunctions f{};
    ffxContext swap{},model{};
    ComPtr<IDXGISwapChain4> chain;
    ComPtr<ID3D11Device> a;
    ComPtr<ID3D11DeviceContext4> ctx;
    ComPtr<ID3D11DeviceContext> deferred;
    ComPtr<ID3D11ComputeShader> cs;
    ComPtr<ID3D11CommandList> convert,qualityConvert,workQualityConvert;
    static UINT qualityGroups(UINT extent){return (extent*2+23)/24;} // ceil(2/3 extent) in groups of 8
    ComPtr<ID3D11Texture2D> depth;
    ComPtr<ID3D11ShaderResourceView> view;
    ComPtr<ID3D12Device> b;
    ComPtr<ID3D12CommandQueue> queue;
    ComPtr<ID3D12Fence> fence;
    ComPtr<ID3D11Fence> sharedFence,displayGate;
    ComPtr<ID3D12Fence> displayFence;
    HANDLE completed=CreateEventW(nullptr,FALSE,FALSE,nullptr);
    HANDLE timer=CreateWaitableTimerExW(nullptr,nullptr,CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,TIMER_ALL_ACCESS);
    ComPtr<ID3D12CommandAllocator> allocators[3];
    ComPtr<ID3D12GraphicsCommandList> cmd;
    Surface input[6]; // 0/4 real images, 1 depth, 2 motion, 3 midpoint, 5 pre-HUD scene
    bool gotScene{},isolated{},hasLayers{},sceneInMask{};
    layers::UiCompositor compositor;
    PlateMotion plates;
    WorldGuides guides;
    ComPtr<ID3D11ComputeShader> guideShader;
    ComPtr<ID3D11ComputeShader> plateShader;
    bool canSmoothPlates()const{
#ifdef SODIUM_DLSSG
        return useNv&&(nvFlags&1)&&PlateMotion::supports(color.format);
#else
        return false;
#endif
    }
    bool measuredHdr()const{return unified&&color.format==DXGI_FORMAT_R10G10B10A2_UNORM;}
    DXGI_FORMAT uiFormat()const{
#ifdef SODIUM_DLSSG
        return color.uiFormat(unified,useNv&&(nvFlags&1));
#else
        return color.uiFormat(unified,false);
#endif
    }
    layers::Protection protection;
    layers::UiHealth health;
    layers::CandidateCheck reference;
    UINT midpointCooldown{};
    bool candidatePending{},candidateUsed{},previousCandidate{},drawCandidate{},previousDraw{};
    bool referenceChanged()const{return candidateUsed!=previousCandidate||(candidateUsed&&drawCandidate!=previousDraw);}
    std::atomic<UINT64> sampleStats{},uiFailure{};
    void sampleCoverage(bool paired,bool native){
        auto& coverage=compositor.coverage;
        auto& list=coverage.lists[paired][compositor.slotIndex(input)];
        if(!list)return;
        if(coverage.paired!=paired||referenceChanged()){
            coverage.due=coverage.next=0;health={};reference.stable=0;
            previousCandidate=candidateUsed;
            previousDraw=drawCandidate;
        }
        if(coverage.due){
            if(frame<coverage.due)return;
            D3D11_MAPPED_SUBRESOURCE m{};
            if(FAILED(ctx->Map(coverage.read.Get(),0,D3D11_MAP_READ,D3D11_MAP_FLAG_DO_NOT_WAIT,&m)))return;
            const auto stats=*static_cast<const layers::UiStats*>(m.pData);
            ctx->Unmap(coverage.read.Get(),0);
            if(candidateUsed)reference.observe(stats);
            else if(paired)uiDiffTick(stats.changed/2304.f);
            else filterTick(stats.changed);
            const bool wasUnsafe=health.unsafe;
            health.observe(stats,coverage.native);
            if(!unified&&health.unsafe&&protection.active){
                midpointCooldown=120;
                uiState=health.periodic?21:20;
            }
            const auto packed=(UINT64(1)<<63)|UINT64(stats.changed)|(UINT64(stats.invalid)<<16)|(UINT64(stats.mismatch)<<32)|(UINT64(stats.faint)<<48);
            sampleStats=packed;
            if(!wasUnsafe&&health.unsafe&&protection.active)uiFailure=packed;
            // A pending one-second deadline must not delay the first recheck.
            if(!health.intervalMs()||(!wasUnsafe&&health.unsafe))coverage.next=0;
            coverage.due=0;
        }
        const auto now=GetTickCount64();
        if(now>=coverage.next){
            ctx->ExecuteCommandList(list.Get(),TRUE);
            // Without effect callbacks a filter drawn after the game frame still floods the mask.
            coverage.native=native&&(paired||acrylicEdges);coverage.paired=paired;
            coverage.next=now+(candidateUsed&&!reference.ready()?0:health.intervalMs());coverage.due=frame+3;
        }
    }
    // RenoDX HDR10 keeps the picture in a private FP16 copy and writes the back
    // buffer from its own Present callback. It drops every copy of the back buffer
    // made through ReShade's context, without an error, so our input stayed black
    // (#19). Read the finished image past ReShade, and the scene from its copy.
    enum class Redirect{unknown,no,yes} redirect=Redirect::no;
    ComPtr<ID3D11DeviceContext> raw;
    ComPtr<ID3D11Texture2D> redirectRead;
    HiddenScene hidden;
    bool finalOnly()const{return redirect!=Redirect::no;}
    void resolveHidden(){
        const bool wanted=hidden.taken;
        D3D11_TEXTURE2D_DESC d{};input[0].image->GetDesc(&d);
        if(hidden.resolve(raw.Get(),d,sceneDestination(),compositor.maskFx.gameEnd.Get())||!wanted)return;
        // Not RenoDX's state after all. Use the finished image for this frame.
        hidden.nextFrame();
        gotScene=uiEnded=sceneInMask=false;
        layers::current.partial=true;
    }
    // Render thread, while the producer owns input[0]. Never waits for the GPU.
    void checkRedirect(ID3D11Texture2D* back){
        if(redirect!=Redirect::unknown)return;
        const UINT bytes=4*(color.format==DXGI_FORMAT_R16G16B16A16_FLOAT?8:4);
        const D3D11_BOX box{0,0,0,4,1,1};
        if(!redirectRead){
            D3D11_TEXTURE2D_DESC d{};
            d.Width=8;d.Height=d.MipLevels=d.ArraySize=d.SampleDesc.Count=1;d.Format=color.format;
            d.Usage=D3D11_USAGE_STAGING;d.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
            if(FAILED(a->CreateTexture2D(&d,nullptr,&redirectRead))){redirect=Redirect::no;return;}
            BYTE mark[32];
            for(UINT i=0;i<sizeof(mark);i++)mark[i]=BYTE(0x31+i);
            auto image=input[0].image.Get();
            raw->UpdateSubresource(image,0,&box,mark,bytes,0);
            ctx->CopyResource(image,back);
            raw->CopySubresourceRegion(redirectRead.Get(),0,0,0,0,image,0,&box);
            raw->CopySubresourceRegion(redirectRead.Get(),0,4,0,0,back,0,&box);
            return;
        }
        D3D11_MAPPED_SUBRESOURCE map{};
        const auto hr=raw->Map(redirectRead.Get(),0,D3D11_MAP_READ,D3D11_MAP_FLAG_DO_NOT_WAIT,&map);
        if(hr==DXGI_ERROR_WAS_STILL_DRAWING)return;
        redirect=Redirect::no;
        if(SUCCEEDED(hr)){
            auto pixels=static_cast<const BYTE*>(map.pData);
            if(memcmp(pixels,pixels+bytes,bytes))redirect=Redirect::yes;
            raw->Unmap(redirectRead.Get(),0);
        }
        redirectRead.Reset();
    }
    bool beginLayers(IDXGISwapChain* sc,bool plain,bool protect){
        auto& maskFx=compositor.maskFx;
        const bool maskReady=compositor.maskReady;
        if(!hasLayers||!initialized||busy||(!plain&&!ready)||!sc||layers::current.source)return false;
        ComPtr<ID3D11Texture2D> back;
        if(FAILED(sc->GetBuffer(0,IID_PPV_ARGS(&back))))return false;
        D3D11_TEXTURE2D_DESC d{};back->GetDesc(&d);
        if(d.Width!=W||d.Height!=H||!color.matches(d))return false;
        auto& s=layers::current;
        s.id=layers::bufferId(back.Get(),true);
        if(!s.id)return false;
        checkRedirect(back.Get());
        s.context=ctx;s.source=sc;s.finalImage=input[0].image;
        if(finalOnly()){
            s.context=raw;
            s.partial=!plain&&!gotScene;
            if(redirect!=Redirect::yes)return true;
            hidden.confirm(raw.Get());
            s.owner=this;
            s.resolve=[](void* engine){static_cast<Engine*>(engine)->resolveHidden();};
            if(!plain&&gotScene&&maskReady){
                s.before=maskFx.before;s.after=maskFx.after;
                uiEnded=uiOpen&&uiAccepted&&!uiUnsafe&&hidden.takeEnd(raw.Get());
            }
            return true;
        }
        if(!plain&&protect&&!gotScene&&maskReady){
            // The game HUD is already visible. XeFG needs only the final image
            // in this case. Skip all three full-size layer copies for this frame.
            s.partial=true;
            if(protection.active||useIntel||useNv||requestDual)return true;
            // FSR can still protect overlays drawn after the game HUD.
            ctx->CopyResource(input[5].image.Get(),back.Get());
            gotScene=true;
        }
        if(!plain&&gotScene&&maskReady){
            s.before=maskFx.before;s.after=maskFx.after;
            // Native UI mask: the game has finished drawing. Later changes before Present are overlays.
            uiEnded=uiOpen&&uiAccepted&&!uiUnsafe;
            if(uiEnded)ctx->CopyResource(maskFx.gameEnd.Get(),back.Get());
        }
        return true;
    }
    UINT64 frame{},submitted{};
    steady_clock::time_point last{};
    bool ready{},reset=true;
    UINT rw{},rh{};
    float jx{},jy{},mx{},my{};
    HudResolve hud;
    std::atomic<DXGI_FORMAT> hudRequest{DXGI_FORMAT_UNKNOWN};
    ComPtr<ID3D11Texture2D> offscreen;
    bool resolved{};
    bool acrylicEdges{};
    bool wait(UINT64 value){
        if(!value || (unified?displayFence:fence)->GetCompletedValue()>=value)return true;
        auto start=GetTickCount64();
        while((unified?displayFence:fence)->GetCompletedValue()<value){
            if(GetTickCount64()-start>1500)return false;
            Sleep(1);
        }
        return true;
    }
    ~Engine(){
        for(auto h:{wake,completed,timer,recorded})if(h)CloseHandle(h);
    }
    void cleanup(){
        closeEvents();
        std::lock_guard lock(latencyLifetime);
        initialized=false;
        if(model){
            ffxConfigureDescFrameGeneration stop{};
            stop.header.type=FFX_API_CONFIGURE_DESC_TYPE_FRAMEGENERATION;
            stop.swapChain=chain.Get(); f.Configure(&model,&stop.header);
            f.DestroyContext(&model,nullptr);
        }
#ifdef SODIUM_DLSSG
        if(nv&&chain){
            // The driver retains the D3D11 NGX logging callback. Only retire
            // the per-output resources, never unload the process SDK here.
            if(nv->retire(chain.GetAddressOf(),queue.Get())){
                // A timed-out GPU can still own the shared textures and proxy.
                // Pin this failed session until process exit, never recycle it.
                quarantine=true;
                return;
            }
        }
#endif
        chain.Reset();
        if(useIntel)intel.close();
        if(swap)f.DestroyContext(&swap,nullptr);
        if(antiReady){al2::Update(&anti,false,0);al2::DeInitialize(&anti);}
        if(window&&!unified)DestroyWindow(window);
        if(lib)FreeLibrary(lib);
    }
    int init(ID3D11Device* dev,const wchar_t* path,UINT width,UINT height){
#ifdef FPCN_COMBO_TEST
        auto startTime=steady_clock::now();
#endif
        if(int rc=fgsize::validate(width,height,unified))return rc;
        W=width;H=height;a=dev;
        ComPtr<ID3D11DeviceContext> immediate;
        a->GetImmediateContext(&immediate);
        STEP(5001,immediate.As(&ctx));
        // Only wide back buffers can hide a private copy of another format.
        if(SUCCEEDED(immediate->QueryInterface(unwrapped,reinterpret_cast<void**>(raw.ReleaseAndGetAddressOf())))&&raw){
            if(color.wide())redirect=Redirect::unknown;
        }else raw=immediate;
        if(hasLayers){
            restLoaded=GetModuleHandleW(L"ReshadeEffectShaderToggler.addon64")||
                       GetModuleHandleW(L"ReshadeEffectShaderToggler.addon")||
                       GetModuleHandleW(L"REST.addon64")||GetModuleHandleW(L"REST.addon");
            // ReShade's IID_UnwrappedObject (com_utils.hpp). Its draw events
            // expose the real D3D11 context even when the game owns a proxy.
            if(FAILED(immediate->QueryInterface(unwrapped,reinterpret_cast<void**>(gameContext.GetAddressOf())))){
                gameContext=immediate;
                contextTag=layers::tagContext(immediate.Get());
            }
        }
        STEP(5002,a->CreateDeferredContext(0,&deferred));
        ComPtr<IDXGIDevice> dxDevice;STEP(5003,a.As(&dxDevice));
        ComPtr<IDXGIAdapter> adapter;STEP(5004,dxDevice->GetAdapter(&adapter));
        const int slotCount=unified?(retainHistory()?3:2):1;
        UINT64 remaining;
        if(int rc=fgsize::preflight(a.Get(),adapter.Get(),W,H,color.format,uiFormat(),slotCount,hasLayers,remaining))return rc;
        ComPtr<IDXGIFactory4> fac;STEP(5005,CreateDXGIFactory1(IID_PPV_ARGS(&fac)));
        DXGI_ADAPTER_DESC gpu{};
        amdAdapter=SUCCEEDED(adapter->GetDesc(&gpu))&&gpu.VendorId==0x1002;
#ifdef SODIUM_DLSSG
        if(useNv){
            if(gpu.VendorId!=0x10de)return -3104;
            UINT detail{};
            auto start=GetTickCount64();
            int rc=nv->open(path,gpu.AdapterLuid,nvFlags,nvFlow,b.GetAddressOf(),&detail);
            nvInitMs=UINT(GetTickCount64()-start);
            if(rc){error=detail;return rc;}
            if(stopping||nvCancelled())return -3119;
            nvModel=detail==1;
            nvReused=b!=nullptr;
        }
#endif
        const bool reusedDevice=b!=nullptr;
        if(!b)STEP(5006,createOutputDevice(adapter.Get(),b.GetAddressOf()));
        {
            // D3D12CreateDevice on older Windows may return a ReShade proxy.
            // A proxy queue makes ReShade attach another effect runtime even
            // to the hidden FSR chain. Use the original device consistently
            // for all queues, resources and SDKs, leaving the game D3D11 path alone.
            ComPtr<IUnknown> original;
            if(SUCCEEDED(b->QueryInterface(unwrapped,reinterpret_cast<void**>(original.GetAddressOf())))&&original){
                // An older resident Streamline host may already be bound to a
                // proxy. It cannot switch identities without a game restart.
                if(reusedDevice)return -3118;
                ComPtr<ID3D12Device> native;
                STEP(5007,original.As(&native));
                outputProxy=std::move(b);
                b=std::move(native);
            }
        }
#ifdef FPCN_COMBO_TEST
        printf(" device %.1f",duration<double,std::milli>(steady_clock::now()-startTime).count());
#endif
        if(!unified){
            // An overlay can intercept Present without proxying either device.
            // All original-window pairs need a bounded recording handshake.
            recorded=CreateEventW(nullptr,FALSE,FALSE,nullptr);
            if(!recorded){error=GetLastError();return -5008;}
        }
        D3D12_COMMAND_QUEUE_DESC qd{};
        STEP(5009,b->CreateCommandQueue(&qd,IID_PPV_ARGS(&queue)));
        const DXGI_FORMAT formats[]={color.format,DXGI_FORMAT_R32_FLOAT,DXGI_FORMAT_R16G16_FLOAT,uiFormat(),color.format,color.format};
        auto prepareInputs=[&]() -> int {
            Surface* sets[]={input,work,historySlot};
            STEP(5010,b->CreateFence(0,D3D12_FENCE_FLAG_SHARED,IID_PPV_ARGS(&fence)));
            ComPtr<ID3D11Device5> device5;STEP(5011,a.As(&device5));
            HANDLE handle{};
            STEP(5012,b->CreateSharedHandle(fence.Get(),nullptr,GENERIC_ALL,nullptr,&handle));
            auto opened=device5->OpenSharedFence(handle,IID_PPV_ARGS(&sharedFence)); CloseHandle(handle);STEP(5013,opened);
            STEP(5014,b->CreateFence(0,unified?D3D12_FENCE_FLAG_NONE:D3D12_FENCE_FLAG_SHARED,IID_PPV_ARGS(&displayFence)));
            if(!unified){
            STEP(5015,b->CreateSharedHandle(displayFence.Get(),nullptr,GENERIC_ALL,nullptr,&handle));
            opened=device5->OpenSharedFence(handle,IID_PPV_ARGS(&displayGate)); CloseHandle(handle);STEP(5016,opened);
            }
            for(auto& alloc:allocators)STEP(5017,b->CreateCommandAllocator(qd.Type,IID_PPV_ARGS(&alloc)));
            STEP(5018,b->CreateCommandList(0,qd.Type,allocators[0].Get(),nullptr,IID_PPV_ARGS(&cmd)));
            STEP(5019,cmd->Close());
            for(int slot=0;slot<slotCount;slot++)for(int i=0;i<6;i++){
                if(unified&&i==4)continue;
                auto& v=sets[slot][i];
                D3D11_TEXTURE2D_DESC td{};td.Width=W;td.Height=H;td.MipLevels=td.ArraySize=td.SampleDesc.Count=1;
                td.Format=formats[i];td.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_UNORDERED_ACCESS;
                td.MiscFlags=D3D11_RESOURCE_MISC_SHARED_NTHANDLE|D3D11_RESOURCE_MISC_SHARED;
                STEP(5020,a->CreateTexture2D(&td,nullptr,&v.image));
                STEP(5021,a->CreateUnorderedAccessView(v.image.Get(),nullptr,&v.uav));
                ComPtr<IDXGIResource1> dx;STEP(5022,v.image.As(&dx));HANDLE share{};
                STEP(5023,dx->CreateSharedHandle(nullptr,DXGI_SHARED_RESOURCE_READ|DXGI_SHARED_RESOURCE_WRITE,nullptr,&share));
                auto result=b->OpenSharedHandle(share,IID_PPV_ARGS(&v.shared));CloseHandle(share);STEP(5024,result);
            }
            D3D11_TEXTURE2D_DESC td{};input[1].image->GetDesc(&td);
            td.MiscFlags=0;td.Format=DXGI_FORMAT_R24G8_TYPELESS;td.BindFlags=D3D11_BIND_SHADER_RESOURCE;
            STEP(5025,a->CreateTexture2D(&td,nullptr,&depth));
            D3D11_SHADER_RESOURCE_VIEW_DESC srv{};
            srv.Format=DXGI_FORMAT_R24_UNORM_X8_TYPELESS;srv.ViewDimension=D3D11_SRV_DIMENSION_TEXTURE2D;srv.Texture2D.MipLevels=1;
            STEP(5026,a->CreateShaderResourceView(depth.Get(),&srv,&view));
            hud.compile(a.Get(),color.wide());
            const char shader[]=R"(Texture2D<float> src : register(t0);
                RWTexture2D<float> dst : register(u0);
                [numthreads(8,8,1)] void main(uint3 p:SV_DispatchThreadID){dst[p.xy]=src.Load(int3(p.xy,0));})";
            ComPtr<ID3DBlob> code;
            STEP(5027,D3DCompile(shader,sizeof(shader)-1,nullptr,nullptr,nullptr,"main","cs_5_0",0,0,&code,nullptr));
            STEP(5028,a->CreateComputeShader(code->GetBufferPointer(),code->GetBufferSize(),nullptr,&cs));
            // Pre-record once on the worker. Never retain client textures across frames.
            for(int slot=0;slot<slotCount;slot++){
                auto recordDepth=[&](auto& list,UINT gx,UINT gy){
                    deferred->CSSetShader(cs.Get(),nullptr,0);
                    deferred->CSSetShaderResources(0,1,view.GetAddressOf());
                    deferred->CSSetUnorderedAccessViews(0,1,sets[slot][1].uav.GetAddressOf(),nullptr);
                    deferred->Dispatch(gx,gy,1);
                    return deferred->FinishCommandList(FALSE,list.GetAddressOf());
                };
                STEP(5029,recordDepth(slot==2?historyConvert:slot?workConvert:convert,(W+7)/8,(H+7)/8));
                if(useNv&&UINT64(W)*H>=6000000)
                    STEP(5030,recordDepth(slot==2?historyQualityConvert:slot?workQualityConvert:qualityConvert,qualityGroups(W),qualityGroups(H)));
            }
            if(canSmoothPlates())plateShader=PlateMotion::compile(a.Get());
            if(canSmoothPlates()&&!color.wide())guideShader=WorldGuides::compile(a.Get());
            return compositor.init(a.Get(),deferred.Get(),input,work,W,H,unified,hasLayers,error,slotCount==3?historySlot:nullptr,color.pqBlend);
        };
        int inputResult=0;
        // RAII joins on every early return, before device/context teardown.
        std::jthread inputs;
        if(unified){
            inputs=std::jthread([&]{
                try{inputResult=prepareInputs();}catch(...){inputResult=-5031;}
            });
        }else if(int rc=prepareInputs())return rc;
#ifdef SODIUM_DLSSG
        if(useNv){
            if(nvCancelled()||stopping)return -3119;
            UINT detail{};
            using KeepOwner=void(*)(ID3D12Device*,ID3D12Device*);
            KeepOwner keepOwner=nullptr;
            HMODULE host{};
            if(GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS|GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                    reinterpret_cast<LPCWSTR>(nv),&host)){
                nvEnableAt=reinterpret_cast<EnableAt>(GetProcAddress(host,"sodiumStreamlineEnableAtV1"));
                if(outputProxy)
                    keepOwner=reinterpret_cast<KeepOwner>(GetProcAddress(host,"sodiumStreamlineKeepOwnerV1"));
            }
            if(outputProxy){
                if(!keepOwner)return -3118;
            }
            auto start=GetTickCount64();
            int rc=nv->create(b.Get(),queue.Get(),fac.Get(),window,W,H,color.format,chain.GetAddressOf(),&nvOpening,&detail);
            if(keepOwner)keepOwner(b.Get(),outputProxy.Get());
            nvBindMs=UINT(GetTickCount64()-start);
            if(rc)error=detail;
            if(inputs.joinable())inputs.join();
            return rc?rc:inputResult?inputResult:color.configure(chain.Get(),W,H,error);
        }
#endif
        if(useIntel){
#ifndef FPCN_COMBO_TEST
            if(!amdAdapter&&intel.requested>2){if(inputs.joinable())inputs.join();return -2112;}
#endif
            int rc=intel.init(path,b.Get(),queue.Get(),fac.Get(),window,W,H,chain,color.format,remaining);
            if(inputs.joinable())inputs.join();
            return rc?rc:inputResult?inputResult:color.configure(chain.Get(),W,H,error);
        }
        lib=LoadLibraryExW(path,nullptr,LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);
        if(!lib){error=GetLastError();return -5032;}
        ffxLoadFunctions(&f,lib);
        if(!f.CreateContext||!f.Dispatch||!f.Configure||!f.DestroyContext)return -5033;
#ifdef FPCN_COMBO_TEST
        printf(" dll %.1f",duration<double,std::milli>(steady_clock::now()-startTime).count());
#endif
    if(!unified)window=CreateWindowExW(WS_EX_NOACTIVATE,L"STATIC",L"FPCN DX12",WS_POPUP,0,0,W,H,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);
    if(!window)return -5034;
    DXGI_SWAP_CHAIN_DESC1 sc{};sc.Width=W;sc.Height=H;sc.Format=formats[0];sc.SampleDesc.Count=1;
    sc.BufferCount=3;sc.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;sc.SwapEffect=DXGI_SWAP_EFFECT_FLIP_DISCARD;sc.Flags=DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING;
    ffxCreateContextDescFrameGenerationSwapChainVersionDX12 sv{};
    sv.header.type=FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_VERSION_DX12;sv.version=FFX_FRAMEGENERATION_SWAPCHAIN_DX12_VERSION;
    ffxCreateContextDescFrameGenerationSwapChainForHwndDX12 sd{};
    sd.header={FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_FOR_HWND_DX12,&sv.header};
    sd.swapchain=chain.GetAddressOf();sd.hwnd=window;sd.desc=&sc;sd.dxgiFactory=fac.Get();sd.gameQueue=queue.Get();
    STEP(5035,f.CreateContext(&swap,&sd.header,nullptr));
    if(unified)if(int rc=color.configure(chain.Get(),W,H,error))return rc;
#ifdef FPCN_COMBO_TEST
        printf(" swap %.1f",duration<double,std::milli>(steady_clock::now()-startTime).count());
#endif
    ffxCreateBackendDX12Desc device{};device.header.type=FFX_API_CREATE_CONTEXT_DESC_TYPE_BACKEND_DX12;device.device=b.Get();
    ffxCreateContextDescFrameGenerationVersion ver{};ver.header={FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATION_VERSION,&device.header};ver.version=FFX_FRAMEGENERATION_VERSION;
    ffxCreateContextDescFrameGeneration settings{};settings.header={FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATION,&ver.header};settings.displaySize=settings.maxRenderSize={W,H};settings.backBufferFormat=ffxApiGetSurfaceFormatDX12(formats[0]);
    settings.flags=FFX_FRAMEGENERATION_ENABLE_DEPTH_INVERTED;
    if(color.hdr())settings.flags|=FFX_FRAMEGENERATION_ENABLE_HIGH_DYNAMIC_RANGE;
    STEP(5036,f.CreateContext(&model,&settings.header,nullptr));
    if(inputs.joinable())inputs.join();
    if(inputResult)return inputResult;
#ifdef FPCN_COMBO_TEST
        printf(" ready %.1f ms\n",duration<double,std::milli>(steady_clock::now()-startTime).count());
#endif

        return 0;
    }
    int capture(ID3D11Texture2D* z,ID3D11Texture2D* v,UINT w,UINT h,float x,float y,float sx,float sy,bool cut){
        guides.reset();
        if(int rc=fault.load())return rc;
        if(!initialized)return 1;
        if(busy){++busyInputs;skipped=true;return 2;}
        if(int rc=fault.load())return rc;
        closeEvents();
        reset=skipped;skipped=false;
        D3D11_TEXTURE2D_DESC zd{},vd{};
        z->GetDesc(&zd);v->GetDesc(&vd);
        error=(zd.Format<<16)|vd.Format;
        if((zd.Format!=DXGI_FORMAT_R24G8_TYPELESS && zd.Format!=DXGI_FORMAT_D24_UNORM_S8_UINT)
            || vd.Format!=DXGI_FORMAT_R16G16_FLOAT)return -5101;
        for(auto& d:{zd,vd})
            if(d.Width<w||d.Height<h||d.SampleDesc.Count!=1||d.ArraySize!=1||d.MipLevels!=1)return -5102;
        if(!w||!h||w>W||h>H)return -5103;
        ComPtr<ID3D11Device> device;v->GetDevice(&device);
        if(device.Get()!=a.Get())return -5104;
        if(useIntel){queuedMarker=0;queuedBegin={};}
        // Only IDs accepted by XeLL may reach TagFrameConstants / SetPresentId.
        // A lost framework callback costs one input, not the rest of the session.
        if(useIntel&&(!openMarker||intel.markerError)){ready=false;skipped=true;return 2;}
        if(useIntel&&openMarker){
            std::unique_lock lock(latencyLifetime,std::try_to_lock);
            if(!lock||!initialized||fault||stopping){skipped=true;return 1;}
            intel.mark(openMarker,XELL_SIMULATION_END);
            intel.mark(openMarker,XELL_RENDERSUBMIT_START);
            queuedMarker=openMarker;queuedBegin=beginTime;openMarker=0;
        }
        reset|=cut||rw!=w||rh!=h;rw=w;rh=h;jx=x;jy=y;mx=sx;my=sy;
        D3D11_BOX area{0,0,0,w,h,1};
        if(zd.Width==W&&zd.Height==H)ctx->CopyResource(depth.Get(),z);
        else ctx->CopySubresourceRegion(depth.Get(),0,0,0,0,z,0,zd.Width==w&&zd.Height==h?nullptr:&area);
        // The tagged motion-vector extent is rw x rh. Leave padding untouched.
        if(vd.Width==W&&vd.Height==H&&(!useNv||(w==W&&h==H)))ctx->CopyResource(input[2].image.Get(),v);
        else ctx->CopySubresourceRegion(input[2].image.Get(),0,0,0,0,v,0,&area);
        // Streamline tags depth with the actual render extent. Larger custom
        // scales and full-resolution DLAA use the original command list.
        const bool compactDepth=qualityConvert&&w<=qualityGroups(W)*8&&h<=qualityGroups(H)*8;
        ctx->ExecuteCommandList(compactDepth?qualityConvert.Get():convert.Get(),TRUE);
        if(candidateUsed){
            previousCandidate=true;
        }else if(previousCandidate){
            previousCandidate=false;reference.stable=0;compositor.coverage.due=0;
        }
        if(reference.cooldown)--reference.cooldown;
        candidatePending=candidateUsed=drawCandidate=gotScene=sceneInMask=false;sceneSource=nullptr;acrylicEdges=false;
        // Freeze the decision before any HUD callbacks or resource copies.
        const int choice=g_fsrUi.load();
        const int mode=g_uiMode.load();
        if(mode!=frameMode||choice!=fsrChoice||cut){
            frameMode=mode;
            compositor.coverage.due=compositor.coverage.next=0;
            health={};reference={};sampleStats=0;midpointCooldown=0;
            uiEscalated=uiFallback=false;
            uiHigh=uiLow=uiGood=uiBad=filterHigh=0;
        }
        if(fsrChoice!=choice){dualFailed=false;fsrChoice=choice;}
        requestDual=unified&&!useNv&&!useIntel&&!dualFailed&&
            (choice==1||(choice==0&&!hasLayers&&mode==0));
        uiOpen=uiEnded=uiBgTaken=uiUnsafe=resolved=false;offscreen.Reset();
        hidden.nextFrame();
        uiAccepted=uiRejected=effectsDepth=0;
        ready=true;return 0;
    }
    ID3D11Texture2D* sceneSource{}; // only used for identity checks
    int finishHud(IDXGISwapChain* sc){
        closeEvents();
        if(hidden.waiting()&&!hidden.taken){
            // The draw that brings the game's picture to RenoDX was not seen.
            hidden.nextFrame();
            gotScene=sceneInMask=false;
            return -12;
        }
        hidden.closeGame();
        if(!offscreen)return gotScene?1:0;
        auto src=std::move(offscreen);
        gotScene=false;
        ComPtr<ID3D11Texture2D> back;
        if(!ready||!sc||FAILED(sc->GetBuffer(0,IID_PPV_ARGS(&back))))return -3;
        D3D11_TEXTURE2D_DESC d{};back->GetDesc(&d);
        ComPtr<ID3D11Device> dev;back->GetDevice(&dev);
        if(d.Width!=W||d.Height!=H||!color.matches(d)||dev.Get()!=a.Get())return -4;
        ctx->CopyResource(hud.post.Get(),src.Get());
        // Unified output has not yet captured the final Dalamud/ReShade image.
        ctx->CopyResource(unified?input[0].image.Get():hud.standalone.Get(),back.Get());
        ctx->ExecuteCommandList(hud.lists[hud.slotIndex(input)].Get(),TRUE);
        resolved=gotScene=true;
        return 1;
    }
    // ---- Native UI mask ----
    // From the pre-HUD snapshot until Present, every alpha-blended triangle draw onto a full-size
    // target is replayed into a transmittance target (cleared to 1): R = prod(1 - alpha).
    // T==1 means no UI touched the pixel, whatever full-screen passes (ReShade, AcrylicXIV, the
    // brightness curve) did to its colour. Opaque full-screen passes are not UI.
    ComPtr<ID3D11Texture2D> uiT;
    ComPtr<ID3D11RenderTargetView> uiRtv;
    ComPtr<ID3D11ShaderResourceView> uiSrv;
    ComPtr<ID3D11BlendState> uiBlend;
    // Replay runs before the real draw. Keep its visibility tests, but never
    // consume a stencil value or write depth on behalf of the game. Only cache
    // immutable states, never the game's DSV or a per-draw stencil reference.
    struct MaskDepthState {
        ComPtr<ID3D11DepthStencilState> source,test;
    } uiDepthStates[8];
    UINT uiDepthNext{};
    ID3D11DepthStencilState* maskDepthState(ID3D11DepthStencilState* source){
        for(auto& entry:uiDepthStates)
            if(entry.test&&entry.source.Get()==source)return entry.test.Get();
        // A null state with a DSV still enables LESS and depth writes.
        CD3D11_DEPTH_STENCIL_DESC d(D3D11_DEFAULT);
        if(source)source->GetDesc(&d);
        ComPtr<ID3D11DepthStencilState> test;
        if((d.DepthEnable&&d.DepthWriteMask!=D3D11_DEPTH_WRITE_MASK_ZERO)||
           (d.StencilEnable&&d.StencilWriteMask)){
            d.DepthWriteMask=D3D11_DEPTH_WRITE_MASK_ZERO;
            d.StencilWriteMask=0;
            if(FAILED(a->CreateDepthStencilState(&d,&test)))return nullptr;
        }else test=source;
        auto& entry=uiDepthStates[uiDepthNext++%_countof(uiDepthStates)];
        entry.source=source;
        entry.test=std::move(test);
        return entry.test.Get();
    }
    bool uiOpen{},uiUnsafe{};
    UINT uiUavSlots{};
    bool uiFailed{},uiEnded{},uiBgTaken{};
    std::atomic<int> replayReady{};
    void prepareReplay(){
        if(!compositor.maskReady||replayReady.load()!=0)return;
        if(uiCreate()&&compositor.maskFx.prepareReplay(a.Get(),compositor.maskParams.Get(),uiSrv.Get()))replayReady=1;
        else{
            uiRtv.Reset();uiSrv.Reset();uiT.Reset();uiBlend.Reset();
            replayReady=-1;
        }
    }
    ID3D11RenderTargetView* uiLastRtv{};bool uiLastFull{};
    UINT uiAccepted{},uiRejected{},uiBgCopies{};bool uiBgStale{};
    bool uiCreate(){
        if(uiRtv)return true;
        if(uiFailed)return false;
        uiFailed=true;
        uiUavSlots=a->GetFeatureLevel()>=D3D_FEATURE_LEVEL_11_1?D3D11_1_UAV_SLOT_COUNT:D3D11_PS_CS_UAV_REGISTER_COUNT;
        D3D11_TEXTURE2D_DESC td{};td.Width=W;td.Height=H;td.MipLevels=td.ArraySize=td.SampleDesc.Count=1;
        td.Format=DXGI_FORMAT_R8_UNORM;td.BindFlags=D3D11_BIND_RENDER_TARGET|D3D11_BIND_SHADER_RESOURCE;
        if(FAILED(a->CreateTexture2D(&td,nullptr,&uiT))||FAILED(a->CreateRenderTargetView(uiT.Get(),nullptr,&uiRtv))||
           FAILED(a->CreateShaderResourceView(uiT.Get(),nullptr,&uiSrv))){uiRtv.Reset();uiSrv.Reset();return false;}
        D3D11_BLEND_DESC bd{};auto& r=bd.RenderTarget[0];
        r.BlendEnable=TRUE;r.SrcBlend=r.SrcBlendAlpha=D3D11_BLEND_ZERO;r.DestBlend=r.DestBlendAlpha=D3D11_BLEND_INV_SRC_ALPHA;
        r.BlendOp=r.BlendOpAlpha=D3D11_BLEND_OP_ADD;r.RenderTargetWriteMask=D3D11_COLOR_WRITE_ENABLE_RED;
        if(FAILED(a->CreateBlendState(&bd,&uiBlend))){uiRtv.Reset();uiSrv.Reset();return false;}
        uiFailed=false;
        return true;
    }
    void* runtime{};
    void* commands{};
    ComPtr<ID3D11DeviceContext> gameContext;
    UINT64 contextTag{};
    // AuroraShade is based on ReShade 6.3.3. Comparing its proxy with the real
    // context rejected every HUD draw (#13). Learn the real one from its tag.
    bool isGameContext(ID3D11DeviceContext* context){
        if(context==gameContext.Get())return true;
        if(!context||!contextTag||layers::contextId(context)!=contextTag)return false;
        gameContext=context;
        contextTag=0;
        return true;
    }
    bool overlayReplay{},restLoaded{};
    void* restCommands{}; // identity only, scoped to this pre-HUD capture
    DWORD renderThread{};
    std::atomic<bool> armed{};
    UINT drawBudget{};
    ID3D11Resource* probeColor{};
    ID3D11Resource* probeDepth{};
    bool drawSeen{};
    int frameMode=-1;
    void closeEvents(){
        if(!armed.load())return;
        std::lock_guard fx(fxLock);
        if(fxEngine==this){fxEngine=nullptr;g_uiPhase=0;}
        drawBudget=0;probeColor=probeDepth=nullptr;
        restCommands=nullptr;
        armed=false;
    }
    void uiBegin(){
        if(!hasLayers||!runtime)return;
        std::lock_guard fx(fxLock);
        if(drawBudget){drawBudget=0;g_uiPhase=0;}
        renderThread=GetCurrentThreadId();
        fxEngine=this;armed=true;
        if(requestDual||(!commands&&!overlayReplay))return;
        drawSeen=false;
        if(uiOpen||!uiWanted()||replayReady.load()!=1)return;
        uiOpen=true;uiLastRtv=nullptr;uiBgTaken=uiBgStale=false;uiBgCopies=0;
        g_uiPhase=renderThread;
    }
    static bool uiBlendCounts(const D3D11_RENDER_TARGET_BLEND_DESC& b){
        if(!b.BlendEnable||!(b.RenderTargetWriteMask&7)||b.BlendOp!=D3D11_BLEND_OP_ADD)return false;
        const bool src=b.SrcBlend==D3D11_BLEND_SRC_ALPHA||b.SrcBlend==D3D11_BLEND_ONE;
        return src&&b.DestBlend==D3D11_BLEND_INV_SRC_ALPHA;
    }
    int probeDraw(ID3D11Texture2D* color,ID3D11Texture2D* depth){
        if(!color){
            closeEvents();
            return drawCandidate&&!gotScene?differenceScene(nullptr):0;
        }
        if(!depth||!ready||gotScene||finalOnly()||!hasLayers||!runtime||!commands||!compositor.maskReady||
           !protection.active||frameMode!=0||reference.cooldown||!compositor.coverage.read)return 0;
        D3D11_TEXTURE2D_DESC desc{};color->GetDesc(&desc);
        if(desc.Width!=W||desc.Height!=H||!this->color.matches(desc))return 0;
        ComPtr<ID3D11Device> owner;color->GetDevice(&owner);
        if(owner!=a)return 0;
        std::lock_guard fx(fxLock);
        probeColor=color;probeDepth=depth;drawBudget=16;
        renderThread=GetCurrentThreadId();fxEngine=this;armed=true;g_uiPhase=renderThread;
        return 1;
    }
    void observeDraw(ID3D11DeviceContext* context){
        if(!--drawBudget)g_uiPhase=0;
        ComPtr<ID3D11BlendState> blend;
        context->OMGetBlendState(&blend,nullptr,nullptr);
        if(!blend)return;
        D3D11_BLEND_DESC desc{};blend->GetDesc(&desc);
        if(desc.AlphaToCoverageEnable||!uiBlendCounts(desc.RenderTarget[0])||(desc.RenderTarget[0].RenderTargetWriteMask&7)!=7)return;
        D3D11_PRIMITIVE_TOPOLOGY topology{};context->IAGetPrimitiveTopology(&topology);
        if(topology!=D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST&&topology!=D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP)return;
        UINT count=1;D3D11_VIEWPORT viewport{};context->RSGetViewports(&count,&viewport);
        if(count!=1||viewport.TopLeftX!=0||viewport.TopLeftY!=0||viewport.Width!=W||viewport.Height!=H)return;
        ComPtr<ID3D11DepthStencilState> depthState;
        context->OMGetDepthStencilState(&depthState,nullptr);
        if(!depthState)return;
        D3D11_DEPTH_STENCIL_DESC depthDesc{};depthState->GetDesc(&depthDesc);
        if(depthDesc.DepthEnable&&depthDesc.DepthWriteMask!=D3D11_DEPTH_WRITE_MASK_ZERO)return;
        ID3D11RenderTargetView* targets[D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT]{};
        ComPtr<ID3D11DepthStencilView> depth;
        context->OMGetRenderTargets(D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT,targets,&depth);
        ComPtr<ID3D11RenderTargetView> color;color.Attach(targets[0]);
        bool multiple=false;
        for(UINT slot=1;slot<D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT;slot++)
            if(targets[slot]){targets[slot]->Release();multiple=true;}
        if(multiple||!color||!depth)return;
        ComPtr<ID3D11Resource> target,stencil;color->GetResource(&target);depth->GetResource(&stencil);
        if(target.Get()!=probeColor||stencil.Get()!=probeDepth)return;
        context->CopyResource(compositor.maskFx.scene.Get(),target.Get());
        candidatePending=drawCandidate=true;
        drawBudget=0;g_uiPhase=0;
    }
    bool replayHasSideEffects(ID3D11DeviceContext* context)const{
        ID3D11UnorderedAccessView* outputs[D3D11_1_UAV_SLOT_COUNT]{};
        context->OMGetRenderTargetsAndUnorderedAccessViews(0,nullptr,nullptr,1,uiUavSlots-1,outputs);
        bool bound=false;
        for(UINT slot=0;slot<uiUavSlots-1;++slot)if(outputs[slot]){outputs[slot]->Release();bound=true;}
        if(bound)return true;
        ID3D11Buffer* streams[D3D11_SO_BUFFER_SLOT_COUNT]{};
        context->SOGetTargets(D3D11_SO_BUFFER_SLOT_COUNT,streams);
        for(auto stream:streams)if(stream){stream->Release();bound=true;}
        return bound;
    }
    void uiDraw(ID3D11DeviceContext* c,int indexed,UINT count,UINT inst,UINT first,INT offset,UINT firstInst){
        if(!uiOpen||uiUnsafe||!count||!inst)return;
        if(!drawSeen){
            if(c->GetType()!=D3D11_DEVICE_CONTEXT_IMMEDIATE)return;
            drawSeen=true;
        }
        ID3D11RenderTargetView* rtv[D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT]{};ID3D11DepthStencilView* dsv{};
        c->OMGetRenderTargets(D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT,rtv,&dsv);
        auto release=[&]{for(auto v:rtv)if(v)v->Release();if(dsv)dsv->Release();};
        bool single=rtv[0]&&rtv[0]!=uiRtv.Get();
        for(int i=1;i<D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT;i++)if(rtv[i])single=false;
        if(!single){release();return;}
        if(rtv[0]!=uiLastRtv){
            uiLastRtv=rtv[0];uiLastFull=false;
            ComPtr<ID3D11Resource> r;rtv[0]->GetResource(&r);ComPtr<ID3D11Texture2D> tx;
            D3D11_RENDER_TARGET_VIEW_DESC vd{};rtv[0]->GetDesc(&vd);
            if(r&&SUCCEEDED(r.As(&tx))&&vd.ViewDimension==D3D11_RTV_DIMENSION_TEXTURE2D&&vd.Texture2D.MipSlice==0){
                D3D11_TEXTURE2D_DESC d{};tx->GetDesc(&d);
                uiLastFull=d.Width==W&&d.Height==H&&d.SampleDesc.Count==1;
            }
        }
        if(!uiLastFull){release();return;}
        ID3D11BlendState* bs{};FLOAT bf[4]{};UINT sm{};c->OMGetBlendState(&bs,bf,&sm);
        D3D11_BLEND_DESC bd{};if(bs)bs->GetDesc(&bd);
        D3D11_PRIMITIVE_TOPOLOGY topo{};c->IAGetPrimitiveTopology(&topo);
        const bool tri=topo==D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST||topo==D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP;
        if(!bs||bd.AlphaToCoverageEnable||!uiBlendCounts(bd.RenderTarget[0])||!tri){
            ++uiRejected;
            uiBgStale=true; // an opaque pass (AcrylicXIV blur) may have changed what the HUD is drawn over
            if(bs)bs->Release();
            release();return;
        }
        ComPtr<ID3D11DepthStencilState> gameDepth;
        ID3D11DepthStencilState* maskDepth=nullptr;
        UINT stencilRef{};
        if(dsv){
            c->OMGetDepthStencilState(&gameDepth,&stencilRef);
            maskDepth=maskDepthState(gameDepth.Get());
        }
        if((dsv&&!maskDepth)||replayHasSideEffects(c)){
            uiUnsafe=true;
            bs->Release();release();return;
        }
        if(!uiAccepted++){
            // Limited ReShade builds reject draw events. No draw, no mask clear.
            const FLOAT one[4]{1,1,1,1};
            c->ClearRenderTargetView(uiRtv.Get(),one);
        }
        auto& maskFx=compositor.maskFx;
        if((!uiBgCopies||uiBgStale)&&uiBgCopies<4&&maskFx.uiBg){
            // The target as the HUD finds it: whatever the HUD is blended over. Taken at the first HUD
            // draw and again after an opaque full-size pass: world-space draws (nameplates) can come
            // before the pass that blurs behind game windows. HUD already drawn then counts as opaque.
            ++uiBgCopies;uiBgStale=uiBgTaken=false;
            ComPtr<ID3D11Resource> r;rtv[0]->GetResource(&r);ComPtr<ID3D11Texture2D> tx;
            if(r&&SUCCEEDED(r.As(&tx))){
                D3D11_TEXTURE2D_DESC sd{},dd{};tx->GetDesc(&sd);maskFx.uiBg->GetDesc(&dd);
                if(sd.Format==dd.Format&&sd.Width==dd.Width&&sd.Height==dd.Height&&sd.MipLevels==1&&sd.ArraySize==1){
                    c->CopyResource(maskFx.uiBg.Get(),r.Get());uiBgTaken=true;
                }
            }
        }
        ID3D11RenderTargetView* mask=uiRtv.Get();
        // Without the original DSV, hidden nameplates mark the wall as HUD
        // and the interpolator moves its texture along with the unseen text.
        const bool changeDepth=maskDepth!=gameDepth.Get();
        if(changeDepth)c->OMSetDepthStencilState(maskDepth,stencilRef);
        c->OMSetRenderTargets(1,&mask,dsv);
        c->OMSetBlendState(uiBlend.Get(),nullptr,sm);
        if(indexed)c->DrawIndexedInstanced(count,inst,first,offset,firstInst);
        else c->DrawInstanced(count,inst,first,firstInst);
        c->OMSetRenderTargets(1,rtv,dsv);
        if(changeDepth)c->OMSetDepthStencilState(gameDepth.Get(),stencilRef);
        c->OMSetBlendState(bs,bf,sm);
        bs->Release();
        release();
    }
    // UI recognition per frame. g_uiMode: 0 auto, 1 always the native mask, 2 colour difference only.
    // Auto prefers colour difference. About once a second the share of the frame that differs
    // between the pre-HUD scene and the frame before effects is sampled: above 75% twice in a row
    // the difference cannot be all HUD (something redraws the scene under it, AcrylicXIV for one)
    // and auto moves to the native mask, where the hook and the replay only then start to cost.
    // Below 60% five times in a row it moves back. On the native mask, 3 frames in a row where it
    // cannot be trusted fall back to colour difference, 30 good frames return. uiState: 0 colour difference chosen, 1 native mask, 2 no ReShade layers,
    // 3 incomplete layer capture, 4 fallback: HUD draws not recognised, 5 fallback: mask resources failed.
    std::atomic<int> uiState{};
    int uiBad{},uiGood{},uiWhy{};bool uiFallback{};
    std::atomic<bool> uiEscalated{};int uiHigh{},uiLow{};
    void uiDiffTick(float cover){
        if(!uiEscalated){if(cover>.75f){if(++uiHigh>=2){uiEscalated=true;uiLow=0;}}else uiHigh=0;}
        else if(cover<.6f){if(++uiLow>=5){uiEscalated=false;uiHigh=0;}}else uiLow=0;
    }
    // Some ReShade builds (AuroraShade) draw their filter under the HUD without effect callbacks,
    // so the snapshot is never refreshed and every pixel counts as UI: generated frames stand
    // still (#13). Two such samples select the native mask. The difference cannot tell when the
    // filter goes away, so stay there until the session or the setting changes.
    int filterHigh{};
    void filterTick(UINT changed){
        if(uiEscalated||color.wide()||!layers::current.overlayOnly())return;
        if(changed<=2188)filterHigh=0;
        else if(++filterHigh>=2){uiEscalated=true;uiLow=0;health={};}
    }
    bool uiWanted()const{return frameMode==1||(frameMode==0&&uiEscalated.load());}
    bool uiChoose(bool snapshot){
        const int mode=frameMode;
        const UINT accepted=uiAccepted,rejected=uiRejected;uiAccepted=uiRejected=0;
        if(!uiWanted()){uiState=0;uiFallback=false;uiBad=uiGood=0;return false;}
        if(!compositor.maskReady){uiState=2;return false;}
        const int available=replayReady.load();
        if(available!=1){uiState=available<0?5:12;return false;}
        if(uiUnsafe){uiState=11;return false;}
        if(!snapshot){uiState=3;return false;}
        // A successful add-on registration does not imply draw-event support.
        // Never composite an empty (or stale) transmittance texture.
        if(!drawSeen){uiState=7;return false;}
        // A frame without any HUD draw is fine (hidden UI). Many full-size draws during the UI
        // phase and none of them recognised means the game draws its HUD some other way.
        const bool bad=!accepted&&rejected>=16;
        if(mode==1){uiState=accepted?1:4;return accepted!=0;}
        if(bad){uiGood=0;if(++uiBad>=3&&!uiFallback){uiFallback=true;uiWhy=4;}}
        else if(accepted){uiBad=0;if(uiFallback&&++uiGood>=30)uiFallback=false;}
        else{uiBad=uiGood=0;}
        if(!accepted){uiState=4;return false;}
        uiState=uiFallback?uiWhy:mode==0?6:1;
        return !uiFallback;
    }
    // Mid-frame ReShade groups (e.g. Lightwarden) may blend fullscreen
    // triangles into the scene. Do not replay those as game HUD draws.
    unsigned effectsDepth{};
    std::atomic<UINT64> effectCopies{};
    void clearRest(){
        if(!restCommands)return;
        restCommands=nullptr;
        if(!uiOpen&&!drawBudget&&!hidden.waiting())g_uiPhase=0;
    }
    void afterLateEffects(void* cmd,ID3D11View* view){
        clearRest();
        if(!sceneSource||!view||uiAccepted)return;
        ComPtr<ID3D11Resource> res;view->GetResource(&res);
        if(res.Get()!=sceneSource){
            // REST "Preserve target alpha channel" renders into a temporary
            // texture, then copies RGB back AFTER finish_effects. Wait for the
            // original draw to resume. Never retain the RTV or copy the temp.
            if(!restLoaded||!cmd||(commands&&commands!=cmd)||!res)return;
            ComPtr<ID3D11Texture2D> temp;
            if(FAILED(res.As(&temp)))return;
            D3D11_TEXTURE2D_DESC d{};temp->GetDesc(&d);
            if(d.Width!=W||d.Height!=H||d.ArraySize!=1||d.MipLevels!=1||d.SampleDesc.Count!=1)return;
            restCommands=cmd;
            g_uiPhase=renderThread;
            return;
        }
        if(hidden.waiting())hidden.takeGame(raw.Get(),sceneSource);
        else if(hidden.taken)hidden.takeScene(raw.Get());
        else ctx->CopyResource(offscreen?hud.pre.Get():sceneDestination(),res.Get());
        effectCopies.fetch_add(1,std::memory_order_relaxed);
    }
    void resumeRest(ID3D11DeviceContext* c){
        ComPtr<ID3D11RenderTargetView> view;
        c->OMGetRenderTargets(1,&view,nullptr);
        // A different target cancels the refresh. Do not let a later draw
        // absorb already rendered UI into the scene.
        afterLateEffects(nullptr,view.Get());
    }
    ID3D11Texture2D* sceneDestination()const{return sceneInMask?compositor.maskFx.scene.Get():input[5].image.Get();}
    int differenceScene(ID3D11Resource* source){
        if(!ready||gotScene||finalOnly()||!unified||!protection.active||frameMode!=0||reference.cooldown||!compositor.coverage.read)return 0;
        if(!source){
            if(!candidatePending)return 0;
            candidatePending=false;candidateUsed=gotScene=true;
            sceneInMask=compositor.maskReady;requestDual=false;
            return 1;
        }
        ComPtr<ID3D11Texture2D> texture;
        if(FAILED(source->QueryInterface(IID_PPV_ARGS(&texture))))return 0;
        D3D11_TEXTURE2D_DESC desc{};texture->GetDesc(&desc);
        if(desc.Width!=W||desc.Height!=H||!color.matches(desc))return 0;
        ComPtr<ID3D11Device> owner;texture->GetDevice(&owner);
        if(owner!=a)return 0;
        ctx->CopyResource(compositor.maskReady?compositor.maskFx.scene.Get():input[5].image.Get(),texture.Get());
        candidatePending=true;return 1;
    }
    int saveBound(IDXGISwapChain* chain,ID3D11Texture2D* expected){
        if(!ready||gotScene||!chain||!expected)return 0;
        ID3D11RenderTargetView* targets[D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT]{};
        ComPtr<ID3D11DepthStencilView> depthView;
        ctx->OMGetRenderTargets(D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT,targets,&depthView);
        ComPtr<ID3D11RenderTargetView> color;color.Attach(targets[0]);
        bool multiple=false;
        for(UINT slot=1;slot<D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT;++slot)
            if(targets[slot]){targets[slot]->Release();multiple=true;}
        if(multiple||!color||depthView)return 0;
        D3D11_RENDER_TARGET_VIEW_DESC view{};color->GetDesc(&view);
        if(view.ViewDimension!=D3D11_RTV_DIMENSION_TEXTURE2D||view.Texture2D.MipSlice)return 0;
        ComPtr<ID3D11Resource> actual;color->GetResource(&actual);
        if(actual.Get()!=expected)return 0;
        ComPtr<ID3D11Texture2D> back;
        if(FAILED(chain->GetBuffer(0,IID_PPV_ARGS(&back))))return -3;
        if(back.Get()==expected)return saveScene(chain);
        int result=saveOffscreen(expected);
        return result==1?2:result;
    }
    int saveOffscreen(ID3D11Texture2D* color){
        if(!ready)return -1;
        if(gotScene)return -2;
        if(!color)return -3;
        D3D11_TEXTURE2D_DESC d{};color->GetDesc(&d);
        if(d.Width!=W||d.Height!=H||d.ArraySize!=1||d.MipLevels!=1||d.SampleDesc.Count!=1)return -4;
        ComPtr<ID3D11Device> dev;color->GetDevice(&dev);
        if(dev.Get()!=a.Get())return -5;
        if(finalOnly()){
            if(!hasLayers||!runtime||redirect!=Redirect::yes||!hidden.takeGame(raw.Get(),color))return -12;
            sceneInMask=compositor.maskReady;
            sceneSource=color;
            gotScene=true;
            uiBegin();
            std::lock_guard fx(fxLock);
            g_uiPhase=renderThread;
            return 1;
        }
        DXGI_FORMAT fmt;
        switch(d.Format){
        case DXGI_FORMAT_R8G8B8A8_UNORM:
        case DXGI_FORMAT_R8G8B8A8_UNORM_SRGB:
        case DXGI_FORMAT_R8G8B8A8_TYPELESS:fmt=DXGI_FORMAT_R8G8B8A8_UNORM;break;
        case DXGI_FORMAT_B8G8R8A8_TYPELESS:
        case DXGI_FORMAT_B8G8R8A8_UNORM:
        case DXGI_FORMAT_B8G8R8A8_UNORM_SRGB:fmt=DXGI_FORMAT_B8G8R8A8_UNORM;break;
        case DXGI_FORMAT_R10G10B10A2_TYPELESS:
        case DXGI_FORMAT_R10G10B10A2_UNORM:fmt=DXGI_FORMAT_R10G10B10A2_UNORM;break;
        case DXGI_FORMAT_R16G16B16A16_TYPELESS:
        case DXGI_FORMAT_R16G16B16A16_FLOAT:fmt=DXGI_FORMAT_R16G16B16A16_FLOAT;break;
        default:return -8;
        }
        if(hudRequest.load()!=DXGI_FORMAT_UNKNOWN)return -11;
        if(!hud.shader)return -9;
        if(hud.format!=fmt){
            hudRequest=fmt;
            SetEvent(wake);
            return -11;
        }
        if(!hud.lists[0])return -9;
        sceneSource=color;
        offscreen=color;
        ctx->CopyResource(hud.pre.Get(),color);
        gotScene=true;
        uiBegin();
        return 1;
    }
    int saveScene(IDXGISwapChain* sc){
        if(!ready)return -1;
        if(gotScene)return -2;
        if(!sc)return -3;
        if(finalOnly()){
            if(!hasLayers||redirect!=Redirect::yes||!hidden.takeScene(raw.Get()))return -12;
            sceneInMask=compositor.maskReady;
            sceneSource=hidden.source.Get();
            gotScene=true;
            uiBegin();
            return 1;
        }
        ComPtr<ID3D11Texture2D> color;
        if(FAILED(sc->GetBuffer(0,IID_PPV_ARGS(&color))))return -3;
        D3D11_TEXTURE2D_DESC desc{};color->GetDesc(&desc);
        if(desc.Width!=W||desc.Height!=H||!this->color.matches(desc))return -4;
        ComPtr<ID3D11Device> dev;color->GetDevice(&dev);
        if(dev.Get()!=a.Get())return -5;
        sceneInMask=compositor.maskReady;
        ctx->CopyResource(sceneDestination(),color.Get());
        // At brightness 50 the scene and HUD are drawn straight onto the back buffer.
        sceneSource=color.Get();
        gotScene=true;
        uiBegin();
        return 1;
    }
    int present(IDXGISwapChain* sc,bool test){
        if(!ready){skipped=true;return 0;}
        ready=false;
        DXGI_SWAP_CHAIN_DESC desc{};STEP(5201,sc->GetDesc(&desc));
        if(!test && (GetForegroundWindow()!=desc.OutputWindow||IsIconic(desc.OutputWindow))){skipped=true;return 0;}
        if(color.wide()&&(display.stale(desc.OutputWindow,GetTickCount64())||color.sourceChanged(sc,GetTickCount64())))return fgcolor::changed;
        if(desc.SwapEffect!=DXGI_SWAP_EFFECT_DISCARD&&desc.SwapEffect!=DXGI_SWAP_EFFECT_FLIP_DISCARD)return fgcolor::invalidSurface;
        ComPtr<ID3D11Texture2D> back;
        STEP(5202,sc->GetBuffer(0,IID_PPV_ARGS(&back)));
        D3D11_TEXTURE2D_DESC bd{};back->GetDesc(&bd);
        error=bd.Format;
        if(bd.Width!=W||bd.Height!=H||!color.matches(bd))return fgcolor::changed;
        ComPtr<ID3D11Device> device;back->GetDevice(&device);if(device.Get()!=a.Get())return -5203;
        checkRedirect(back.Get());
        if(finalOnly()){
            pendingReal=false;skipped=reset=true;
            return redirect==Redirect::yes?fgcolor::hiddenImage:0;
        }
        if(midpointCooldown&&!--midpointCooldown){health={};uiState=0;}
        if(protection.passthrough(gotScene&&!midpointCooldown)){
            if(!midpointCooldown)uiState=gotScene?14:13;
            pendingReal=false;skipped=reset=true;return 1;
        }
        uiState=0;
        auto now=steady_clock::now();
        dt=duration<float,std::milli>(now-last).count();last=now;
        reset|=dt>100||isolated!=gotScene;
        isolated=gotScene;
        // Capture accepted this frame only after the worker finished recording.
        // The previously queued D3D11 fence wait protects reuse of both surfaces.
        const bool showReal=pendingReal&&!reset;
        pendingReal=false;
        std::swap(input[0],input[4]);
        ctx->CopyResource(input[0].image.Get(),back.Get());
        if(showReal){
            // Real N-1 first, then the game's normal Present displays midpoint N-1/2.
            // Do not resubmit the real image already shown during a reset.
            ctx->CopyResource(back.Get(),input[4].image.Get());
#ifdef FPCN_COMBO_TEST
            if(test)simulateUiPresent();
#endif
            auto hr=sc->Present(0,0);
            if(hr!=S_OK){
                ctx->CopyResource(back.Get(),input[0].image.Get());
                skipped=true;
                if(hr==DXGI_STATUS_OCCLUDED)return 0;
                STEP(5204,hr);
            }
        }
        ++frame;
        auto result=submit(back.Get());
        if(result<0){
            ctx->CopyResource(back.Get(),input[0].image.Get());
            return result;
        }
        return showReal?2:1;
    }
    int submit(ID3D11Texture2D* back){
        STEP(5205,ctx->Signal(sharedFence.Get(),frame*2-1));
        // A hooked Present can hold a lock the worker needs. Publish the
        // input first and never queue a game GPU wait for an unrecorded pair.
        ctx->Flush();
        const bool warmup=reset;
        const UINT64 target=frame*2;
        busy=true;
        SetEvent(wake);
        DWORD result=WaitForSingleObject(recorded,500);
        if(result!=WAIT_OBJECT_0){
            error=result==WAIT_FAILED?GetLastError():WAIT_TIMEOUT;
            fault=-3123;
            return -3123;
        }
        if(int rc=fault.load())return rc;
        STEP(5206,ctx->Wait(sharedFence.Get(),target));
        if(!warmup){
            STEP(5207,ctx->Wait(displayGate.Get(),target));
            if(isolated){
                compositor.midpoint(ctx.Get(),input,resolved);
                if(frameMode==0)sampleCoverage(false,false);
            }
            ctx->CopyResource(back,input[3].image.Get());
            pendingReal=true;
        }
        return 0;
    }
    // The combined path has a single DX12 output. The game never waits on a
    // worker fence. A busy worker owns its slot until the GPU retires the pair.
    bool unified{};
    // Producer publishes one immutable frame. Only the worker swaps slots,
    // after the previous pair retires and before releasing the producer.
    Surface work[6],historySlot[6];
    ComPtr<ID3D11CommandList> historyConvert,historyQualityConvert;
    // Streamline may sample N-1 during N. The producer must not recycle N-1
    // for N+1 while N is still in flight. No extra pending submission.
    bool retainHistory()const{
#ifdef FPCN_COMBO_TEST
        if(testHistory)return true;
#endif
        return useNv;
    }
#ifdef FPCN_COMBO_TEST
    bool testHistory{};
#endif
    ComPtr<ID3D11CommandList> workConvert;
    bool queuedPlain{},plainOutput{};
    struct Snapshot {
        UINT64 id;
        UINT width,height;
        float x,y,sx,sy,delta;
        bool cut,hud,plain,dual;
    };
    std::atomic<bool> rendering{},nvWarming{},nvPresented{};
    Snapshot takeFrame(){
        Snapshot data{frame,rw,rh,jx,jy,mx,my,dt,reset,isolated,queuedPlain,queuedDual};
        if(retainHistory()){
            for(int i:{0,1,2,3,5})std::swap(work[i],historySlot[i]);
            workConvert.Swap(historyConvert);
            workQualityConvert.Swap(historyQualityConvert);
        }
        for(int i:{0,1,2,3,5})std::swap(work[i],input[i]);
        workConvert.Swap(convert);
        workQualityConvert.Swap(qualityConvert);
        if(useIntel||useNv){
            memcpy(workCamera,camera,sizeof(camera));
            workMarker=queuedMarker;workBegin=workMarker?queuedBegin:steady_clock::time_point{};
        }
        workAt=queuedAt;
        nvPresented=false;
        rendering=true;
        busy=false;
        return data;
    }
    std::atomic<UINT> realCount{},generatedCount{},displayCount{};
    std::atomic<int> phase{};
    static ffxReturnCode_t interpolate(ffxDispatchDescFrameGeneration* args,void* opaque){
        auto& self=*static_cast<Engine*>(opaque);
        if(self.color.wide())self.color.transfer(*args);
        auto rc=self.f.Dispatch(&self.model,&args->header);
        if(rc==FFX_API_RETURN_OK)self.generatedCount+=args->numGeneratedFrames;
        else self.fault=-5208;
        return rc;
    }
    // Producer only. Mark copies after composition, never the game back buffer.
    bool traceOrder{};
    void stampOrder(unsigned slot,UINT code){
        UINT pixels[12][128];
        for(unsigned y=0;y<12;y++)for(unsigned x=0;x<128;x++)
            pixels[y][x]=(((code>>(15-x/8))&1)^(y>=6))?0xffffffff:0xff000000;
        D3D11_BOX box{W/2+4,8,0,W/2+132,20,1};
        ctx->UpdateSubresource(input[slot].image.Get(),0,&box,pixels,512,0);
    }
    int enqueue(IDXGISwapChain* sc,bool plain=false){
        const auto guideBuffer=guides.take();
        const bool uiDone=uiOpen;
        closeEvents();uiOpen=false;
        if(plain){
            if(int rc=fault.load())return rc;
            if(!initialized||busy)return 0;
            gotScene=false;
            skipped=true; // Reset temporal history on the next generated frame.
        }else if(!ready)return 0;
        if(useIntel){
            if(plain){openMarker=queuedMarker=0;}
            else if(!queuedMarker||intel.markerError){ready=false;skipped=true;return 0;}
        }
        queuedPlain=plain;
        ready=false;
        if(busy||!unified||!sc)return -5209;
        if(color.followSource&&color.sourceChanged(sc,GetTickCount64()))return fgcolor::changed;
        auto& s=layers::current;
        const bool staged=s.captured&&s.finalImage.Get()==input[0].image.Get();
        ComPtr<ID3D11Texture2D> image;
        if(s.source){
            if(!staged||sc!=s.source.Get()||!s.acquire(image)){skipped=true;return 0;}
        }else STEP(5210,sc->GetBuffer(0,IID_PPV_ARGS(&image)));
        const bool sameRuntime=runtime&&runtime==s.runtime;
        // A muted SodiumLight still emits overlay and draw events, but never
        // starts a Present effect pass. A half-finished pass is NOT equivalent.
        overlayReplay=staged&&s.overlayOnly()&&!plain&&
            (color.wide()?measuredHdr()&&acrylicEdges:acrylicEdges||uiWanted());
        if(staged&&s.runtime&&(s.overlay||s.pair)){
            if(runtime!=s.runtime)commands=nullptr;
            runtime=s.runtime;
            if(s.commands)commands=s.commands;
        }
        D3D11_TEXTURE2D_DESC desc{};image->GetDesc(&desc);
        // ResizeBuffers can precede the owner thread's next geometry poll.
        if(desc.Width!=W||desc.Height!=H){skipped=true;return 0;}
        if(!color.matches(desc)){error=desc.Format;return fgcolor::changed;}
        ComPtr<ID3D11Device> dev;image->GetDevice(&dev);
        if(dev.Get()!=a.Get())return -5211;
        if(!s.source){
            checkRedirect(image.Get());
            // Without our Present callbacks the finished image never reaches us.
            if(finalOnly()){
                skipped=true;
                return redirect==Redirect::yes&&!hasLayers?fgcolor::hiddenImage:0;
            }
        }
        auto now=steady_clock::now();
        dt=duration<float,std::milli>(now-last).count();last=now;
        // Offscreen HDR encodes coverage in alpha. The separate UI pass
        // consumes this mask, whereas AMD's automatic extraction compares RGB.
        const bool dual=!plain&&requestDual&&gotScene&&!(color.wide()&&resolved);
        reset|=dt>100||isolated!=gotScene||queuedDual!=dual;
        queuedDual=dual;
        isolated=gotScene;
        if(!staged)ctx->CopyResource(input[0].image.Get(),image.Get());
        const bool maskPath=isolated&&staged&&s.pair&&compositor.maskReady;
        const bool overlayMask=overlayReplay&&sameRuntime&&isolated&&uiEnded;
        const bool native=!dual&&uiChoose((maskPath||overlayMask)&&uiDone&&!s.partial);
        const bool filtered=native&&overlayMask&&!acrylicEdges;
        if(native&&overlayMask&&!filtered)uiState=25;
        const bool checking=candidateUsed&&(!reference.ready()||referenceChanged()||compositor.coverage.paired!=maskPath);
        if(!plain&&protection.passthrough(gotScene&&!s.partial&&!checking)){
            queuedPlain=true;reset=true;
            uiState=gotScene?14:reference.cooldown?22:13;
        }
        if(!queuedPlain&&!useIntel){
            if(dual)uiState=8;
            else if(!gotScene)uiState=9;
            else if(dualFailed)uiState=10;
        }
        if(isolated&&(!queuedPlain||checking)){
            const bool monitor=!dual&&!s.partial&&frameMode==0;
            // Measured coverage survives in RGB10 output. Otherwise keep the exact
            // final colour, and avoid bounded alpha math on scRGB.
            // The scene under a filtered HUD is not known either.
            const bool opaque=color.wide()&&!(native&&measuredHdr()&&(uiBgTaken||acrylicEdges));
            const bool binary=opaque||filtered||(monitor&&health.binary);
            const auto encoding=binary?layers::UiEncoding::Binary:useNv||(useIntel&&intel.canCompose())?layers::UiEncoding::Premultiplied:
                useIntel?layers::UiEncoding::Binary:layers::UiEncoding::Straight;
            if(monitor&&health.unsafe&&protection.active){
                queuedPlain=true;reset=true;
                uiState=health.periodic?17:16;
            }else if(binary&&!filtered&&!dual&&!queuedPlain)uiState=opaque?24:15;
            const bool soften=encoding!=layers::UiEncoding::Binary&&(acrylicEdges||(monitor&&health.soften));
            compositor.compose(ctx.Get(),input,{encoding,maskPath,native,native&&uiEnded,native&&uiBgTaken,
                resolved,soften&&(!hasLayers||native||(overlayReplay&&acrylicEdges&&frameMode!=2)),dual,sceneInMask});
            if(monitor)sampleCoverage(maskPath,native);
            if(candidateUsed){
                if(!reference.ready()){queuedPlain=reset=true;uiState=reference.cooldown?22:18;}
                else if(!queuedPlain)uiState=drawCandidate?23:19;
            }
        }
        if(plates.enabled)
            plates.apply(a.Get(),ctx.Get(),input,W,H,rw,rh,mx,my,
                canSmoothPlates()&&isolated&&!queuedPlain&&!s.partial&&!checking&&!health.unsafe,
                reset,plateShader.Get(),compositor.slotIndex(input));
        if(guideBuffer&&isolated&&!queuedPlain&&!dual&&!s.partial&&!checking&&!health.unsafe&&
           guideBuffer==layers::bufferId(image.Get()))
            guides.apply(a.Get(),ctx.Get(),input,guideShader.Get(),compositor.slotIndex(input));
        if(traceOrder&&!color.wide()&&W>=272&&H>=20){
            UINT id=UINT(frame+1)&4095;
            stampOrder(0,0xa000|id);
            if(isolated&&!queuedPlain)stampOrder(3,0xb000|id);
        }
        uiEnded=uiBgTaken=false;
        queuedAt=steady_clock::now();
#ifdef FPCN_COMBO_TEST
        enqueued[(frame+1)%512]=queuedAt;
#endif
        STEP(5212,ctx->Signal(sharedFence.Get(),++frame*2-1));
        ctx->Flush();
        busy=true;
        SetEvent(wake);
        return 1;
    }
    UINT expectedPresents{};
    int drainPresents(){
        ffxDispatchDescFrameGenerationSwapChainWaitForPresentsDX12 waitPresents{};
        waitPresents.header.type=FFX_API_DISPATCH_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_WAIT_FOR_PRESENTS_DX12;
        STEP(5213,f.Dispatch(&swap,&waitPresents.header));
        UINT count{};
        STEP(5214,chain->GetLastPresentCount(&count));
        backlog=0;
        displayCount=expectedPresents=count;
        return 0;
    }
    steady_clock::time_point previousSubmit{};
    float period{};
    void smoothBurst(float delta,bool cut){
        // Limit catch-up bursts on the worker only. Never delay a queued input.
        auto now=steady_clock::now();
        const auto mode=cadence.load(std::memory_order_relaxed);
        if(mode!=lastCadence){period=0;lastCadence=mode;}
        if(mode==Cadence::LowLatency||cut||delta<2||delta>50){period=0;previousSubmit=now;return;}
        if(period>0&&timer&&!busy&&!stopping){
            float gap=duration<float,std::milli>(now-previousSubmit).count();
            const float age=duration<float,std::milli>(now-workAt).count();
            // Spend only spare time before the next input. Under load, submit
            // immediately instead of adding a second queue behind the SDK.
            const bool smooth=mode==Cadence::Smooth;
            float delay=std::min({smooth?2.5f:.85f,period*(smooth?.93f:.76f)-gap,
                                  period*(smooth?.85f:.55f)-age});
            delay=std::min(delay,budget.spare(std::min(period,delta),age));
            if(backlog>=3)delay=0;
#ifdef FPCN_COMBO_TEST
            if(legacyPacing)delay=std::min(1.25f,period*.78f-gap);
#endif
            if(delay>.25f){
                LARGE_INTEGER due{};due.QuadPart=-LONGLONG(delay*10000);
                if(SetWaitableTimer(timer,&due,0,nullptr,nullptr,FALSE)){
                    HANDLE events[]={wake,timer};
                    WaitForMultipleObjects(2,events,FALSE,smooth?3:2);
                }
            }
        }
        period=period>0?period*.8f+std::clamp(delta,period*.65f,period*1.35f)*.2f:delta;
        previousSubmit=steady_clock::now();
    }
    bool registeredUi{};
    bool requestDual{},queuedDual{};
    int fsrChoice=-1;
    std::atomic<bool> dualFailed{};
#ifdef FPCN_COMBO_TEST
    UINT dualFrames{},surfaceFrames{},wholeFrames{};
#endif
    // SDK work may start on a private queue. A Wait submitted to the app
    // queue alone does not gate a CPU-side tag or a private queue read.
    int awaitInput(ID3D12Fence* source,UINT64 target){
        auto value=source->GetCompletedValue();
        if(value<target){
            STEP(5301,source->SetEventOnCompletion(target,completed));
            DWORD result=WaitForSingleObject(completed,1000);
            value=source->GetCompletedValue();
            if(value<target){error=result==WAIT_FAILED?GetLastError():WAIT_TIMEOUT;return -3121;}
        }
        if(value==UINT64_MAX){error=b->GetDeviceRemovedReason();return -3121;}
        return 0;
    }
    // Schedule the copy behind the producer before sleeping on the CPU.
    // Only reset the list here. Its allocator lives until the final frame fence.
    int queueInputCopy(UINT64 target,ID3D12CommandAllocator* allocator){
        STEP(5302,cmd->Close());
        STEP(5303,queue->Wait(fence.Get(),target));
        ID3D12CommandList* copy[]={cmd.Get()};
        queue->ExecuteCommandLists(1,copy);
        STEP(5304,cmd->Reset(allocator,nullptr));
        return 0;
    }
    int submitBackBuffer(UINT64 frame){
        const UINT64 target=frame*2-1;
        // FG has already gated the producer before tagging. Plain frames
        // skip tagging, so order the copy behind the D3D11 producer here.
        if(useNv&&plainOutput)STEP(5305,queue->Wait(fence.Get(),target));
        ID3D12CommandList* work[]={cmd.Get()};
        queue->ExecuteCommandLists(1,work);
        if(!useNv)return 0;
        // Turning FG off retains the Streamline proxy. Its private queue
        // can consume the back buffer as soon as Present is called. Confirm
        // this copy (odd fence) before Present, in both modes. The even
        // fence after Present still controls retirement.
        STEP(5306,queue->Signal(displayFence.Get(),target));
#ifdef SODIUM_DLSSG
        if(!plainOutput)return timedReady(displayFence.Get(),target,nvCopyWait);
#endif
        return awaitInput(displayFence.Get(),target);
    }
    int presentUnified(UINT64 frame,bool cleanBack,float delta,bool cut, Snapshot* snapshot=nullptr){
        ComPtr<ID3D12Resource> back;
        STEP(5307,chain->GetBuffer(chain->GetCurrentBackBufferIndex(),IID_PPV_ARGS(&back)));
        D3D12_RESOURCE_BARRIER barrier{};
        barrier.Transition={back.Get(),0,D3D12_RESOURCE_STATE_PRESENT,D3D12_RESOURCE_STATE_COPY_DEST};
        cmd->ResourceBarrier(1,&barrier);
        cmd->CopyResource(back.Get(),this->work[cleanBack?5:0].shared.Get());
        std::swap(barrier.Transition.StateBefore,barrier.Transition.StateAfter);
        cmd->ResourceBarrier(1,&barrier);
#ifdef SODIUM_DLSSG
        if(useNv && !plainOutput){
            if(!snapshot)return -3108;
            if(fence->GetCompletedValue()<frame*2-1){
                if(int rc=queueInputCopy(frame*2-1,allocators[frame%3].Get()))return rc;
            }
            if(int rc=timedReady(fence.Get(),frame*2-1,nvProducerWait))return rc;
            auto& s=*snapshot;
            sodium::Frame f{this->work[1].shared.Get(),this->work[2].shared.Get(),
                this->work[5].shared.Get(),this->work[3].shared.Get(),back.Get(),
                s.width,s.height,W,H,s.sx,s.sy,s.x,s.y,workCamera,UINT(cut)};
            UINT detail{};
            if(int result=nv->record(&f,cmd.Get(),&detail)){error=detail;return result==sodium::outOfVram?-3122:-3108;}
        }
#endif
        STEP(5308,cmd->Close());
        phase=3;
#ifdef FPCN_COMBO_TEST
        if(simulateStall && frame==6)Sleep(1100);
        markTime(0);
#endif
        if(!useNv){
            const auto target=frame*2-1;
            auto value=fence->GetCompletedValue();
            if(value<target){
                STEP(5309,fence->SetEventOnCompletion(target,completed));
                // A paged-out producer can miss the first deadline. Keep the
                // same registration, and never consume a stale event as a frame.
                for(int i=0;i<2&&value<target;++i){
                    DWORD result=WaitForSingleObject(completed,500);
                    if(result==WAIT_FAILED){error=GetLastError();return -5310;}
                    value=fence->GetCompletedValue();
                }
                if(value<target){error=WAIT_TIMEOUT;return -1001;}
                if(stopping)return -1001;
            }
            if(value==UINT64_MAX){error=b->GetDeviceRemovedReason();return -5311;}
        }
#ifdef FPCN_COMBO_TEST
        markTime(1);
#endif
        if(int rc=submitBackBuffer(frame))return rc;
#ifdef SODIUM_DLSSG
        const bool earlyInput=useNv&&!plainOutput&&lastInputValue&&UINT64(W)*H>=6000000&&cadence.load()!=Cadence::LowLatency;
#endif
        phase=4;
        // Reflex already schedules Streamline. Do not add a second worker timer.
        if(!plainOutput&&(!useNv||UINT64(W)*H<6000000))smoothBurst(delta,cut);
        if(useIntel&&workMarker&&workBegin.time_since_epoch().count()){
            intel.mark(workMarker,XELL_RENDERSUBMIT_END);
            intel.mark(workMarker,XELL_PRESENT_START);
        }
        else if(!useIntel)latencyBeforePresent();
#ifdef FPCN_COMBO_TEST
        submitTimes[(frame-1)%512]=duration<double,std::milli>(steady_clock::now()-benchStart).count();
#endif
        HRESULT hr;
#ifdef SODIUM_DLSSG
        if(useNv&&!plainOutput){
            const auto presentStart=steady_clock::now();
            auto result=nv->present(chain.Get(),&nvStats);
            nvPresentUs+=duration_cast<microseconds>(steady_clock::now()-presentStart).count();
            hr=result==0?S_OK:result==sodium::outOfVram?E_OUTOFMEMORY:E_FAIL;
        }else
#endif
        hr=chain->Present(0,DXGI_PRESENT_ALLOW_TEARING);
        if(useIntel&&workMarker){
            if(workBegin.time_since_epoch().count())intel.mark(workMarker,XELL_PRESENT_END);
            if(!workBegin.time_since_epoch().count())sampleComplete=false;
            else if(!intel.markerError&&SUCCEEDED(hr)){
                submitUs=UINT(duration_cast<microseconds>(steady_clock::now()-workBegin).count());
                sampleComplete=true;
            }
        }
        STEP(5312,queue->Signal(displayFence.Get(),frame*2));
        submitted=frame*2;
        if(hr==E_OUTOFMEMORY){error=hr;return -3122;}
        if(FAILED(hr)){error=hr;return -5313;}
#ifdef SODIUM_DLSSG
        if(useNv&&!plainOutput&&nvStats.status!=0){
            error=nvStats.status;
            return -3111;
        }
#endif
        phase=5;
#ifdef FPCN_COMBO_TEST
        markTime(2);
#endif
        ID3D12Fence* retire=displayFence.Get();
        UINT64 retireValue=submitted;
#ifdef SODIUM_DLSSG
        const auto waitStart=steady_clock::now();
        if(useNv&&!plainOutput){
            // No more host calls until the next takeFrame. Keep rendering set
            // for teardown and tests, and leave every texture fence intact.
            nvLeadUs=EarlyWait::average(nvLeadUs,duration_cast<microseconds>(steady_clock::now()-workAt).count());
            nvPresented=true;
            // Wait for the SDK to finish reading this slot,
            // not for the last interpolated flip. The allocator still uses
            // displayFence, as do transitions and final teardown.
            auto inputs=nvStats.inputFence;
            auto value=nvStats.inputValue;
            if(earlyInput&&inputs&&inputs==lastInputFence&&value>lastInputValue&&
               displayFence->GetCompletedValue()>=frame*2-1&&displayFence->GetCompletedValue()<submitted){
                retire=inputs;retireValue=value;
                ++nvEarly;
            }
            lastInputFence=inputs;lastInputValue=inputs?value:0;
        }else{lastInputFence=nullptr;lastInputValue=0;}
#endif
        if(retire->GetCompletedValue()<retireValue){
            STEP(5314,retire->SetEventOnCompletion(retireValue,completed));
            DWORD waited=WaitForSingleObject(completed,500);
            // Never release a busy input on timeout. Allow one bounded drain on
            // the worker before reporting a fence fault, including on teardown.
            if(useNv&&waited==WAIT_TIMEOUT&&retire->GetCompletedValue()<retireValue)
                waited=WaitForSingleObject(completed,500);
            if(retire->GetCompletedValue()<retireValue){
                if(useNv&&waited==WAIT_TIMEOUT){error=1000;return -3121;}
                return -5315;
            }
            if(retire->GetCompletedValue()==UINT64_MAX)STEP(5316,b->GetDeviceRemovedReason());
        }
#ifdef SODIUM_DLSSG
        if(useNv&&!plainOutput){
            nvWaitUs+=duration_cast<microseconds>(steady_clock::now()-waitStart).count();
            ++nvSamples;
        }
#endif
        if(!plainOutput){
            const auto finished=steady_clock::now();
            if(!useNv||UINT64(W)*H<6000000)
                budget.observe(duration<float,std::milli>(finished-previousSubmit).count());
            const auto us=duration_cast<microseconds>(finished-workAt).count();
            latencySamples.fetch_add((UINT64(us)<<20)+1,std::memory_order_relaxed);
        }
        // FG uses the game queue (async compute disabled). Its fence protects
        // the shared inputs. Let the swap chain pace the copied output separately.
#ifdef FPCN_COMBO_TEST
        markTime(3);
        gpuLatency[(frame-1)%512]=duration<double,std::milli>(stamp-enqueued[frame%512]).count();
#endif
#ifdef SODIUM_DLSSG
        if(useNv){
            if(!plainOutput&&!multiplierRejected&&nvStats.maxGenerated&&nvStats.maxGenerated<=5)
                acceptedMax=std::min(4u,nvStats.maxGenerated+1);
            if(!plainOutput&&(multiplierRejected||nvStats.maxGenerated))
                nvLimit=acceptedMax;
            UINT count=plainOutput?1:nvStats.presented;
            // Distinguish a fixed x2 ceiling from mixed x1/x3 or intermittent
            // passthrough with the same average. Sample only real SDK calls.
            if(!plainOutput&&count>=1&&count<=4)
                nvMix.fetch_add(1ull<<(16*(count-1)),std::memory_order_relaxed);
            previousPresents=count;
            displayCount+=count;
            if(count>1)generatedCount+=count-1;
            ++realCount;phase=2;return 0;
        }
#endif
        if(useIntel){
            if(plainOutput){++displayCount;++realCount;phase=2;return 0;}
            xefg_swapchain_present_status_t s{};
            int result=intel.xefgSwapChainGetLastPresentStatus(intel.handle,&s);
            if(result==XEFG_SWAPCHAIN_RESULT_ERROR_DEVICE_OUT_OF_MEMORY||
                (result==0&&s.frameGenResult==XEFG_SWAPCHAIN_RESULT_ERROR_DEVICE_OUT_OF_MEMORY))return fgsize::outOfMemory;
            if(result<0)return -2000+result;
            previousPresents=result==0?s.framesPresented:0;
            if(result==0){
                displayCount+=s.framesPresented;
                if(s.framesPresented>1)generatedCount+=s.framesPresented-1;
            }
            ++realCount;phase=2;return 0;
        }
        UINT shown=0;
        STEP(5317,chain->GetLastPresentCount(&shown));
        displayCount=shown;
        expectedPresents+=plainOutput?1:2;
        UINT pending=expectedPresents>shown?expectedPresents-shown:0;
        if(pending>pendingPeak.load(std::memory_order_relaxed))pendingPeak.store(pending,std::memory_order_relaxed);
        backlog=pending;
        bool drain=pending>=4;
#ifdef FPCN_COMBO_TEST
        peakPending=std::max(peakPending,pending);
        drain|=serialTest;
#endif
        if(drain)if(int rc=drainPresents())return rc;
#ifdef FPCN_COMBO_TEST
        markTime(4);
#endif
        ++realCount;
        phase=2;
        return 0;
    }
    // Only this thread touches the AMD contexts, command allocators or D3D12 queue.
    int generate(){
#ifdef FPCN_COMBO_TEST
        stamp=steady_clock::now();
#endif
        const bool replay=unified&&isolated&&!queuedDual&&uiWanted();
        Snapshot data=unified?takeFrame():Snapshot{frame,rw,rh,jx,jy,mx,my,dt,reset,isolated};
        int result=recordPair(data,unified?work:input);
        if(!result&&replay)prepareReplay();
        return result;
    }
    int recordPair(Snapshot data,Surface* input){
        auto [frame,rw,rh,jx,jy,mx,my,dt,reset,isolated,plain,dual]=data;
        if(frame>3&&!wait((frame-3)*2))return -5401;
        STEP(5402,b->GetDeviceRemovedReason());
        auto& alloc=allocators[frame%3];
        STEP(5403,alloc->Reset());STEP(5404,cmd->Reset(alloc.Get(),nullptr));
        // Change modes only on the worker, at the boundary of a complete frame.
        // Keep the same HWND, proxy swap chain, device and queue throughout.
        if(plainOutput&&!plain)adaptive.resume();
#ifdef SODIUM_DLSSG
        if(useNv){
            // A missing HUD-less pair must never interpolate the game's interface.
            plain|=!isolated;
            if(!plain&&(nvFlags&1))plain=!sodium::validHudPair(input[5].shared.Get(),input[3].shared.Get(),W,H,color.format,uiFormat());
            // Only the worker owns SDK tokens. Re-issue Off/On after a
            // deliberate queue drain even when the cached multiplier is x2.
            // Some sessions accept a live multiplier change but continue to
            // present only two frames. Re-enable directly at the known-good
            // requested setting once. Never carry it into a different policy.
            const UINT retry=nvRetry.exchange(0);
            const bool rearm=retry&&!plain&&nvEnableAt&&nvPolicy.load()==retry&&
                nv->active()&&nv->multiplier()==retry&&acceptedMax>=retry&&!multiplierRejected;
            if(retry&&!rearm)nvRetryState=4;
            const bool refresh=refreshCuda.exchange(false)||rearm;
            reset|=refresh;
            if((plain!=plainOutput||reset)&&submitted&&!wait(submitted))return -3120;
            reset|=plainOutput!=plain;
            auto failure=[](int result,int fallback){return result==sodium::outOfVram?-3122:fallback;};
            if((plain||refresh)&&nv->active()){
                if(int r=nv->stop())return failure(r,-3120);
                nvActual=2;
                previousPresents=0;
            }
            if(refresh){
                adaptive.resume();
                busyInputs=0;
                previousPresents=0;
            }
            if(!plain&&!nv->active()){
                nvWarming=true;
                if(int r=rearm?nvEnableAt(retry):nv->enable()){
                    if(rearm)nvRetryState=3;
                    if(!rearm||r==sodium::outOfVram)return failure(r,-3109);
                    // If enabling high directly is unsupported, keep x2.
                    multiplierRejected=true;acceptedMax=2;
                    if(int fallback=nv->enable())return failure(fallback,-3109);
                }else if(rearm)nvRetryState=2;
            }
            plainOutput=plain;
            if(!plain){
                if(nv->pending()&&steady_clock::now()-earlyAt>milliseconds(250)){
                    if(int r=nv->stop())return failure(r,-3120);
                    if(int r=nv->enable())return failure(r,-3109);
                    reset=true;
                }
                unsigned desired=chooseMultiplier(nvPolicy.load(),acceptedMax,dt);
                if(int result=nv->update(desired)){
                    if(result==sodium::outOfVram)return -3122;
                    multiplierRejected=true;acceptedMax=2;
                    if(int r=nv->update(2))return failure(r,-3109);
                }
                nvActual=nv->multiplier();
                if(!nv->pending())if(int r=beginNv())return failure(r,-3110);
            }
            int rc=presentUnified(frame,false,dt,reset,&data);
            nvWarming=false;
            return rc;
        }
#endif
        if(useIntel&&!plain&&intel.port){
            intel.requested.store(int(chooseMultiplier(xePolicy.load(),4,dt)));
            if(int rc=intel.applyCount())return rc;
        }
        if(useIntel){
            const bool before=intel.composing;
            if(int rc=intel.selectComposition(isolated&&!plain))return rc;
            reset|=before!=intel.composing;
        }
        if(unified&&plainOutput!=plain){
            if(useIntel){
                INTEL_OK(intel.xefgSwapChainSetEnabled(intel.handle,plain?0:1));
                intel.enabled=!plain;
            }else{
                if(submitted)if(int rc=drainPresents())return rc;
                if(plain){
                    if(registeredUi){
                        ffxConfigureDescFrameGenerationSwapChainRegisterUiResourceDX12 ui{};
                        ui.header.type=FFX_API_CONFIGURE_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_REGISTERUIRESOURCE_DX12;
                        STEP(5405,f.Configure(&swap,&ui.header));
                        registeredUi=false;
                    }
                    ffxConfigureDescFrameGeneration off{};
                    off.header.type=FFX_API_CONFIGURE_DESC_TYPE_FRAMEGENERATION;
                    off.swapChain=chain.Get();off.frameID=frame;
                    STEP(5406,f.Configure(&model,&off.header));
                }
            }
            plainOutput=plain;
            reset=true;
            previousSubmit={};period=0;
        }
        if(plain)return presentUnified(frame,false,dt,true);
        if(useIntel){
            UINT id=workMarker;
            xefg_swapchain_frame_constant_data_t c{};
            memcpy(c.viewMatrix,workCamera,64);memcpy(c.projectionMatrix,workCamera+16,64);
            c.motionVectorScaleX=mx;c.motionVectorScaleY=my;c.jitterOffsetX=jx;c.jitterOffsetY=jy;
            c.resetHistory=reset;c.frameRenderTime=reset?16.67f:dt;
            INTEL_OK(intel.xefgSwapChainTagFrameConstants(intel.handle,id,&c));
            INTEL_OK(intel.tag(cmd.Get(),id,input[1].shared.Get(),XEFG_SWAPCHAIN_RES_DEPTH,rw,rh));
            INTEL_OK(intel.tag(cmd.Get(),id,input[2].shared.Get(),XEFG_SWAPCHAIN_RES_MOTION_VECTOR,rw,rh));
            if(isolated){
                if(int rc=intel.tagHud(cmd.Get(),id,input[5].shared.Get(),input[3].shared.Get(),W,H))return rc;
            }
            INTEL_OK(intel.xefgSwapChainSetPresentId(intel.handle,id));
            return presentUnified(frame,false,dt,reset);
        }
        ffxConfigureDescFrameGeneration cfg{};cfg.header.type=FFX_API_CONFIGURE_DESC_TYPE_FRAMEGENERATION;cfg.frameGenerationEnabled=true;cfg.frameID=frame;cfg.generationRect={0,0,(int)W,(int)H};
        cfg.swapChain=chain.Get();
        if(unified){
            cfg.frameGenerationCallback=interpolate;
            cfg.frameGenerationCallbackUserContext=this;
            // AMD extraction takes the *final* backbuffer and a clean reference.
            // Never leave the separate UI surface registered in this mode.
            if(dual)cfg.HUDLessColor=ffxApiGetResourceDX12(input[5].shared.Get(),FFX_API_RESOURCE_STATE_COMMON);
            const bool surface=isolated&&!dual;
            if(surface||registeredUi){
                ffxConfigureDescFrameGenerationSwapChainRegisterUiResourceDX12 ui{};
                ui.header.type=FFX_API_CONFIGURE_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_REGISTERUIRESOURCE_DX12;
                if(surface){
                    ui.uiResource=ffxApiGetResourceDX12(input[3].shared.Get(),FFX_API_RESOURCE_STATE_COMMON);
                    ui.flags=FFX_FRAMEGENERATION_UI_COMPOSITION_FLAG_ENABLE_INTERNAL_UI_DOUBLE_BUFFERING;
                }
                STEP(5407,f.Configure(&swap,&ui.header));
                registeredUi=surface;
            }
        }
        if(dual&&f.Configure(&model,&cfg.header)!=FFX_API_RETURN_OK){
            // No overlay was built for this frame. Keep the complete image
            // and fall back to surface composition from the next capture.
            dualFailed=true;uiState=10;
            cfg.HUDLessColor={};reset=true;
            STEP(5408,f.Configure(&model,&cfg.header));
        }else if(!dual){
            STEP(5409,f.Configure(&model,&cfg.header));
        }
#ifdef FPCN_COMBO_TEST
        if(unified){
            if(cfg.HUDLessColor.resource){
                if(registeredUi||cfg.HUDLessColor.resource!=input[5].shared.Get())return -5410;
                ++dualFrames;
            }else if(registeredUi)++surfaceFrames;
            else ++wholeFrames;
        }
#endif
        ffxDispatchDescFrameGenerationPrepareV2 pre{};pre.header.type=FFX_API_DISPATCH_DESC_TYPE_FRAMEGENERATION_PREPARE_V2;pre.commandList=cmd.Get();pre.frameID=frame;pre.renderSize={rw,rh};pre.motionVectorScale={mx,my};pre.jitterOffset={jx,jy};pre.frameTimeDelta=reset?16.67f:dt;pre.cameraNear=.1f;pre.cameraFar=1000;pre.cameraFovAngleVertical=1;pre.viewSpaceToMetersFactor=1;pre.reset=reset;
        pre.cameraUp[1]=pre.cameraRight[0]=pre.cameraForward[2]=1;
        pre.depth=ffxApiGetResourceDX12(input[1].shared.Get(),FFX_API_RESOURCE_STATE_COMMON);
        pre.motionVectors=ffxApiGetResourceDX12(input[2].shared.Get(),FFX_API_RESOURCE_STATE_COMMON);
        STEP(5411,f.Dispatch(&model,&pre.header));
        if(unified)return presentUnified(frame,isolated&&!dual,dt,reset);
        ffxDispatchDescFrameGeneration gen{};gen.header.type=FFX_API_DISPATCH_DESC_TYPE_FRAMEGENERATION;gen.commandList=cmd.Get();gen.frameID=frame;gen.reset=reset;gen.generationRect=cfg.generationRect;
        gen.presentColor=ffxApiGetResourceDX12(input[isolated?5:0].shared.Get(),FFX_API_RESOURCE_STATE_COMMON);gen.outputs[0]=ffxApiGetResourceDX12(input[3].shared.Get(),FFX_API_RESOURCE_STATE_COMMON);
        gen.numGeneratedFrames=1;color.transfer(gen);
        STEP(5412,f.Dispatch(&model,&gen.header));
        STEP(5413,cmd->Close());
        STEP(5414,queue->Wait(fence.Get(),frame*2-1));
        ID3D12CommandList* lists[]={cmd.Get()};queue->ExecuteCommandLists(1,lists);
        submitted=frame*2;
        STEP(5415,queue->Signal(fence.Get(),submitted));
        return 0;
    }
    void pace(float interval,bool warmup){
        const auto mode=cadence.load(std::memory_order_relaxed);
        // D3D11 already waits on the shared GPU fence. In low latency mode
        // release the extra display gate without another CPU timer.
        if(mode==Cadence::LowLatency||warmup||!completed||!timer)return;
        // Start timing when the GPU has actually generated the intermediate image.
        if(FAILED(fence->SetEventOnCompletion(submitted,completed)))return;
        if(WaitForSingleObject(completed,50)!=WAIT_OBJECT_0)return;
        LARGE_INTEGER due{};
        const float delay=mode==Cadence::Smooth?std::clamp(interval*.45f,1.f,5.f)
                                               :std::clamp(interval*.30f,0.f,3.f);
        if(delay<.25f||busy||stopping)return;
        due.QuadPart=-static_cast<LONGLONG>(delay*10000);
        if(SetWaitableTimer(timer,&due,0,nullptr,nullptr,FALSE))
        {
            HANDLE events[]={wake,timer};
#ifdef FPCN_SMOKE_TEST
            // Line up the next submission with this wait. If both handles
            // are signalled, the auto-reset wake wins over the timer.
            if(alignPacing&&pacingWakes<8){
                auto until=GetTickCount64()+40;
                while(!busy&&!stopping&&GetTickCount64()<until)Sleep(1);
            }
#endif
            if(WaitForMultipleObjects(2,events,FALSE,12)==WAIT_OBJECT_0){
                // Pacing borrowed the worker's auto-reset event. Return the
                // notification so run() cannot sleep past a queued frame or HUD.
                SetEvent(wake);
#ifdef FPCN_SMOKE_TEST
                if(alignPacing)++pacingWakes;
#endif
            }
        }
    }
    void run(ID3D11Device* dev,const wchar_t* path,UINT width,UINT height){
        workerId=GetCurrentThreadId();
        SetThreadDescription(GetCurrentThread(),useNv?L"SodiumXIV Streamline":useIntel?L"SodiumXIV Intel FG":L"SodiumXIV FSR FG");
        int rc;
        phase=1;
#ifdef SODIUM_DLSSG
        struct Lease {
            const sodium::HostApi* api{};
            ~Lease(){if(api)api->release();}
        } lease;
        if(useNv){
            if(!nv){fault=-3102;phase=6;return;}
            if(int result=nv->acquire()){fault=result;phase=6;return;}
            lease.api=nv;
        }
#endif
        try{rc=init(dev,path,width,height);}
        catch(const std::bad_alloc&){rc=fgsize::outOfMemory;}
        catch(...){rc=-5416;}
        if(rc&&error.load()==unsigned(E_OUTOFMEMORY))rc=fgsize::outOfMemory;
        if(rc){
            fault=rc;
            if(useNv){cleanup();phase=6;return;}
        }else {phase=2;initialized=true;}
        while(true){
            const auto requested=hudRequest.load();
            if(requested!=DXGI_FORMAT_UNKNOWN&&!stopping){
                hud.prepare(a.Get(),input,unified?work:nullptr,requested,retainHistory()?historySlot:nullptr);
                hudRequest=DXGI_FORMAT_UNKNOWN;
            }
            if(busy){
#ifdef FPCN_SMOKE_TEST
                if(stallRecording)Sleep(900);
#endif
                try{rc=generate();}catch(...){rc=-5417;}
                if(unified){
                    if(rc)fault=rc;
                    rendering=false;
                    if(rc||stopping)break;
                    continue;
                }
                if(rc){
                    fault=rc;
                    // Release the GPU even if recording fails. Disable FG on next capture.
                    if(FAILED(queue->Signal(fence.Get(),frame*2)))fence->Signal(frame*2);
                }
                // Recording is done. Accept the next frame while the GPU paces this one.
                // Use local copies after publishing the free slot.
                const auto value=frame*2;
                const auto interval=std::max(1.f,dt-6.5f);
                const bool warmup=reset;
                busy=false;
                SetEvent(recorded);
                if(!rc)pace(interval,warmup);
                displayFence->Signal(value);
            }
            if(stopping&&!busy)break;
            MsgWaitForMultipleObjects(1,&wake,FALSE,unified?20:INFINITE,QS_ALLINPUT);
            MSG msg;
            while(PeekMessageW(&msg,nullptr,0,0,PM_REMOVE)){
                TranslateMessage(&msg);DispatchMessageW(&msg);
            }
        }
        if(!useNv)wait(submitted);
        if(unified&&submitted&&swap&&chain)drainPresents();
        cleanup();phase=6;
    }
};
static thread_local bool replaying{};
static void onEarlyEffects(void* runtime){
    if(replaying||!runtime)return;
    std::unique_lock fx(fxLock,std::try_to_lock);
    if(fx&&fxEngine&&runtime==fxEngine->runtime&&GetCurrentThreadId()==fxEngine->renderThread)
        ++fxEngine->effectsDepth;
}
static void onLateEffects(void* runtime,void* cmd,UINT64 rtv){
    if(replaying)return;
    std::unique_lock fx(fxLock,std::try_to_lock);
    if(fx&&fxEngine&&runtime==fxEngine->runtime&&GetCurrentThreadId()==fxEngine->renderThread){
        if(fxEngine->effectsDepth&&--fxEngine->effectsDepth)return;
        replaying=true;
        fxEngine->afterLateEffects(cmd,reinterpret_cast<ID3D11View*>(rtv));
        replaying=false;
    }
}
static const bool lateEffectsHooked=(layers::earlyEffects=&onEarlyEffects,layers::lateEffects=&onLateEffects,true);
static bool onDraw(void* cmd,int indexed,UINT count,UINT instances,UINT first,INT offset,UINT firstInst){
    const DWORD owner=g_uiPhase.load(std::memory_order_relaxed);
    if(!owner||owner!=GetCurrentThreadId()||replaying||!cmd)return false;
    std::unique_lock fx(fxLock,std::try_to_lock);
    if(!fx||!fxEngine||fxEngine->renderThread!=owner||fxEngine->effectsDepth)return false;
    if(fxEngine->commands&&cmd!=fxEngine->commands)return false;
    const bool resume=fxEngine->restCommands==cmd;
    const bool waiting=fxEngine->hidden.waiting();
    if(!resume&&!waiting&&!fxEngine->commands&&!fxEngine->overlayReplay)return false;
    // reshade::api::api_object::get_native() is the first virtual function.
    auto native=(*reinterpret_cast<UINT64(***)(void*)>(cmd))[0](cmd);
    auto c=reinterpret_cast<ID3D11DeviceContext*>(native);
    if(resume&&(!fxEngine->isGameContext(c)||layers::current.source)){
        fxEngine->clearRest();
        return false;
    }
    if(!c)return false;
    if(waiting&&count&&instances&&fxEngine->isGameContext(c)){
        replaying=true;
        fxEngine->hidden.repeat(c,[&]{
            if(indexed)c->DrawIndexedInstanced(count,instances,first,offset,firstInst);
            else c->DrawInstanced(count,instances,first,firstInst);
        });
        replaying=false;
    }
    if(!fxEngine->commands&&!resume){
        // No effect callback since startup. Never replay an unverified draw
        // from another device, the output swap chain or a deferred context.
        if(!fxEngine->overlayReplay||!fxEngine->uiOpen||!fxEngine->isGameContext(c))return false;
        fxEngine->commands=cmd;
    }
    replaying=true;
    if(resume&&count&&instances)fxEngine->resumeRest(c);
    if(fxEngine->drawBudget&&count&&instances)fxEngine->observeDraw(c);
    else fxEngine->uiDraw(c,indexed,count,instances,first,offset,firstInst);
    replaying=false;
    return false;
}
static const bool drawHooked=(layers::drawHook=&onDraw,true);
#define API extern "C" __declspec(dllexport)
#include "NrControl.h"
API int hasLayers(Engine* e){return e&&e->hasLayers;}
API int probeDraw(Engine* engine,ID3D11Texture2D* color,ID3D11Texture2D* depth){return engine?engine->probeDraw(color,depth):0;}
API int differenceScene(Engine* engine,ID3D11Resource* source){return engine?engine->differenceScene(source):0;}
API void protectCapture(Engine* engine,int active){
    if(engine&&engine->ready)engine->protection.active=active!=0;
}
API int saveBound(Engine* engine,IDXGISwapChain* chain,ID3D11Texture2D* expected){
    return engine?engine->saveBound(chain,expected):0;
}
API int beginLayers(Engine* e,IDXGISwapChain* sc,int flags){
    return e&&e->beginLayers(sc,(flags&1)!=0,(flags&2)!=0);
}
API int stageLayers(int operation){
    auto& s=layers::current;
    if(operation==2){s={};return 0;}
    if(!s.source)return 0;
    if(operation==0)s.copy();
    // The image lacks a later layer. enqueue then drops this input.
    else if(operation==3){s.captured=false;return 0;}
    // A nonzero status routes through enqueue, which consumes the pending
    // input and resets FG history on a skipped frame. It revalidates captured
    // buffers itself; no second GetBuffer on the normal path.
    else if(!s.captured){
        ComPtr<ID3D11Texture2D> back;
        if(!s.acquire(back))return -1;
    }
    return s.overlay?(s.partial?4:s.pair?3:2):s.captured?1:0;
}
API int latencyError(Engine* e,UINT* id,int* stage){
    if(!e||!e->useIntel||!id||!stage)return 0;
    int code=e->intel.markerError.load();
    if(code){*id=e->intel.errorId;*stage=e->intel.errorStage;}
    return code;
}
API int latencyStart(Engine* e,int active,int amd,UINT* us){
    if(!e||!us)return 0;
    *us=e->submitUs;
    return e->startLatency(active!=0,amd!=0);
}
API void setCadence(Engine* e,UINT mode){
    if(e)e->cadence.store(mode<=2?Cadence(mode):Cadence::Balanced,std::memory_order_relaxed);
}
API UINT64 readCadence(Engine* e,UINT* pending){
    *pending=e->pendingPeak.exchange(0);
    return e->latencySamples.exchange(0);
}
API int capture(Engine** ptr,const wchar_t* path,ID3D11Texture2D* z,ID3D11Texture2D* v,UINT w,UINT h,float x,float y,float mx,float my,int cut){
    try {
        if(!*ptr){
            D3D11_TEXTURE2D_DESC d{};z->GetDesc(&d);
            if(int rc=fgsize::validate(d.Width,d.Height,false))return rc;
            ComPtr<ID3D11Device> dev;z->GetDevice(&dev);
            *ptr=new Engine();
            auto e=*ptr;
            if(!e->wake||(dev->GetCreationFlags() & D3D11_CREATE_DEVICE_SINGLETHREADED))return -5037;
            e->worker=std::thread([e,dev,file=std::wstring(path),d]{
                e->run(dev.Get(),file.c_str(),d.Width,d.Height);
            });
            return 1;
        }
        return (*ptr)->capture(z,v,w,h,x,y,mx,my,cut!=0);
    } catch(...){return -5038;}
}
API int finishHud(Engine* e,IDXGISwapChain* sc,int acrylic=0){
    if(e)e->acrylicEdges=acrylic&&e->unified&&(!e->useIntel||e->intel.canCompose());
    return e?e->finishHud(sc):0;
}
API int saveOffscreen(Engine* e,ID3D11Texture2D* texture){
    try{return e?e->saveOffscreen(texture):-1;}catch(...){return -9;}
}
API int saveScene(Engine* e,IDXGISwapChain* sc){
    try{return e?e->saveScene(sc):0;}catch(...){return 0;}
}
API int presentPair(Engine* e,IDXGISwapChain* sc){
    try {return e->present(sc,false);} catch(...){return -5215;}
}
API unsigned detail(Engine* e){return e?e->error.load():0;}
// UI recognition: 0 auto, 1 native mask, 2 colour difference. Applies to every engine, now and later.
API void uiSetMode(int mode){g_uiMode=mode<0||mode>2?0:mode;}
API void fsrUiMode(int mode){g_fsrUi=mode<0||mode>3?0:mode;}
API int uiStatus(Engine* e){return e?e->uiState.load():-1;}
API UINT64 effectCopies(Engine* engine){return engine?engine->effectCopies.load():0;}
API UINT64 uiSamples(Engine* engine){return engine?engine->sampleStats.load():0;}
API UINT64 takeUiFailure(Engine* engine){return engine?engine->uiFailure.exchange(0):0;}
// Called by the plugin right before it frees this library.
API void detachLayers(){layers::detach();}
API const layers::RelayV1* layerRelayV1(const layers::RelayV1* previous){
    if(previous&&!layers::attached)layers::relay=previous;
    return layers::pinned?&layers::resident:nullptr;
}
API void release(Engine* e){
    if(!e)return;
    e->closeEvents();
    e->stopping=true;
    if(e->worker.joinable()){SetEvent(e->wake);e->worker.join();}
    delete e;
}
#include "Unified.h"
API void traceFrameOrder(Engine* engine,int enabled){
    if(engine)engine->traceOrder=enabled!=0;
}
