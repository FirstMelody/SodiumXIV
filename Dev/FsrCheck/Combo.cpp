#define FPCN_COMBO_TEST
#include "Bridge.cpp"
#include "UiTests.h"
#include "PopupTests.h"
#include "../DlssG/Retirement.h"
// Linked from Xe.cpp. The two bridges pin different FSR SDK headers.
struct Session;
API void closeXe(Session* s);
API int replaceSpatial(Session** s,const wchar_t* path,ID3D11Texture2D* depth,ID3D11Texture2D* velocity,
    ID3D11Texture2D* back,UINT w,UINT h,int cut);
static std::atomic<int> stage{},tick{};
static DWORD gameThread;
static std::atomic<UINT> gameEffects{},secondaryEffects{};
static void observeRuntime(void*){
    if(GetCurrentThreadId()==gameThread)++gameEffects;
    else ++secondaryEffects;
}
static std::atomic<ULONGLONG> heartbeat{};
// Substitute only the driver endpoint. The real FSR swap chain must call
// the SDK for each original and interpolated present.
struct AntiProbe final: al2::IAmdExtAntiLagApi{
    std::atomic<UINT> updates{},ends{},real{},generated{};
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID,void**) override{return E_NOINTERFACE;}
    ULONG STDMETHODCALLTYPE AddRef() override{return 2;}
    ULONG STDMETHODCALLTYPE Release() override{return 1;}
    HRESULT UpdateAntiLagState(VOID* raw) override{
        if(!raw){updates++;return S_OK;}
        auto* d=static_cast<al2::APIData_v2*>(raw);
        if(static_cast<UINT*>(raw)[1]==2){
            if(d->flags.signalEndOfFrameIdx)ends++;
            if(d->flags.signalFgFrameType){
                if(d->flags.isInterpolatedFrame)generated++;else real++;
            }
        }
        return S_OK;
    }
};
static Borderless* output;
static ID3D11Texture2D* buffer;
static UINT presents;
static thread_local ID3D11DeviceContext1* lateContext;
static thread_local ID3D11RenderTargetView* lateTarget;
static void simulateLateUi(void*){
    if(!lateContext)return;
    D3D11_RECT late{120,120,144,144};
    float panel[]={1,0,1,1};
    lateContext->ClearView(lateTarget,panel,&late,1);
    stageLayers(0);
}
static void simulateUiPresent(){
    if(!output)return;
    stage=5;
    output->context->CopyResource(output->destination.Get(),buffer);
    DXGI_PRESENT_PARAMETERS params{};
    stage=6;
    auto hr=output->flip->Present1(0,output->flags,&params);
    if(FAILED(hr)){printf("flip error %08x\n",hr);exit(14);}
    ++presents;
    stage=7;
}
int main(int argc,char** argv){
    setvbuf(stdout,nullptr,_IONBF,0);
    heartbeat=GetTickCount64();
    std::thread([]{
        for(;;){
            Sleep(500);
            if(GetTickCount64()-heartbeat.load()>6000){
                printf("timeout at frame %d stage %d\n",tick.load(),stage.load());
                std::_Exit(42);
            }
        }
    }).detach();
    if(argc>1 && std::string_view(argv[1])=="focus"){
        for(auto [w,h]:{std::pair{3840u,2160u},std::pair{5120u,1440u},std::pair{5120u,2160u},
                        std::pair{5120u,2880u},std::pair{7680u,4320u}}){
            if(fgsize::window(w,h,w,h)||fgsize::validate(w,h,false)||
               fgsize::window(w,h,w-1,h)!=fgsize::sizeMismatch||
               fgsize::window(w,h,w,h-1)!=fgsize::sizeMismatch)return 91;
        }
        static_assert(fgsize::validate(0,2160,true)==fgsize::invalidSize);
        static_assert(fgsize::validate(640,360,false)==0&&fgsize::validate(639,360,false)==fgsize::invalidSize);
        static_assert(fgsize::validate(16385,2160,true)&&fgsize::validate(5120,16385,false));
        constexpr auto need=fgsize::minimumBytes(5120,2160,DXGI_FORMAT_R8G8B8A8_UNORM,2);
        static_assert(need==5120ull*2160*56);
        static_assert(fgsize::minimumBytes(5120,2160,DXGI_FORMAT_R10G10B10A2_UNORM,1)==5120ull*2160*40);
        static_assert(fgsize::minimumBytes(5120,2160,DXGI_FORMAT_R10G10B10A2_UNORM,2,false,true)==5120ull*2160*64);
        static_assert(fgsize::minimumBytes(16384,16384,DXGI_FORMAT_R16G16B16A16_FLOAT,3)==16384ull*16384*124);
        static_assert(fgsize::fits(need,5,need+5)&&!fgsize::fits(need,6,need+5));
        static_assert(fgsize::fits(need,5,0)&&!fgsize::fits(need,UINT64_MAX,need));
        static_assert(fgsize::tempFits(100,40,50,10)&&!fgsize::tempFits(99,40,50,10));
        static_assert(!fgsize::tempFits(1024,1,UINT64_MAX,0));
        static_assert(fgsize::minimumBytes(5120,2160,DXGI_FORMAT_R8G8B8A8_UNORM,2,true)==5120ull*2160*68);
        puts("PASS: ultrawide, 5K/8K, size mismatch, texture limits and memory budget");
        if(int rc=testPopupFocus(true))return rc;
        if(int rc=testPopupFocus(false))return rc;
        {
            using R=sl::Result;
            unsigned waited=0;
            auto delay=[&](unsigned ms){waited+=ms;};
            auto now=[&]{return waited;};
            auto healthy=[]{return true;};
            for(int warnings:{0,1,3,5,6,7,8}){
                int calls=0;waited=0;
                auto result=sodium::retireUntil([&]{return calls++<warnings?R::eWarnOutOfVRAM:R::eOk;},
                    healthy,now,delay,12000);
                if(calls!=std::min(8,warnings+1)||waited>6300||
                    result!=(warnings==8?R::eWarnOutOfVRAM:R::eOk))return 186;
            }
            int calls=0;
            auto failed=sodium::retireUntil([&]{return calls++?R::eErrorInvalidState:R::eWarnOutOfVRAM;},healthy,now,delay,12000);
            if(failed!=R::eErrorInvalidState||calls!=2)return 187;
            waited=0;
            if(!sodium::waitForRetirement([&]{return waited>=4100;},healthy,now,delay,12000))return 188;
            if(sodium::waitForRetirement([]{return true;},[]{return false;},now,delay,12000))return 189;
            if(sodium::waitForRetirement([]{return false;},healthy,now,delay,12000)||waited>12025)return 190;
            calls=0;
            sodium::retireUntil([&]{++calls;return R::eWarnOutOfVRAM;},healthy,now,delay,12000);
            if(calls!=1)return 191;
            // a73a475b: pressure eased almost three minutes after Off failed.
            {
                waited=0;calls=0;
                auto recovered=sodium::recoverBudget([&]{
                    ++calls;return waited<178000?R::eWarnOutOfVRAM:R::eOk;
                },[&]{return waited<178000;},healthy,now,delay,240000);
                if(recovered!=R::eOk||waited!=178000||calls!=12)return 192;
            }
            waited=0;calls=0;
            auto hard=sodium::recoverBudget([&]{++calls;return R::eErrorInvalidState;},
                []{return false;},healthy,now,delay,240000);
            if(hard!=R::eErrorInvalidState||calls!=1)return 193;
            waited=0;calls=0;
            auto warning=[&]{++calls;return R::eWarnOutOfVRAM;};
            sodium::recoverBudget(warning,[]{return false;},healthy,now,delay,240000);
            if(calls!=4||waited!=4000)return 194;
            waited=0;calls=0;
            sodium::recoverBudget(warning,healthy,[&]{return waited<2000;},now,delay,240000);
            if(calls||waited!=2000)return 195;
            waited=0;
            sodium::recoverBudget(warning,healthy,healthy,now,delay,240000);
            if(calls!=15||waited>=240000)return 196;
            puts("PASS: deferred VRAM recovery, lost device, sticky warning and time limit");
            puts("PASS: bounded Streamline VRAM retries, persistent warning and hard failure");
        }
        layers::Protection gate{true};
        if(gate.passthrough(true)||!gate.passthrough(false))return 160;
        for(int valid=1;valid<=8;valid++)if(gate.passthrough(true)!=(valid<8))return 161;
        gate.active=false;
        if(gate.passthrough(false))return 162;
        layers::UiHealth health;
        const layers::UiStats invalid{300,5,20,0};
        health.observe(invalid,false);health.observe(invalid,false);
        if(!health.binary||health.unsafe)return 166;
        health.observe(invalid,false);health.observe(invalid,false);
        if(!health.unsafe)return 167;
        for(int sample=0;sample<5;++sample)health.observe({},false);
        if(health.binary||health.unsafe)return 168;
        for(int sample=0;sample<4;++sample)health.observe(sample%2?layers::UiStats{}:invalid,false);
        if(!health.periodic||!health.unsafe)return 169;
        for(int i=0;i<5;++i)health.observe({},false);
        const layers::UiStats full{2290,0,0,0},faint{2290,0,0,1200};
        for(int i=0;i<6;++i){health.observe(full,true);health.observe(faint,false);}
        for(int i=0;i<3;++i)health.observe(full,false);
        if(health.unsafe||health.intervalMs()!=1000)return 176;
        health.observe(full,false);
        if(!health.unsafe||health.intervalMs()!=200)return 177;
        for(int i=0;i<4;++i){
            health.observe({},false);
            if(!health.unsafe||health.intervalMs()!=0)return 178;
        }
        health.observe(full,false);
        for(int i=0;i<4;++i)health.observe({},false);
        if(!health.unsafe)return 179;
        health.observe({},false);
        if(health.unsafe||health.intervalMs()!=1000)return 180;
        for(int i=0;i<12;++i)health.observe({300,0,12,0},false);
        if(!health.unsafe||!health.binary||health.intervalMs()!=200)return 181;
        health={};
        for(int i=0;i<12;++i)health.observe({2304,0,0,0},false,true);
        if(health.unsafe||health.binary||health.wide)return 182;
        for(int i=0;i<4;++i)health.observe({2304,0,12,0},false,true);
        if(!health.unsafe||!health.binary)return 183;
        health={};
        for(int i=0;i<4;++i)health.observe(i%2?layers::UiStats{}:invalid,false,true);
        if(!health.unsafe||!health.periodic)return 184;
        printf("PASS: UI coverage, alternating and persistent errors, five fresh checks to recover\n");
        for(auto mode:{Cadence::LowLatency,Cadence::Balanced,Cadence::Smooth}){
            PairPacing pacing;
            if(pacing.target(mode,12.5f,false)!=0)return 185;
            float midpoint=pacing.target(mode,12.5f,true);
            if(midpoint<5.9f||midpoint>6.25f||PairPacing::remaining(midpoint,2)!=midpoint-2||
               PairPacing::remaining(midpoint,7)!=0)return 186;
            if(pacing.target(mode,23,true)>6.7f||pacing.target(mode,6,true)>3)return 187;
            if(pacing.target(mode,100,true)||pacing.target(mode,NAN,true)||pacing.period)return 188;
            float cap=mode==Cadence::LowLatency?6.f:mode==Cadence::Smooth?10.f:8.f;
            if(pacing.target(mode,33,true)!=cap)return 189;
        }
        puts("PASS: standalone midpoint deadlines, late work, hitches, mode limits and resets");
        for(int fps:{30,60,90,120,144,240,360,480}){
            const float interval=1000.f/fps;
            SubmitBudget budget;
            budget.observe(interval);
            if(budget.spare(interval,0)>0)return 91;
            for(int i=0;i<20;i++)budget.observe(interval*.25f);
            if(budget.spare(interval,interval*.25f)<interval*.4f)return 92;
            if(budget.spare(interval,interval)>0)return 93;
        }
        UnifiedSession s;
        UINT info[4]{};
        {
            auto& e=*s.e;
            auto run=[&](unsigned n,unsigned limit=4){
                while(n--){
                    e.previousPresents=std::min(e.adaptive.level,limit);
                    e.chooseMultiplier((239u<<8)|4,4,32.f);
                }
                return e.adaptive.level;
            };
            adaptiveLoad(&e,40);
            if(run(96)!=4)return 197;
            if(run(40,3)!=3 || run(64,3)!=3)return 198; // no fourth present
            e.adaptiveLoad.store(e.adaptiveLoad.load()-(2500ull<<8));
            if(run(64)!=2)return 199; // expired telemetry
            adaptiveLoad(&e,37);
            pauseUnified(s);
            if(e.adaptiveLoad.load()!=0)return 200;
            s.paused=false;
            e.adaptive={};
            puts("PASS: adaptive GPU headroom, failed uplift, stale load and pause");
        }
        const auto start=GetTickCount64();
        // Never hand an unverified runtime or command list to a D3D11 cast.
        auto& probe=*s.e;
        probe.frameMode=0;
        probe.hasLayers=true;probe.runtime=&s;probe.commands=&probe;
        probe.uiBegin();
        onLateEffects(&probe,&probe,1);
        onDraw(&s,0,3,1,0,0,0);
        probe.closeEvents();
        probe.uiDiffTick(.9f);probe.uiDiffTick(.9f);
        if(!probe.uiWanted())return 117;
        probe.uiDiffTick(.1f);probe.uiDiffTick(.1f);
        probe.uiDiffTick(.1f);probe.uiDiffTick(.1f);
        if(!probe.uiWanted())return 118;
        probe.uiDiffTick(.1f);
        if(probe.uiWanted())return 119;
        probe.hasLayers=false;
        for(int mode=0;mode<3;++mode){
            UnifiedRef ref=std::make_shared<UnifiedSession>();
            auto& d=*ref;
            d.e->useNv=mode==1; d.e->useIntel=mode==2;
            d.shown=true;d.e->frame=6;d.e->realCount=5;d.e->displayCount=10;
            d.e->rendering=true;
            if(unifiedRecover(&ref)!=1||!d.paused||d.shown||unifiedRecover(&ref))return 171;
            auto t=d.drainStarted;
            if(progressStatus(d,info,t+250)!=4||progressStatus(d,info,t+1500)!=-1001)return 172;
            d.e->realCount=6;d.e->displayCount=12;d.e->rendering=false;
            if(progressStatus(d,info,t+1510)!=0||d.paused||d.drainStarted)return 173;
            d.e->displayCount=14;
            if(progressStatus(d,info,t+1520)!=0)return 174;
            d.e->realCount=7;d.e->frame=7;
            if(progressStatus(d,info,t+1530)!=1)return 175;
        }
        printf("PASS: drain, timeout and fresh input gate (FSR / NV / Xe)\n");
        // A plugin blocked the game thread for 782 ms. The first poll after
        // it saw a frame queued a moment ago and reported a dead output.
        for(int mode=0;mode<3;++mode)for(UINT gap:{16u,590u,782u,5000u}){
            UnifiedSession h;
            auto& e=*h.e;
            e.useNv=mode==1;e.useIntel=mode==2;e.initialized=true;h.shown=true;
            auto t=start;
            h.progress=h.inputAt=t;
            for(UINT n=1;n<=60;++n){
                e.frame=n;e.realCount=n;e.displayCount+=4;
                if(progressStatus(h,info,t+=16)!=1)return 176;
            }
            e.frame=61;e.busy=true;
            if(progressStatus(h,info,t+=gap)!=1)return 177;
            // The same frame never completes: still caught on schedule, also
            // when the producer manages to queue one more input meanwhile.
            if(progressStatus(h,info,t+300)!=1)return 178;
            e.frame=62;
            if(progressStatus(h,info,t+599)!=1||progressStatus(h,info,t+601)!=-1001)return 179;
        }
        puts("PASS: game thread hitch is not an output stall, real stalls still time out");
#ifdef SODIUM_DLSSG
        {
            sodium::HostApi host{};
            host.active=[]{return 1;};
            host.pending=[]{return 0;};
            host.begin=[]{return 0;};
            UnifiedSession stream;
            auto& e=*stream.e;
            e.useNv=e.unified=true;
            e.initialized=true;
            e.nv=&host;
            UINT us=0;
            for(int requested:{0,1}){
                if(latencyStart(&e,requested,0,&us)!=0||e.nvReflexSleep.load()!=0)return 180;
            }
            if(e.beginNv()!=0)return 181;
            UINT64 timings[]{0,1};
            nvReflexTiming(&e,timings);
            if((timings[0]&0xfffff)!=1||timings[1])return 186;
            puts("PASS: only the Streamline output worker starts Reflex");
        }
#endif
        UnifiedSession idle;
        idle.e->initialized=true;
        if(progressStatus(idle,info,start+30000)!=0)return 74;
        idle.e->initialized=false;
        if(progressStatus(idle,info,start+40001)!=-1001)return 75;
        UnifiedSession resume;
        resume.e->useNv=true;
        resume.paused=true;
        if(progressStatus(resume,info,start)!=0)return 161;
        resume.e->displayCount=2;resume.e->realCount=1;resume.e->frame=1;
        if(progressStatus(resume,info,start+20)!=1)return 162;
        resume.shown=true;resume.e->busy=true;
        if(progressStatus(resume,info,start+680)!=3)return 163;
        resume.shown=false;
        if(progressStatus(resume,info,start+800)!=0)return 164;
        if(progressStatus(resume,info,start+2600)!=-1001)return 165;
        resume.e->busy=false;
        resume.e->useNv=false;
        auto* original=s.e.get();
        s.e->displayCount=28;
        if(progressStatus(s,info,start)!=1)return 61;
        for(UINT n=1;n<=100;n++){
            auto now=start+60000ull*n;
            s.e->ready=true;
            pauseUnified(s);
            pauseUnified(s);
            if(!s.paused||s.e->ready||!s.e->skipped||s.e.get()!=original)return 62;
            s.e->displayCount+=2; // a queued frame can finish while hidden
            if(progressStatus(s,info,now)!=0||s.paused)return 63;
            s.e->displayCount+=1;
            if(progressStatus(s,info,now+10)!=0)return 64;
            s.e->displayCount+=1;
            if(progressStatus(s,info,now+18)!=0)return 67;
            s.e->realCount=UINT(++s.e->frame);
            if(progressStatus(s,info,now+20)!=1)return 65;
        }
        s.shown=true;
        const auto base=start+6100000;
        ++s.e->frame;s.e->displayCount+=1; // submitted but never completed
        if(progressStatus(s,info,base)!=1)return 68;
        if(progressStatus(s,info,base+621)!=-1001)return 66;
        s.e->realCount=UINT(++s.e->frame);s.e->displayCount+=2;
        if(progressStatus(s,info,base+622)!=1)return 69;
        // No input at all: never a fault, uncover the game after 600 ms.
        if(progressStatus(s,info,base+1300)!=3)return 70;
        s.shown=false;
        if(progressStatus(s,info,base+60000)!=0)return 71;
        s.e->realCount=UINT(++s.e->frame);s.e->displayCount+=1;
        if(progressStatus(s,info,base+60010)!=0)return 72;
        s.e->realCount=UINT(++s.e->frame);s.e->displayCount+=1;
        if(progressStatus(s,info,base+60020)!=1)return 73;
        printf("PASS: 100 focus cycles, stale frame suppression and foreground timeout\n");
        return 0;
    }
    testLegacyDevice=argc>1&&std::string_view(argv[1])=="issue11";
    const bool issue10=argc>1&&std::string_view(argv[1])=="issue10";
    const UINT W=issue10?3840:1920,H=issue10?2160:1080;
    HWND window=CreateWindowExW(WS_EX_NOACTIVATE,L"STATIC",L"Test",WS_POPUP,0,0,W,H,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);
    DXGI_SWAP_CHAIN_DESC d{};d.BufferDesc.Width=W;d.BufferDesc.Height=H;d.BufferDesc.Format=DXGI_FORMAT_R8G8B8A8_UNORM;d.SampleDesc.Count=1;d.BufferCount=2;d.Flags=DXGI_SWAP_CHAIN_FLAG_ALLOW_MODE_SWITCH;d.OutputWindow=window;d.Windowed=TRUE;d.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;
    if(issue10)d.SwapEffect=DXGI_SWAP_EFFECT_FLIP_DISCARD;
    ComPtr<IDXGISwapChain> sc;ComPtr<ID3D11Device> a;ComPtr<ID3D11DeviceContext> ctx;
    unsigned error{};
    const D3D_FEATURE_LEVEL levels[]{D3D_FEATURE_LEVEL_11_1,D3D_FEATURE_LEVEL_11_0};
    CHECK(D3D11CreateDeviceAndSwapChain(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,0,levels,2,D3D11_SDK_VERSION,&d,&sc,&a,nullptr,&ctx));
    ComPtr<ID3D11Texture2D> z,v,back;
    CHECK(sc->GetBuffer(0,IID_PPV_ARGS(&back)));
    D3D11_TEXTURE2D_DESC td{};back->GetDesc(&td);td.Format=DXGI_FORMAT_R24G8_TYPELESS;td.BindFlags=D3D11_BIND_DEPTH_STENCIL;
    bool xe=argc>1&&std::string_view(argv[1])=="xe";
    if(xe){td.Width=1280;td.Height=720;}
    CHECK(a->CreateTexture2D(&td,nullptr,&z));
    td.Format=DXGI_FORMAT_R16G16_FLOAT;td.BindFlags=D3D11_BIND_RENDER_TARGET;
    CHECK(a->CreateTexture2D(&td,nullptr,&v));
    wchar_t path[MAX_PATH];GetFullPathNameW(L"amd_fidelityfx_framegeneration_dx12.dll",MAX_PATH,path,nullptr);
    ComPtr<ID3D11DeviceContext1> ctx1;CHECK(ctx.As(&ctx1));
    ComPtr<ID3D11RenderTargetView> color,motion;
    CHECK(a->CreateRenderTargetView(back.Get(),nullptr,&color));
    const bool plainSync=argc>1&&std::string_view(argv[1])=="sync-plain";
    if(plainSync||(argc>1&&std::string_view(argv[1])=="sync-cost")){
        Engine sync;
        ComPtr<IDXGIDevice> dx;ComPtr<IDXGIAdapter> gpu;
        CHECK(a.As(&dx));CHECK(dx->GetAdapter(&gpu));
        CHECK(D3D12CreateDevice(gpu.Get(),D3D_FEATURE_LEVEL_11_0,IID_PPV_ARGS(&sync.b)));
        ComPtr<ID3D11Device5> dev;CHECK(a.As(&dev));CHECK(ctx.As(&sync.ctx));
        D3D12_COMMAND_QUEUE_DESC q{};
        CHECK(sync.b->CreateCommandQueue(&q,IID_PPV_ARGS(&sync.queue)));
        CHECK(sync.b->CreateFence(0,D3D12_FENCE_FLAG_SHARED,IID_PPV_ARGS(&sync.fence)));
        CHECK(sync.b->CreateFence(0,D3D12_FENCE_FLAG_NONE,IID_PPV_ARGS(&sync.displayFence)));
        HANDLE handle{};
        CHECK(sync.b->CreateSharedHandle(sync.fence.Get(),nullptr,GENERIC_ALL,nullptr,&handle));
        CHECK(dev->OpenSharedFence(handle,IID_PPV_ARGS(&sync.sharedFence)));CloseHandle(handle);
        back->GetDesc(&td);td.MiscFlags=D3D11_RESOURCE_MISC_SHARED_NTHANDLE|D3D11_RESOURCE_MISC_SHARED;
        td.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_UNORDERED_ACCESS;
        ComPtr<ID3D11Texture2D> image;CHECK(a->CreateTexture2D(&td,nullptr,&image));
        ComPtr<IDXGIResource1> resource;CHECK(image.As(&resource));
        CHECK(resource->CreateSharedHandle(nullptr,DXGI_SHARED_RESOURCE_READ|DXGI_SHARED_RESOURCE_WRITE,nullptr,&handle));
        ComPtr<ID3D12Resource> source,out;
        CHECK(sync.b->OpenSharedHandle(handle,IID_PPV_ARGS(&source)));CloseHandle(handle);
        D3D12_HEAP_PROPERTIES heap{};heap.Type=D3D12_HEAP_TYPE_READBACK;
        D3D12_RESOURCE_DESC desc{};desc.Dimension=D3D12_RESOURCE_DIMENSION_BUFFER;
        desc.Width=256;desc.Height=desc.DepthOrArraySize=desc.MipLevels=desc.SampleDesc.Count=1;
        desc.Layout=D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
        CHECK(sync.b->CreateCommittedResource(&heap,D3D12_HEAP_FLAG_NONE,&desc,D3D12_RESOURCE_STATE_COPY_DEST,nullptr,IID_PPV_ARGS(&out)));
        CHECK(sync.b->CreateCommandAllocator(q.Type,IID_PPV_ARGS(&sync.allocators[0])));
        CHECK(sync.b->CreateCommandList(0,q.Type,sync.allocators[0].Get(),nullptr,IID_PPV_ARGS(&sync.cmd)));
        heap.Type=D3D12_HEAP_TYPE_DEFAULT;
        auto full=source->GetDesc();full.Flags=D3D12_RESOURCE_FLAG_NONE;
        ComPtr<ID3D12Resource> local;
        CHECK(sync.b->CreateCommittedResource(&heap,D3D12_HEAP_FLAG_NONE,&full,D3D12_RESOURCE_STATE_COPY_DEST,nullptr,IID_PPV_ARGS(&local)));
        CHECK(sync.cmd->Close());
        D3D12_RESOURCE_BARRIER barrier{};
        barrier.Transition={local.Get(),0,D3D12_RESOURCE_STATE_COPY_DEST,D3D12_RESOURCE_STATE_COPY_SOURCE};
        D3D12_TEXTURE_COPY_LOCATION dst{},src{};
        dst.pResource=out.Get();dst.Type=D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
        dst.PlacedFootprint.Footprint={td.Format,1,1,1,256};
        src.pResource=local.Get();src.Type=D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        D3D12_BOX pixel{0,0,0,1,1,1};

        ID3D12CommandList* lists[]={sync.cmd.Get()};
        void* mapped{};CHECK(out->Map(0,nullptr,&mapped));
        double producer[2]{},copy[2]{};
        ComPtr<ID3D12Fence> delay;
        if(plainSync){
            sync.useNv=sync.plainOutput=true;
            CHECK(sync.b->CreateFence(0,D3D12_FENCE_FLAG_NONE,IID_PPV_ARGS(&delay)));
        }
        for(UINT i=1;i<=(plainSync?120:1200);i++){
            heartbeat=GetTickCount64();tick=i;
            int mode=(i/50)%2;
            const float clear[]={0,0,0,1};ctx->ClearRenderTargetView(color.Get(),clear);
            ctx->CopyResource(image.Get(),back.Get());
            D3D11_BOX box{0,0,0,1,1,1};ctx->UpdateSubresource(image.Get(),0,&box,&i,4,0);
            CHECK(sync.ctx->Signal(sync.sharedFence.Get(),plainSync?2*i-1:i));ctx->Flush();
            auto start=steady_clock::now();
            CHECK(sync.allocators[0]->Reset());
            CHECK(sync.cmd->Reset(sync.allocators[0].Get(),nullptr));
            sync.cmd->CopyResource(local.Get(),source.Get());
            sync.cmd->ResourceBarrier(1,&barrier);
            sync.cmd->CopyTextureRegion(&dst,0,0,0,&src,&pixel);
            std::swap(barrier.Transition.StateBefore,barrier.Transition.StateAfter);
            sync.cmd->ResourceBarrier(1,&barrier);
            std::swap(barrier.Transition.StateBefore,barrier.Transition.StateAfter);
            if(plainSync){
                CHECK(sync.cmd->Close());
                // Stall the copy queue periodically. Inspect the pixel at
                // the exact point where a proxy could consume the buffer.
                std::thread unblock;
                if(i%10==1){
                    CHECK(sync.queue->Wait(delay.Get(),i));
                    unblock=std::thread([&,i]{Sleep(8);delay->Signal(i);});
                }
                int rc=sync.submitBackBuffer(i);
                const auto done=sync.displayFence->GetCompletedValue();
                const bool ready=!rc&&done==2*i-1&&*static_cast<volatile UINT*>(mapped)==i;
                if(unblock.joinable())unblock.join();
                CHECK(sync.queue->Signal(sync.displayFence.Get(),2*i));
                if(sync.awaitInput(sync.displayFence.Get(),2*i))return 195;
                if(!ready){printf("FAIL plain frame %u, copy fence %llu, rc %d\n",i,done,rc);return 196;}
                continue;
            }
            if(mode&&sync.fence->GetCompletedValue()<i){
                if(sync.queueInputCopy(i,sync.allocators[0].Get()))return 166;
            }
            if(sync.awaitInput(sync.fence.Get(),i))return 163;
            auto midpoint=steady_clock::now();
            CHECK(sync.cmd->Close());
            if(!mode)CHECK(sync.queue->Wait(sync.fence.Get(),i));
            sync.queue->ExecuteCommandLists(1,lists);
            CHECK(sync.queue->Signal(sync.displayFence.Get(),i));
            if(sync.awaitInput(sync.displayFence.Get(),i))return 164;
            auto end=steady_clock::now();
            if(*static_cast<volatile UINT*>(mapped)!=i)return 165;
            if(i>200){
                producer[mode]+=duration<double,std::micro>(midpoint-start).count();
                copy[mode]+=duration<double,std::micro>(end-midpoint).count();
            }
        }
        out->Unmap(0,nullptr);
        if(plainSync){puts("PASS: 120 plain proxy frames, including 12 delayed copies, ready before Present");return 0;}
        for(int k=0;k<2;k++)printf("PASS %s producer %.2f copy %.2f us, 500 verified frames\n",k?"overlap":"serial",producer[k]/500,copy[k]/500);
        return 0;
    }
    if(argc>1&&std::string_view(argv[1])=="ui-state"){
        if(PlateMotion::supports(DXGI_FORMAT_R16G16B16A16_FLOAT))return 225;
        for(auto format:{DXGI_FORMAT_R8G8B8A8_UNORM,DXGI_FORMAT_R10G10B10A2_UNORM}){
            heartbeat=GetTickCount64();
            if(int rc=testPlateFormat(a.Get(),ctx.Get(),format))return rc;
        }
        heartbeat=GetTickCount64();
        {
            Engine sync;
            ComPtr<ID3D12Fence> inputReady,copyReady;
            CHECK(D3D12CreateDevice(nullptr,D3D_FEATURE_LEVEL_11_0,IID_PPV_ARGS(&sync.b)));
            CHECK(sync.b->CreateFence(0,D3D12_FENCE_FLAG_NONE,IID_PPV_ARGS(&inputReady)));
            CHECK(sync.b->CreateFence(0,D3D12_FENCE_FLAG_NONE,IID_PPV_ARGS(&copyReady)));
            for(UINT64 id=1;id<=6;id++){
                const auto target=id*2-1;
                std::thread signal([&]{
                    Sleep(2);inputReady->Signal(target);
                    Sleep(2);copyReady->Signal(target);
                });
                int rc=sync.awaitInput(inputReady.Get(),target);
                bool first=inputReady->GetCompletedValue()==target;
                int copied=sync.awaitInput(copyReady.Get(),target);
                bool second=copyReady->GetCompletedValue()==target;
                signal.join();
                if(rc||copied||!first||!second||sync.awaitInput(copyReady.Get(),target))return 162;
            }
            puts("PASS: producer and back-buffer readiness across two slot rotations");
            sync.fence=inputReady;
            SetEvent(sync.completed);
            std::thread signal([&]{Sleep(2);inputReady->Signal(13);});
            bool ready=sync.wait(13)&&inputReady->GetCompletedValue()==13;
            signal.join();
            if(!ready||!sync.wait(13)||!sync.wait(0))return 163;
            puts("PASS: standalone allocator reuse rejects stale completion events");
        }
        Engine probe;
        CHECK(a.As(&probe.a));CHECK(ctx.As(&probe.ctx));
        probe.ready=true;probe.W=W;probe.H=H;
        td.Format=DXGI_FORMAT_R8G8B8A8_UNORM;
        {
            ComPtr<ID3D11Texture2D> read;
            auto staging=td;
            staging.Usage=D3D11_USAGE_STAGING;staging.BindFlags=staging.MiscFlags=0;
            staging.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
            CHECK(a->CreateTexture2D(&staging,nullptr,&read));
            for(UINT slot:{0u,3u}){
                CHECK(a->CreateTexture2D(&td,nullptr,&probe.input[slot].image));
                UINT code=slot?0xb5a3:0xa5a3;
                probe.stampOrder(slot,code);
                ctx->CopyResource(read.Get(),probe.input[slot].image.Get());
                D3D11_MAPPED_SUBRESOURCE m{};
                CHECK(ctx->Map(read.Get(),0,D3D11_MAP_READ,0,&m));
                for(UINT row=0;row<2;row++){
                    auto p=reinterpret_cast<const UINT*>(static_cast<const BYTE*>(m.pData)+(11+row*6)*m.RowPitch);
                    UINT actual=0;
                    for(UINT i=0;i<16;i++)actual=2*actual+(p[W/2+8+i*8]==0xffffffff);
                    if(actual!=(row?(code^65535):code))return 160;
                }
                ctx->Unmap(read.Get(),0);
            }
            puts("PASS: frame order color and overlay tags");
            // Simulate the SDK reading its previous input while D3D11 is
            // producing the next one. Both slots must still carry their IDs.
            for(bool protect:{false,true}){
                Engine ring{};
                ring.testHistory=protect;
                ring.W=W;ring.H=H;
                CHECK(ctx.As(&ring.ctx));
                for(auto set:{ring.input,ring.work,ring.historySlot})
                    CHECK(a->CreateTexture2D(&td,nullptr,&set[3].image));
                ring.stampOrder(3,0xb000|940);
                ring.takeFrame();
                auto previous=ring.work[3].image;
                ring.stampOrder(3,0xb000|941);
                ring.takeFrame();
                ring.stampOrder(3,0xb000|942);
                for(auto image:{previous.Get(),ring.work[3].image.Get()}){
                    ctx->CopyResource(read.Get(),image);
                    D3D11_MAPPED_SUBRESOURCE m{};
                    CHECK(ctx->Map(read.Get(),0,D3D11_MAP_READ,0,&m));
                    auto p=reinterpret_cast<const UINT*>(static_cast<const BYTE*>(m.pData)+11*m.RowPitch);
                    UINT actual=0;
                    for(UINT i=0;i<16;i++)actual=2*actual+(p[W/2+8+i*8]==0xffffffff);
                    ctx->Unmap(read.Get(),0);
                    const UINT expected=image==previous.Get()?(protect?940:942):941;
                    if(actual!=(0xb000|expected))return 161;
                }
                printf("PASS: previous/current under producer overlap: %u/941, history=%d\n",protect?940:942,protect);
            }
        }
        CHECK(a->CreateTexture2D(&td,nullptr,&probe.input[5].image));
        ctx->OMSetRenderTargets(1,color.GetAddressOf(),nullptr);
        if(probe.saveBound(sc.Get(),v.Get())!=0||probe.saveBound(sc.Get(),back.Get())!=1||!probe.gotScene)return 158;
        if(probe.saveBound(sc.Get(),back.Get())!=0)return 159;
        return testUiState(a.Get(),ctx.Get(),color.Get(),W,H);
    }
    CHECK(a->CreateRenderTargetView(v.Get(),nullptr,&motion));
    buffer=back.Get();
    float bg[4]={.1f,.2f,.3f,1.f};
    if(argc>1 && std::string_view(argv[1])=="source-only"){
        for(int i=0;i<120;++i){
            heartbeat=GetTickCount64();
            ctx->ClearRenderTargetView(color.Get(),bg);
            CHECK(sc->Present(0,0));
            Sleep(10);
        }
        return 0;
    }
    if(argc>1 && std::string_view(argv[1])=="mouse"){
        RECT rect{20,20,84,84};
        auto owner=CreateWindowExW(WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW,L"BUTTON",L"",WS_POPUP,
            20,20,64,64,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);
        if(!owner)return 31;
        SetWindowPos(owner,HWND_TOPMOST,0,0,0,0,SWP_NOMOVE|SWP_NOSIZE|SWP_NOACTIVATE|SWP_SHOWWINDOW);
        auto popup=makeComboWindow(owner,rect);
        if(!popup)return 32;
        ComPtr<IDXGIFactory2> factory;
        CHECK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
        DXGI_SWAP_CHAIN_DESC1 desc{};
        desc.Width=desc.Height=64;desc.Format=DXGI_FORMAT_R8G8B8A8_UNORM;
        desc.SampleDesc.Count=1;desc.BufferCount=3;
        desc.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;desc.SwapEffect=DXGI_SWAP_EFFECT_FLIP_DISCARD;
        ComPtr<IDXGISwapChain1> test;
        CHECK(factory->CreateSwapChainForHwnd(a.Get(),popup,&desc,nullptr,nullptr,&test));
        ShowWindow(popup,SW_SHOWNOACTIVATE);
        CHECK(test->Present(0,0));
        int passed=0;
        for(int y=24;y<84;y+=8)for(int x=24;x<84;x+=8)
            passed+=mousePasses(owner,popup,{x,y});
        printf("mouse targets %d/64, enabled %d, hit %lld\n",passed,IsWindowEnabled(popup),
            (long long)SendMessageW(popup,WM_NCHITTEST,0,MAKELPARAM(32,32)));
        UnifiedSession moved;
        moved.popup=popup;moved.bounds=rect;moved.shown=true;
        RECT next{110,100,174,164};
        if(!SetWindowPos(owner,nullptr,110,100,0,0,SWP_NOSIZE|SWP_NOZORDER|SWP_NOACTIVATE))return 34;
        if(trackWindow(moved,next)!=0)return 35;
        RECT actual{};
        if(!GetWindowRect(popup,&actual)||!EqualRect(&actual,&next))return 36;
        CHECK(test->Present(0,0));
        if(!mousePasses(owner,popup,{140,130}))return 37;
        next.right+=32;
        if(trackWindow(moved,next)!=-1005||!moved.paused||IsWindowVisible(popup))return 38;
        printf("PASS: moved flip surface, click-through and resize suspension\n");
        moved.popup=nullptr;
        test.Reset();DestroyWindow(popup);DestroyWindow(owner);
        return passed==64?0:33;
    }
    bool coldIntel=argc>1&&std::string_view(argv[1])=="cold-intel";
    bool toggleIntel=coldIntel||(argc>1&&std::string_view(argv[1])=="toggle-intel");
    bool cold=coldIntel||(argc>1&&std::string_view(argv[1])=="cold-flip");
    bool toggle=issue10||testLegacyDevice||cold||toggleIntel||(argc>1&&std::string_view(argv[1])=="toggle");
    if(toggle || (argc>1 && std::string_view(argv[1])=="handoff")){
        // Keep both popups hidden. Exercise actual DX12 shutdown and DX11
        // submission on the same game device without taking desktop focus.
        RECT rect{0,0,LONG(W),LONG(H)};
        auto pump=[]{
            MSG msg;
            while(PeekMessageW(&msg,nullptr,0,0,PM_REMOVE)){
                TranslateMessage(&msg);DispatchMessageW(&msg);
            }
        };
        // #11 needs an external ReShade host next to Combo.exe. A game
        // Present must run its overlay, but no SDK output should run another.
        if(testLegacyDevice){
            if(!layers::connect(sc.Get()))return 228;
            gameThread=GetCurrentThreadId();
            auto add=reinterpret_cast<void(*)(UINT,void*)>(GetProcAddress(layers::host,"ReShadeRegisterEvent"));
            if(!add)return 229;
            add(75,reinterpret_cast<void*>(&observeRuntime));
        }
        for(int cycle=0;cycle<5;cycle++){
            auto ref=new UnifiedRef(std::make_shared<UnifiedSession>());
            auto& s=**ref;
            if(toggleIntel){
                s.e->useIntel=true;
                GetFullPathNameW(L"..\\XeSS\\bin\\libxess_fg.dll",MAX_PATH,path,nullptr);
                for(int i=0;i<16;i+=5)s.e->camera[i]=s.e->camera[16+i]=1;
            }
            if(issue10||testLegacyDevice)s.e->hasLayers=layers::connect(sc.Get());
            HWND popup=s.popup=makeComboWindow(window,rect);
            if(!popup)return 70;
            CHECK(launchUnified(*ref,a.Get(),W,H,path));
            auto e=s.e.get();
            if(cold){
                for(int i=0;i<600&&e->realCount<80;i++){
                    pump();
                    ctx->ClearRenderTargetView(color.Get(),bg);
                    int rc=unifiedPlain(e,sc.Get());
                    if(rc<0||e->fault){printf("plain failed %d / %d\n",rc,int(e->fault));return 82;}
                    CHECK(sc->Present(0,0));
                    Sleep(6);
                }
                printf("cold Flip: real %u generated %u presented %u\n",e->realCount.load(),e->generatedCount.load(),e->displayCount.load());
                if(e->realCount<80||e->generatedCount||e->displayCount<75)return 83;
            }
            for(int i=0;i<500;i++){
                pump();
                if(e->fault)return 71;
                ctx->ClearRenderTargetView(color.Get(),bg);
                if(toggleIntel&&e->startLatency(true,false)<0)return 95;
                int rc=e->capture(z.Get(),v.Get(),W,H,0,0,W,H,false);
                if(!rc&&unifiedSubmit(e,sc.Get())!=1)return 72;
                CHECK(sc->Present(0,0));
                if(!rc&&e->generatedCount>=5)break;
                Sleep(5);
            }
            if(e->generatedCount<5)return 73;
            if(toggle){
                auto chain=e->chain.Get();
                for(int pass=0;pass<(issue10&&cycle%2==0?1:2);pass++){
                    bool plain=pass==0;
                    auto before=e->realCount.load();
                    UINT baseline=0,staged=0,overlays=0;
                    for(int i=0;i<300&&e->realCount<before+32;i++){
                        if(issue10)heartbeat=GetTickCount64();
                        pump();
                        ctx->ClearRenderTargetView(color.Get(),bg);
                        int rc=0;
                        if(toggleIntel&&e->startLatency(!plain,false)<0)return 95;
                        bool submit=plain||!e->capture(z.Get(),v.Get(),W,H,0,0,W,H,false);
                        if(submit&&!plain)e->saveScene(sc.Get());
                        // Mirror PresentCore: hold the layer scope around a real
                        // game-chain Present, submit, and close it before retiring.
                        bool layers=(issue10||testLegacyDevice)&&submit&&e->beginLayers(sc.Get(),plain,true);
                        if(layers){
                            stageLayers(0);
                            CHECK(sc->Present(0,0));
                            int status=stageLayers(1);
                            if(status<1){stageLayers(2);return 226;}
                            staged++;
                            overlays+=status>=2;
                        }
                        if(submit)rc=plain?unifiedPlain(e,sc.Get()):unifiedSubmit(e,sc.Get());
                        if(layers)stageLayers(2);
                        if(rc<0||e->fault){printf("fault %d rc %d\n",int(e->fault),rc);return 79;}
                        if(!layers)CHECK(sc->Present(0,0));
                        Sleep(6);
                        if(!baseline&&e->realCount>=before+6)baseline=e->generatedCount;
                    }
                    if(issue10){
                        printf("layers connected=%d staged=%u overlays=%u\n",int(e->hasLayers),staged,overlays);
                        if((e->hasLayers&&!staged)||layers::current.source)return 227;
                    }
                    printf("pass %d: real %u generated after warmup %u\n",pass,e->realCount-before,e->generatedCount-baseline);
                    if(e->realCount<before+32||!baseline||chain!=e->chain.Get()||
                        (plain?e->generatedCount!=baseline:e->generatedCount<=baseline))return 80;
                }
            }
            HANDLE worker=unifiedCloseAsync(ref);
            if(!worker)return 74;
            auto start=GetTickCount64();
            while(WaitForSingleObject(worker,0)!=WAIT_OBJECT_0){
                if(GetTickCount64()-start>3000)return 75;
                pump();
                CHECK(sc->Present(0,0));
                Sleep(5);
            }
            CloseHandle(worker);
            pump();
            if(IsWindow(popup))return 76;
            if(testLegacyDevice){
                // Switch from the visible output to FSR compatibility mode
                // on the same D3D11 swap chain, then back to native.
                UnifiedRef* standalone=nullptr;
                Engine* fg=nullptr;
                CHECK(standaloneOpenColor(&standalone,&fg,z.Get(),path,sc.Get(),nullptr));
                int pairs=0;
                for(int i=0;i<400&&pairs<10;i++){
                    heartbeat=GetTickCount64();
                    pump();
                    ctx->ClearRenderTargetView(color.Get(),bg);
                    int rc=fg->capture(z.Get(),v.Get(),W,H,0,0,W,H,false);
                    if(rc<0)return 230;
                    if(!rc){
                        if(!fg->recorded||fg->saveScene(sc.Get())!=1)return 231;
                        int presented=fg->present(sc.Get(),true);
                        if(presented<0)return 232;
                        pairs+=presented==2;
                    }
                    CHECK(sc->Present(0,0));
                    Sleep(8);
                }
                auto handle=unifiedCloseAsync(standalone);
                if(!handle||pairs!=10)return 233;
                auto end=GetTickCount64()+3000;
                while(WaitForSingleObject(handle,0)!=WAIT_OBJECT_0){
                    if(GetTickCount64()>end)return 234;
                    pump();Sleep(2);
                }
                CloseHandle(handle);
                CHECK(sc->Present(0,0));
                printf("#11 cycle %d: game callbacks %u, secondary callbacks %u, FSR pairs %d\n",
                       cycle,gameEffects.load(),secondaryEffects.load(),pairs);
                if(!gameEffects.exchange(0)||secondaryEffects)return 235;
                heartbeat=GetTickCount64();
                continue;
            }
            if(issue10){
                // A ratio change rebuilds the game targets even at unchanged output size.
                // The old popup and worker must both be gone before the first resize.
                buffer=nullptr;
                color.Reset();
                back.Reset();
                ctx->ClearState();
                CHECK(sc->ResizeBuffers(2,W,H,d.BufferDesc.Format,d.Flags));
                CHECK(sc->GetBuffer(0,IID_PPV_ARGS(&back)));
                CHECK(a->CreateRenderTargetView(back.Get(),nullptr,&color));
                buffer=back.Get();
                for(int i=0;i<3;i++){
                    ctx->ClearRenderTargetView(color.Get(),bg);
                    CHECK(sc->Present(0,0));
                    pump();
                }
                printf("PASS: #10 cycle %d %s worker exited, popup destroyed, 4K resize and 3 native presents\n",
                       cycle,cycle%2?"FG":"Flip");
            }
            CHECK(sc->Present(0,0));
            if(toggle){heartbeat=GetTickCount64();continue;}
            Borderless next;
            CHECK(next.init(sc.Get(),d,rect));
            int accepted=0;
            for(int i=0;i<40;i++){
                auto result=next.submit(back.Get());
                if(FAILED(result))return 77;
                accepted+=result==S_OK;
                CHECK(sc->Present(0,0));
                Sleep(4);
            }
            if(!accepted)return 78;
            heartbeat=GetTickCount64();
            printf("handoff %d: Flip accepted %d/40\n",cycle+1,accepted);
        }
        if(testLegacyDevice){
            auto remove=reinterpret_cast<void(*)(UINT,void*)>(GetProcAddress(layers::host,"ReShadeUnregisterEvent"));
            remove(75,reinterpret_cast<void*>(&observeRuntime));
            layers::detach();
            puts("PASS: #11 single ReShade runtime through Flip, FG, compatibility and native output");
        }
        return 0;
    }
    if(argc>1 && std::string_view(argv[1])=="stall"){
        simulateStall=true;
        auto ref=new UnifiedRef(std::make_shared<UnifiedSession>());
        auto& s=**ref;
        s.popup=CreateWindowExW(WS_EX_NOACTIVATE,L"STATIC",L"FG",WS_POPUP,0,0,W,H,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);
        CHECK(launchUnified(*ref,a.Get(),W,H,path));
        auto e=s.e.get();
        UINT info[4]{};
        int skipped=0;
        std::weak_ptr<UnifiedSession> weak=*ref;
        for(int i=0;i<600;i++){
            heartbeat=GetTickCount64();tick=i;
            int poll=progressStatus(s,info,GetTickCount64());
            if(poll==1)s.shown=true;
            if(poll==-1001){
                auto start=steady_clock::now();
                HANDLE worker=unifiedCloseAsync(ref);
                double ms=duration<double,std::milli>(steady_clock::now()-start).count();
                printf("watchdog: skipped=%d phase=%u close=%.3f ms\n",skipped,info[3],ms);
                if(!worker)return 27;
                DWORD result=WaitForSingleObject(worker,1500);
                CloseHandle(worker);
                if(result!=WAIT_OBJECT_0)return 28;
                printf("async cleanup: %d\n",int(weak.expired()));
                return weak.expired()&&skipped>30&&ms<100?0:26;
            }
            if(poll<0)return 21;
            ctx->ClearRenderTargetView(color.Get(),bg);
            auto rc=e->capture(z.Get(),v.Get(),W,H,0,0,W,H,false);
            if(rc==2)skipped++;
            if(!rc&&unifiedSubmit(e,sc.Get())!=1)return 22;
            CHECK(sc->Present(0,0));
            Sleep(8);
        }
        return 25;
    }
    if(argc>1){
        Session* sr=nullptr;
        wchar_t intel[MAX_PATH];GetFullPathNameW(L"..\\XeSS\\bin\\libxess.dll",MAX_PATH,intel,nullptr);
        ComPtr<ID3D11Texture2D> low;
        ComPtr<ID3D11ShaderResourceView> scene;
        ComPtr<ID3D11RenderTargetView> sceneTarget;
        if(xe){
            td.Format=DXGI_FORMAT_R8G8B8A8_UNORM;td.BindFlags=D3D11_BIND_RENDER_TARGET|D3D11_BIND_SHADER_RESOURCE;
            CHECK(a->CreateTexture2D(&td,nullptr,&low));
            CHECK(a->CreateShaderResourceView(low.Get(),nullptr,&scene));
            CHECK(a->CreateRenderTargetView(low.Get(),nullptr,&sceneTarget));
        }
        const std::string_view mode(argv[1]);
        const bool offscreen=mode=="offscreen-history"||mode=="offscreen"||mode=="offscreen-intel";
        const bool hudProbe=mode=="hud-probe"||mode=="hud-probe-intel";
        const bool dualTest=mode=="dual";
        const bool protect=mode=="protect"||mode=="protect-intel";
        const bool candidate=mode=="candidate";
        fsrUiMode(dualTest?0:2); // Existing mask tests explicitly exercise separate composition.
        const bool glass=mode=="glass";
        const bool limited=mode=="layers-limited";
        const bool observe=mode=="layers-probe";
        const bool replay=mode=="layers-native-history"||mode=="layers-native"||limited;
        bool fx=observe||replay||mode=="layers-history"||mode=="layers"||mode=="layers-intel";
        if(fx&&!layers::connect(sc.Get())){printf("ReShade not registered\n");return 101;}
        if(fx){
            auto event=reinterpret_cast<void(*)(UINT,void*)>(GetProcAddress(layers::host,"ReShadeRegisterEvent"));
            if(!event)return 105;
            event(75,reinterpret_cast<void*>(&simulateLateUi));
        }
        ComPtr<ID3D11VertexShader> hudVs;
        ComPtr<ID3D11PixelShader> hudPs;
        ComPtr<ID3D11BlendState> hudBlend;
        ComPtr<ID3D11DepthStencilView> hudDepth;
        ComPtr<ID3D11DepthStencilState> readOnly;
        ComPtr<ID3D11RasterizerState> clipped;
        if(observe){
            D3D11_DEPTH_STENCIL_VIEW_DESC view{};view.Format=DXGI_FORMAT_D24_UNORM_S8_UINT;view.ViewDimension=D3D11_DSV_DIMENSION_TEXTURE2D;
            CHECK(a->CreateDepthStencilView(z.Get(),&view,&hudDepth));
            D3D11_DEPTH_STENCIL_DESC state{};state.DepthFunc=D3D11_COMPARISON_ALWAYS;
            CHECK(a->CreateDepthStencilState(&state,&readOnly));
            D3D11_RASTERIZER_DESC raster{};
            raster.FillMode=D3D11_FILL_SOLID;raster.CullMode=D3D11_CULL_NONE;raster.ScissorEnable=TRUE;
            CHECK(a->CreateRasterizerState(&raster,&clipped));
        }
        if(replay||observe){
            const char shaders[]=R"(
                float4 vs(uint id:SV_VertexID):SV_Position{
                    return float4(id==2?3:-1,id==1?3:-1,0,1);
                }
                float4 ps(float4 p:SV_Position):SV_Target{
                    return p.x>500?float4(.6,.4,.2,.25):float4(.6,.4,.2,1);
                }
            )";
            ComPtr<ID3DBlob> vs,ps;
            CHECK(D3DCompile(shaders,sizeof(shaders)-1,nullptr,nullptr,nullptr,"vs","vs_5_0",0,0,&vs,nullptr));
            CHECK(D3DCompile(shaders,sizeof(shaders)-1,nullptr,nullptr,nullptr,"ps","ps_5_0",0,0,&ps,nullptr));
            CHECK(a->CreateVertexShader(vs->GetBufferPointer(),vs->GetBufferSize(),nullptr,&hudVs));
            CHECK(a->CreatePixelShader(ps->GetBufferPointer(),ps->GetBufferSize(),nullptr,&hudPs));
            D3D11_BLEND_DESC blend{};auto& r=blend.RenderTarget[0];
            r.BlendEnable=true;r.SrcBlend=r.SrcBlendAlpha=D3D11_BLEND_SRC_ALPHA;
            r.DestBlend=r.DestBlendAlpha=D3D11_BLEND_INV_SRC_ALPHA;
            r.BlendOp=r.BlendOpAlpha=D3D11_BLEND_OP_ADD;r.RenderTargetWriteMask=15;
            CHECK(a->CreateBlendState(&blend,&hudBlend));
        }
        bool cadenceTest=mode=="cadence"||mode=="cadence40"||mode=="cadence-intel";
        bool bench=mode=="bench"||cadenceTest;
        int periodMs=mode=="cadence40"?25:10;
        const int profiles[]={3,0,1,2,2,1,0,3};
        bool focus=mode=="focus-fsr"||mode=="focus-intel";
        for(int cycle=0;cycle<(mode=="mfg"?5:replay||protect||observe?1:candidate?2:cadenceTest?8:bench?4:3);cycle++){
            int passed=0;
            serialTest=!cadenceTest&&bench&&(cycle==0||cycle==3);
            legacyPacing=cadenceTest&&profiles[cycle]==3;
            for(auto& t:timings)t=0;
            peakPending=0;
            AntiProbe probe;
            UnifiedSession session;
            auto e=session.e.get();
            e->hasLayers=fx;
            e->testHistory=mode=="history"||mode=="offscreen-history"||mode=="layers-history"||mode=="layers-native-history";
            e->useIntel=mode=="mfg"||mode=="offscreen-intel"||mode=="marker-gap"||mode=="hud-probe-intel"||mode=="layers-intel"||mode=="intel"||mode=="focus-intel"||mode=="cadence-intel";
            if(mode=="protect-intel")e->useIntel=true;
            if(cadenceTest)setCadence(e,profiles[cycle]);
            if(e->useIntel){
                GetFullPathNameW(L"..\\XeSS\\bin\\libxess_fg.dll",MAX_PATH,path,nullptr);
                if(mode=="mfg"&&cycle!=2){
                    GetFullPathNameW(L"..\\XeMfg\\libxess_fg.dll",MAX_PATH,path,nullptr);
                    e->intel.requested=cycle==1?3:4;
                }
                for(int j=0;j<32;j+=5)if(j<16)e->camera[j]=e->camera[16+j]=1;
            }
            e->unified=true;e->window=makeComboWindow(window,RECT{0,0,LONG(W),LONG(H)});
            HWND out=e->window;
            e->worker=std::thread([=]{e->run(a.Get(),path,W,H);});
            struct StopOnFailure {
                UnifiedSession& session;
                ~StopOnFailure(){if(session.e)release(session.e.release());}
            } stopOnFailure{session};
            ComPtr<ID3D11Texture2D> sceneColor;
            ComPtr<ID3D11RenderTargetView> sceneView;
            if(offscreen){
                D3D11_TEXTURE2D_DESC sd{};back->GetDesc(&sd);
                sd.Format=cycle==0?DXGI_FORMAT_R8G8B8A8_UNORM:DXGI_FORMAT_B8G8R8A8_UNORM;
                sd.BindFlags=D3D11_BIND_RENDER_TARGET;sd.MiscFlags=0;
                CHECK(a->CreateTexture2D(&sd,nullptr,&sceneColor));
                CHECK(a->CreateRenderTargetView(sceneColor.Get(),nullptr,&sceneView));
            }
            int saved=0;
            int pairs=0,overlays=0;
            int accepted=0,backpressure=0,lastBadge=-1;
            while(!e->initialized&&!e->fault)Sleep(1);
            if(mode=="anti-test"&&e->initialized){
                e->amdAdapter=true;e->anti.m_pAntiLagAPI=&probe;e->antiReady=true;
            }
            benchStart=steady_clock::now();
            auto timer=CreateWaitableTimerExW(nullptr,nullptr,CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,TIMER_ALL_ACCESS);
            bool recovering=false;
            int resumed=0;
            for(int i=0;i<(periodMs==25?140:260);i++){
                if(mode=="mfg"&&cycle==3&&(i==80||i==180))xeOptions(e,i==80?3:4,0);
                heartbeat=GetTickCount64();tick=i;stage=e->phase.load();
                if(focus){
                    if(i==80||i==180){
                        pauseUnified(session);
                        Sleep(750); // longer than the normal 600 ms foreground watchdog
                        recovering=true;
                    }
                    UINT info[4]{};
                    int state=progressStatus(session,info,GetTickCount64());
                    if(state<0||((i==80||i==180)&&state!=0)){resumed=-1;break;}
                    if(recovering&&state==1){resumed++;recovering=false;}
                }
                MSG m{};
                while(PeekMessageW(&m,nullptr,0,0,PM_REMOVE)){TranslateMessage(&m);DispatchMessageW(&m);}
                ctx->ClearRenderTargetView(color.Get(),bg);
                ctx->ClearRenderTargetView(motion.Get(),bg);
                if(xe){
                    ctx->ClearRenderTargetView(sceneTarget.Get(),bg);
                    ctx->OMSetRenderTargets(1,color.GetAddressOf(),nullptr);
                    ctx->PSSetShaderResources(0,1,scene.GetAddressOf());
                    int status=replaceSpatial(&sr,intel,z.Get(),v.Get(),back.Get(),1280,720,i==0);
                    if(status==1){Sleep(10);--i;continue;}
                    if(status==2){Sleep(3);continue;}
                    if(status){printf("spatial failed %d\n",status);return 51;}
                }
                if(mode=="anti-test"&&e->startLatency(true,true)<0)return 97;
                if(mode=="marker-gap"&&i==55){
                    while(e->busy)Sleep(1);
                    auto id=e->nextMarker;
                    if(e->capture(z.Get(),v.Get(),W,H,0,0,W,H,false)!=2||e->nextMarker!=id||e->ready)return 108;
                    printf("Missing marker skipped at %u, next sleep %u\n",id,id+1);
                    continue;
                }
                if(e->useIntel&&e->startLatency(true,false)<0)return 95;
                if(dualTest)fsrUiMode(cycle==0?0:cycle==1?1:(i/60)%2?2:1);
                auto rc=e->capture(z.Get(),v.Get(),xe?1280:W,xe?720:H,0,0,W,H,i==180);
                if(rc<0){printf("failed %d %x phase %d\n",rc,detail(e),stage.load());return 16;}
                if(rc==0){
                    if(replay&&i>=160){
                        float ungraded[]={.7f,.6f,.5f,1};
                        ctx->ClearRenderTargetView(color.Get(),ungraded);
                    }
                    // Drop a pair of HUD captures mid-session to exercise XeFG
                    // recovery with no stale tags and no swap-chain rebuild.
                    const bool missing=fx&&e->useIntel&&cycle==0&&(i==100||i==101);
                    if(protect||offscreen||observe)protectCapture(e,1);
                    bool armedProbe=false;
                    if(observe){
                        armedProbe=probeDraw(e,back.Get(),z.Get())==1;
                        if(!armedProbe&&(saved||accepted>30))return 184;
                    }else if(candidate){
                        protectCapture(e,1);
                        if(differenceScene(e,v.Get()))return 172;
                        if(differenceScene(e,back.Get())&&!differenceScene(e,nullptr))return 173;
                        if(cycle){
                            float changed[]={.9f,.7f,.5f,1};
                            ctx->ClearRenderTargetView(color.Get(),changed);
                        }
                    }else if(!missing&&!(protect&&accepted>=70&&accepted<75)&&(dualTest?!(cycle==1&&i>=100&&i<120):(glass||offscreen||bench||cycle!=1))){
                        if(offscreen){
                            ctx->ClearRenderTargetView(sceneView.Get(),bg);
                            if(saveOffscreen(e,v.Get())!=-8)return 110;
                            int result=saveOffscreen(e,sceneColor.Get());
                            if(result!=1&&(result!=-11||saved))return 110;
                            if(!accepted&&result!=-11)return 181;
                        }else if(e->saveScene(sc.Get())!=1)return 17;
                        if(e->gotScene)saved++;
                    }
                    if(dualTest||glass||offscreen||hudProbe||cadenceTest||cycle!=1){
                        if(!hudProbe||cycle!=1)lastBadge=i;
                        D3D11_RECT badge{64+i,fx?432:32,100+i,fx?456:56};
                        float panel[]={.6f,.4f,.2f,1};
                        if(offscreen){
                            ctx1->ClearView(sceneView.Get(),panel,&badge,1);
                            // A non-identity final blit, varied every frame. No
                            // calibration interval should be necessary.
                            float corrected[]={i%2?.25f:.75f,.4f,.6f,1};
                            ctx->ClearRenderTargetView(color.Get(),corrected);
                        }
                        if(observe){
                            D3D11_VIEWPORT viewport{0,0,float(W),float(H),0,1};
                            ctx->RSSetViewports(1,&viewport);ctx->RSSetState(clipped.Get());
                            D3D11_RECT empty{};ctx->RSSetScissorRects(1,&empty);
                            ctx->OMSetRenderTargets(1,color.GetAddressOf(),nullptr);
                            ctx->OMSetDepthStencilState(readOnly.Get(),0);
                            ctx->OMSetBlendState(hudBlend.Get(),nullptr,~0u);
                            ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
                            ctx->VSSetShader(hudVs.Get(),nullptr,0);ctx->PSSetShader(hudPs.Get(),nullptr,0);
                            ctx->Draw(3,0);
                            if(e->drawCandidate)return 185;
                            ctx->RSSetScissorRects(1,&badge);
                            ctx->OMSetRenderTargets(1,color.GetAddressOf(),hudDepth.Get());
                            ctx->Draw(3,0);
                            ctx->OMSetRenderTargets(0,nullptr,nullptr);
                            if(probeDraw(e,nullptr,nullptr)!=int(armedProbe)||e->armed.load())return 186;
                            if(e->gotScene)saved++;
                        }else if(replay){
                            // Simulate a full-screen background pass followed by an alpha HUD draw.
                            float altered[]={.55f,.5f,.45f,1};
                            if(i<120)ctx->ClearRenderTargetView(color.Get(),altered);
                            if(i>=160){
                                // A Lightwarden-style effect before UI must never enter the mask.
                                const auto prev=e->effectCopies.load();
                                layers::beginEffects(e->runtime,e->commands,UINT64(color.Get()),0);
                                if(e->effectsDepth!=1)return 191;
                                const auto before=e->uiAccepted;
                                ctx->OMSetRenderTargets(1,color.GetAddressOf(),nullptr);
                                ctx->OMSetBlendState(hudBlend.Get(),nullptr,~0u);
                                ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
                                ctx->VSSetShader(hudVs.Get(),nullptr,0);
                                ctx->PSSetShader(hudPs.Get(),nullptr,0);
                                ctx->Draw(3,0);
                                ctx->OMSetRenderTargets(0,nullptr,nullptr);
                                if(e->uiAccepted!=before)return 194;
                                layers::beginEffects(e->runtime,e->commands,0,0);
                                layers::finishEffects(e->runtime,e->commands,0,0);
                                if(e->effectsDepth!=1)return 192;
                                ctx->ClearRenderTargetView(color.Get(),bg);
                                layers::finishEffects(e->runtime,e->commands,UINT64(color.Get()),0);
                                layers::finishEffects(e->runtime,e->commands,UINT64(motion.Get()),0);
                                if(e->effectsDepth||e->effectCopies.load()!=prev+1)return 193;
                            }
                            D3D11_VIEWPORT vp{float(badge.left),float(badge.top),36,24,0,1};
                            ctx->RSSetViewports(1,&vp);
                            ctx->OMSetRenderTargets(1,color.GetAddressOf(),nullptr);
                            ctx->OMSetBlendState(hudBlend.Get(),nullptr,~0u);
                            ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
                            ctx->VSSetShader(hudVs.Get(),nullptr,0);
                            ctx->PSSetShader(hudPs.Get(),nullptr,0);
                            ctx->Draw(3,0);
                            if(i<120){
                                vp.TopLeftX=520;
                                ctx->RSSetViewports(1,&vp);
                                ctx->Draw(3,0);
                            }
                            if(!limited&&e->uiOpen&&!e->uiAccepted){printf("Draw event missing at %d\n",i);return 114;}
                            ctx->OMSetRenderTargets(0,nullptr,nullptr);
                            e->compositor.coverage.next=0; // accelerate the automatic transition in both directions
                            if(i==100||i==240){
                                printf("Auto mask at %d = %d\n",i,uiStatus(e));
                                if(uiStatus(e)!=(i==100?(limited?7:6):0))return 113;
                            }
                            if(finishHud(e,sc.Get(),1)!=1)return 115;
                        }else ctx1->ClearView(color.Get(),panel,&badge,1);
                        if(glass){
                            // Simulate an eight-code-value blur fringe on the left of a moving panel.
                            D3D11_RECT edge{badge.left-12,32,badge.left,56};
                            float fringe[]={34.f/255,51.f/255,77.f/255,1};
                            ctx1->ClearView(color.Get(),fringe,&edge,1);
                            if(finishHud(e,sc.Get(),cycle!=1)!=1)return 122;
                        }
                        if(offscreen&&finishHud(e,sc.Get())!=int(saved!=0))return 111;
                    }
                    if(fx){
                        if(!e->beginLayers(sc.Get(),false,true))return 102;
                        if(cycle!=2)stageLayers(0);
                        lateContext=cycle==2?ctx1.Get():nullptr;
                        lateTarget=color.Get();
                        CHECK(sc->Present(0,0));
                        lateContext=nullptr;
                        auto status=stageLayers(1);
                        if((cycle==1||missing||(observe&&!armedProbe))&&status!=4)return 106;
                        if(e->useIntel&&(cycle==1||missing)&&(e->gotScene||layers::current.before))return 127;
                        pairs+=status==3;overlays+=status>=2;
                    }
                    if(e->enqueue(sc.Get())!=1)return 18;
                    if((candidate||observe)&&e->queuedPlain)passed++;
                    if(offscreen&&e->queuedPlain!=(saved<8))return 182;
                    if(protect){
                        if(e->queuedPlain!=(accepted>=70&&accepted<82))return 163;
                        if(e->queuedPlain)passed++;
                    }
                    if(fx)stageLayers(2);
                    if(replay&&i==100){
                        while(e->busy&&!e->fault)Sleep(1);
                        if(e->fault)return 120;
                        D3D11_TEXTURE2D_DESC rd{};e->work[3].image->GetDesc(&rd);
                        rd.BindFlags=rd.MiscFlags=0;rd.CPUAccessFlags=D3D11_CPU_ACCESS_READ;rd.Usage=D3D11_USAGE_STAGING;
                        ComPtr<ID3D11Texture2D> read;CHECK(a->CreateTexture2D(&rd,nullptr,&read));
                        ctx->CopyResource(read.Get(),e->work[3].image.Get());
                        D3D11_MAPPED_SUBRESOURCE m{};CHECK(ctx->Map(read.Get(),0,D3D11_MAP_READ,0,&m));
                        auto alpha=[&](int x){return static_cast<BYTE*>(m.pData)[440*m.RowPitch+x*4+3];};
                        bool ok=alpha(172)==255&&alpha(710)==(limited?255:0);
                        printf("Active mask badge %u background %u\n",alpha(172),alpha(710));
                        BYTE layer[4]{};
                        memcpy(layer,static_cast<BYTE*>(m.pData)+440*m.RowPitch+532*4,4);
                        ctx->Unmap(read.Get(),0);
                        if(!limited){
                            // The original alpha of 0.25 would clip the reconstructed
                            // RGB after the background was replaced. Keep some motion
                            // while preserving the actual graded frame within one code.
                            if(layer[3]<=64||layer[3]>=255)return 123;
                            BYTE pixels[2][4]{};
                            for(int j=0;j<2;j++){
                                ctx->CopyResource(read.Get(),e->work[j?0:5].image.Get());
                                CHECK(ctx->Map(read.Get(),0,D3D11_MAP_READ,0,&m));
                                memcpy(pixels[j],static_cast<BYTE*>(m.pData)+440*m.RowPitch+532*4,4);
                                ctx->Unmap(read.Get(),0);
                            }
                            printf("Glass alpha %u, clean %u, final %u\n",layer[3],pixels[0][0],pixels[1][0]);
                            if(pixels[0][0]>30)return 124;
                            for(int c=0;c<3;c++){
                                float expected=pixels[0][c]+(layer[c]-pixels[0][c])*layer[3]/255.f;
                                if(fabsf(expected-pixels[1][c])>1.01f)return 125;
                            }
                        }
                        if(!ok)return 121;
                    }
                    accepted++;
                }else if(rc==2)backpressure++;
                if(!fx||rc!=0)CHECK(sc->Present(0,0));
                if(!bench)Sleep(i%7==0?1:10);
                else {
                    auto goal=benchStart+milliseconds((i+1)*periodMs-(i%4==0?periodMs/2:0));
                    LARGE_INTEGER due{};
                    due.QuadPart=duration_cast<nanoseconds>(steady_clock::now()-goal).count()/100;
                    if(due.QuadPart<0&&SetWaitableTimer(timer,&due,0,nullptr,nullptr,FALSE))WaitForSingleObject(timer,50);
                }
            }
            while((e->busy||e->rendering)&&!e->fault)Sleep(1);
            CloseHandle(timer);
            if(!accepted)return 38;
            if(offscreen){
                printf("Offscreen %s %d/%d\n",cycle?"BGRA":"RGBA",saved,accepted);
                if(saved<accepted-10||saved==accepted)return 183;
            }
            if(e->useIntel){
                printf("XeFG paired %u/%d, composition %d, rejected %d\n",
                       e->intel.pairedInputs,saved,int(e->intel.composing),int(e->intel.rejectedUi.load()));
                if(e->intel.pairedInputs!=UINT(saved-(protect||offscreen?7:0)))return 126;
                if(e->intel.canCompose()&&e->intel.composing!=e->isolated)return 164;
            }
            if(protect&&passed!=12)return 165;
            if(observe){
                printf("Draw probe %d/%d, protected %d, status %d\n",saved,accepted,passed,uiStatus(e));
                if(saved<accepted-31||saved==accepted||passed<8||passed>=accepted/2||uiStatus(e)!=23)return 187;
            }
            if(hudProbe){
                printf("HUD scene %d/%d, isolated %d, generated %u, presented %u\n",saved,accepted,int(e->isolated),e->generatedCount.load(),e->displayCount.load());
                if(saved!=(cycle==1?0:accepted)||e->isolated!=(cycle!=1))return 107;
            }
            if(fx){
                printf("ReShade overlay %d/%d effects %d mask %d\n",overlays,accepted,pairs,int(e->compositor.maskReady));
                if(!replay&&(e->uiT||e->compositor.maskFx.gameEnd||e->compositor.maskFx.uiBg||e->replayReady.load()))return 156;
                if(replay&&e->replayReady!=1)return 157;
                if(overlays!=accepted||!e->compositor.coverage.lists[1][0]||!e->compositor.maskReady||(cycle!=1&&!pairs))return 103;
            }
            if(dualTest){
                printf("AMD dual %u separate %u full %u accepted %d\n",e->dualFrames,e->surfaceFrames,e->wholeFrames,accepted);
                if(e->dualFailed||e->dualFrames<70||e->dualFrames+e->surfaceFrames!=UINT(saved)||
                   e->wholeFrames!=UINT(accepted-saved)||(cycle==2)!=(e->surfaceFrames>0))return 128;
            }
            if(lastBadge>=0&&!dualTest){
                D3D11_TEXTURE2D_DESC rd{};e->work[3].image->GetDesc(&rd);
                rd.BindFlags=rd.MiscFlags=0;rd.CPUAccessFlags=D3D11_CPU_ACCESS_READ;rd.Usage=D3D11_USAGE_STAGING;
                ComPtr<ID3D11Texture2D> read;CHECK(a->CreateTexture2D(&rd,nullptr,&read));
                ctx->CopyResource(read.Get(),e->work[3].image.Get());
                D3D11_MAPPED_SUBRESOURCE mapped{};CHECK(ctx->Map(read.Get(),0,D3D11_MAP_READ,0,&mapped));
                int errors=0;
                if(fx){
                    auto pixel=[&](int x,int y){return (unsigned char*)mapped.pData+y*mapped.RowPitch+x*4;};
                    auto badge=pixel(72+lastBadge,440);
                    auto late=pixel(130,130);
                    printf("badge %d %d %d %d late %d %d %d %d bg alpha %d\n",badge[0],badge[1],badge[2],badge[3],late[0],late[1],late[2],late[3],pixel(710,710)[3]);
                    if(pixel(710,710)[3]||badge[3]!=255||abs(int(badge[0])-130)>1|| (cycle==2&&(!late[3]||late[0]!=255)))return 104;
                }
                for(int y=0;!fx&&y<80;y++)for(int x=0;x<500;x++){
                    auto p=(unsigned char*)mapped.pData+y*mapped.RowPitch+x*4;
                    bool inside=x>=64+lastBadge&&x<100+lastBadge&&y>=32&&y<56;
                    if(glass&&x>=52+lastBadge&&x<64+lastBadge&&y>=32&&y<56){
                        const bool opaque=cycle==1||x==63+lastBadge;
                        if(opaque?(p[3]!=255||p[0]!=34):(p[3]==0||p[3]>=128))errors++;
                        for(int c=0;c<3;c++){
                            float a=p[3]/255.f,base=c==0?26.f:c==1?51.f:76.f;
                            float target=c==0?34.f:c==1?51.f:77.f;
                            if(fabsf(base+(p[c]-base)*a-target)>1.01f)errors++;
                        }
                        if(x==55+lastBadge&&y==40)printf("Glass edge alpha %u/255, original %u, midpoint %.1f\n",p[3],p[0],86.f+(p[0]-86.f)*p[3]/255.f);
                        continue;
                    }
                    if(inside?(p[0]!=153||p[1]!=102||p[2]!=51||p[3]!=255):p[3]!=0)errors++;
                }
                ctx->Unmap(read.Get(),0);
                if(fx){
                    ctx->CopyResource(read.Get(),e->work[5].image.Get());
                    CHECK(ctx->Map(read.Get(),0,D3D11_MAP_READ,0,&mapped));
                    auto red=[&](int x,int y){return *((unsigned char*)mapped.pData+y*mapped.RowPitch+x*4);};
                    printf("clean scene behind badge %d late %d background %d\n",red(72+lastBadge,440),red(130,130),red(710,710));
                    if(red(72+lastBadge,440)>30||abs(int(red(710,710))-22)>1||red(130,130)>30)errors++;
                    ctx->Unmap(read.Get(),0);
                }
                if(offscreen){
                    ctx->CopyResource(read.Get(),e->work[5].image.Get());
                    CHECK(ctx->Map(read.Get(),0,D3D11_MAP_READ,0,&mapped));
                    auto px=static_cast<const BYTE*>(mapped.pData);
                    if(px[0]!=(lastBadge%2?64:191)||px[1]!=102||px[2]!=153)errors++;
                    ctx->Unmap(read.Get(),0);
                }
                if(!fx)printf("UI mask %d/40000 incorrect\n",errors);
                if(errors)return 39;
            }
            std::sort(gpuLatency,gpuLatency+accepted);
            if(cadenceTest){
                UINT peak=0;
                auto sample=readCadence(e,&peak);
                if((sample&0xfffff)!=accepted||!(sample>>20)||readCadence(e,&peak))return 81;
                double errors[512]{};
                for(int n=1;n<accepted;n++)errors[n-1]=std::abs(submitTimes[n]-submitTimes[n-1]-periodMs);
                std::sort(errors,errors+accepted-1);
                printf("cadence %d p50 %.2f p95 %.2f gapErrorP95 %.2f skipped %d/%d\n",profiles[cycle],
                    gpuLatency[accepted/2],gpuLatency[accepted*95/100],errors[(accepted-1)*95/100],backpressure,accepted+backpressure);
            }
            printf("enqueue-to-GPU P50 %.2f P95 %.2f ms, peak pending estimate %u\n",gpuLatency[accepted/2],gpuLatency[accepted*95/100],peakPending);
            printf("%s record/input/present/gpu/drain ms",serialTest?"serial":"pipeline");
            for(double t:timings)printf(" %.3f",t/accepted);
            printf("\n");
            printf("unified %d accepted %d real %u generated %u presents %u backpressure %d fault %d\n",cycle,accepted,e->realCount.load(),e->generatedCount.load(),e->displayCount.load(),backpressure,e->fault.load());
            if(e->useIntel){
                printf("XeLL sample %u us, marker status %d\n",e->submitUs.load(),e->intel.markerError.load());
                if(e->intel.markerError||!e->sampleComplete)return 96;
            }
            if(mode=="mfg"){
                int expected=(accepted-2)*(e->intel.requested-1)-(cycle==3?100:0);
                if(std::abs(int(e->generatedCount)-expected)>10||xeOptions(e,0,0)!=e->intel.requested)return 127;
            }
            bool ok=accepted>70&&e->realCount==accepted&&e->generatedCount>accepted*0.8&&e->displayCount>accepted*1.8&&!e->fault;
            if(candidate){
                printf("Candidate: %d/%d protected, trusted %d\n",passed,accepted,int(e->reference.ready()));
                if(cycle)ok=accepted>70&&passed==accepted&&e->realCount==accepted&&!e->generatedCount&&!e->fault&&!e->reference.ready();
                else ok&=passed>=16&&e->reference.ready();
            }
            if(focus){
                printf("resumed %d/2 with same worker\n",resumed);
                ok&=resumed==2;
            }
            if(mode=="marker-gap"){
                // Reproduce the legacy jump only inside this isolated test session.
                // Do not rely on undocumented rejection behaviour in future SDKs.
                UINT invalid=e->nextMarker+2;
                e->nextMarker++;
                if(e->startLatency(true,false)>=0)e->intel.fail(-4,invalid,-1);
                e->intel.fail(-6,invalid+1,0);
                UINT badId{};int badStage{};
                if(latencyError(e,&badId,&badStage)!=-4||badId!=invalid||badStage!=-1||e->startLatency(true,false)!=-1)return 109;
                printf("First fault retained: Sleep %u (-4), closing XeFG and XeLL together\n",badId);
            }
            stage=10;release(session.e.release());DestroyWindow(out);
            if(mode=="anti-test"){
                printf("Anti-Lag calls %u end %u originals %u generated %u\n",probe.updates.load(),probe.ends.load(),probe.real.load(),probe.generated.load());
                ok&=probe.updates>=accepted&&probe.ends==accepted&&probe.real>=accepted-2&&probe.generated>accepted*.8;
            }
            if(!ok)return 19;
        }
        if(replay){
            detachLayers();
            if(!layers::connect(sc.Get()))return 116;
            detachLayers();
        }
        closeXe(sr);
        return 0;
    }
    int passes=0;
    for(int round=0;round<4;++round){
        Engine* e=nullptr;
        Borderless b;
        presents=0;
        int count=0;
        for(int i=0;i<180;i++){
            heartbeat=GetTickCount64();tick=i;stage=1;
            MSG m{};
            while(PeekMessageW(&m,nullptr,0,0,PM_REMOVE)){TranslateMessage(&m);DispatchMessageW(&m);}
            if(i==(round%2==0?0:70)){
                stage=2;
                CHECK(b.init(sc.Get(),d,{0,0,1920,1080}));
                output=&b;
            }
            ctx->ClearRenderTargetView(color.Get(),bg);
            ctx->ClearRenderTargetView(motion.Get(),bg);
            stage=3;
            auto rc=capture(&e,path,z.Get(),v.Get(),W,H,0,0,W,H,i==115);
            if(e)setCadence(e,round%3);
            if(rc<0){printf("capture %d %x\n",rc,detail(e));return 3;}
            if(!rc&&saveScene(e,sc.Get())!=1)return 4;
            stage=4;
            rc=e->present(sc.Get(),true);
            if(rc<0){printf("present %d %x\n",rc,detail(e));return 5;}
            if(rc==2)count++;
            simulateUiPresent();
            stage=8;
            CHECK(sc->Present(0,0));
            stage=9;
            Sleep(7);
        }
        stage=10;
        printf("round %d pairs %d flip presents %u\n",round,count,presents);
        if(count>=60&&presents>130)passes++;
        output=nullptr;release(e);stage=11;
    }
    printf("completed %d/4\n",passes);
    return passes==4?0:12;
}
