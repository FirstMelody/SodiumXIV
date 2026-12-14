#define FPCN_COMBO_TEST
#include "Bridge.cpp"
#define XE_TEST
#undef API
#include "../Xe/Xe.cpp"
static std::atomic<int> stage{},tick{};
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
        const auto start=GetTickCount64();
        UnifiedSession idle;
        idle.e->initialized=true;
        if(progressStatus(idle,info,start+30000)!=0)return 74;
        idle.e->initialized=false;
        if(progressStatus(idle,info,start+40001)!=-1001)return 75;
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
    const UINT W=1920,H=1080;
    HWND window=CreateWindowExW(WS_EX_NOACTIVATE,L"STATIC",L"Test",WS_POPUP,0,0,W,H,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);
    DXGI_SWAP_CHAIN_DESC d{};d.BufferDesc.Width=W;d.BufferDesc.Height=H;d.BufferDesc.Format=DXGI_FORMAT_R8G8B8A8_UNORM;d.SampleDesc.Count=1;d.BufferCount=2;d.Flags=DXGI_SWAP_CHAIN_FLAG_ALLOW_MODE_SWITCH;d.OutputWindow=window;d.Windowed=TRUE;d.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;
    ComPtr<IDXGISwapChain> sc;ComPtr<ID3D11Device> a;ComPtr<ID3D11DeviceContext> ctx;
    unsigned error{};
    CHECK(D3D11CreateDeviceAndSwapChain(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&d,&sc,&a,nullptr,&ctx));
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
    bool toggle=cold||toggleIntel||(argc>1&&std::string_view(argv[1])=="toggle");
    if(toggle || (argc>1 && std::string_view(argv[1])=="handoff")){
        // Keep both popups hidden. Exercise actual DX12 shutdown and DX11
        // submission on the same game device without taking desktop focus.
        RECT rect{0,0,W,H};
        auto pump=[]{
            MSG msg;
            while(PeekMessageW(&msg,nullptr,0,0,PM_REMOVE)){
                TranslateMessage(&msg);DispatchMessageW(&msg);
            }
        };
        for(int cycle=0;cycle<5;cycle++){
            auto ref=new UnifiedRef(std::make_shared<UnifiedSession>());
            auto& s=**ref;
            if(toggleIntel){
                s.e->useIntel=true;
                GetFullPathNameW(L"..\\XeSS\\bin\\libxess_fg.dll",MAX_PATH,path,nullptr);
                for(int i=0;i<16;i+=5)s.e->camera[i]=s.e->camera[16+i]=1;
            }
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
                int rc=e->capture(z.Get(),v.Get(),W,H,0,0,W,H,false);
                if(!rc&&unifiedSubmit(e,sc.Get())!=1)return 72;
                CHECK(sc->Present(0,0));
                if(!rc&&e->generatedCount>=5)break;
                Sleep(5);
            }
            if(e->generatedCount<5)return 73;
            if(toggle){
                auto chain=e->chain.Get();
                for(int pass=0;pass<2;pass++){
                    bool plain=pass==0;
                    auto before=e->realCount.load();
                    UINT baseline=0;
                    for(int i=0;i<300&&e->realCount<before+32;i++){
                        pump();
                        ctx->ClearRenderTargetView(color.Get(),bg);
                        int rc=0;
                        if(plain)rc=unifiedPlain(e,sc.Get());
                        else if(!e->capture(z.Get(),v.Get(),W,H,0,0,W,H,false)){
                            e->saveScene(sc.Get());
                            rc=unifiedSubmit(e,sc.Get());
                        }
                        if(rc<0||e->fault){printf("fault %d rc %d\n",int(e->fault),rc);return 79;}
                        CHECK(sc->Present(0,0));
                        Sleep(6);
                        if(!baseline&&e->realCount>=before+6)baseline=e->generatedCount;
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
        bool cadenceTest=mode=="cadence"||mode=="cadence40"||mode=="cadence-intel";
        bool bench=mode=="bench"||cadenceTest;
        int periodMs=mode=="cadence40"?25:10;
        const int profiles[]={3,0,1,2,2,1,0,3};
        bool focus=mode=="focus-fsr"||mode=="focus-intel";
        for(int cycle=0;cycle<(cadenceTest?8:bench?4:3);cycle++){
            serialTest=!cadenceTest&&bench&&(cycle==0||cycle==3);
            legacyPacing=cadenceTest&&profiles[cycle]==3;
            for(auto& t:timings)t=0;
            peakPending=0;
            AntiProbe probe;
            UnifiedSession session;
            auto e=session.e.get();
            e->useIntel=mode=="intel"||mode=="focus-intel"||mode=="cadence-intel";
            if(cadenceTest)setCadence(e,profiles[cycle]);
            if(e->useIntel){
                GetFullPathNameW(L"..\\XeSS\\bin\\libxess_fg.dll",MAX_PATH,path,nullptr);
                for(int j=0;j<32;j+=5)if(j<16)e->camera[j]=e->camera[16+j]=1;
            }
            e->unified=true;e->window=makeComboWindow(window,RECT{0,0,W,H});
            HWND out=e->window;
            e->worker=std::thread([=]{e->run(a.Get(),path,W,H);});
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
                if(e->useIntel&&e->startLatency(true,false)<0)return 95;
                auto rc=e->capture(z.Get(),v.Get(),xe?1280:W,xe?720:H,0,0,W,H,i==180);
                if(rc<0){printf("failed %d %x phase %d\n",rc,detail(e),stage.load());return 16;}
                if(rc==0){
                    if((bench||cycle!=1)&&e->saveScene(sc.Get())!=1)return 17;
                    if(cadenceTest||cycle!=1){
                        lastBadge=i;
                        D3D11_RECT badge{64+i,32,100+i,56};
                        float panel[]={.6f,.4f,.2f,1};
                        ctx1->ClearView(color.Get(),panel,&badge,1);
                    }
                    if(e->enqueue(sc.Get())!=1)return 18;
                    accepted++;
                }else if(rc==2)backpressure++;
                CHECK(sc->Present(0,0));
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
            if(lastBadge>=0){
                D3D11_TEXTURE2D_DESC rd{};e->work[3].image->GetDesc(&rd);
                rd.BindFlags=rd.MiscFlags=0;rd.CPUAccessFlags=D3D11_CPU_ACCESS_READ;rd.Usage=D3D11_USAGE_STAGING;
                ComPtr<ID3D11Texture2D> read;CHECK(a->CreateTexture2D(&rd,nullptr,&read));
                ctx->CopyResource(read.Get(),e->work[3].image.Get());
                D3D11_MAPPED_SUBRESOURCE mapped{};CHECK(ctx->Map(read.Get(),0,D3D11_MAP_READ,0,&mapped));
                int errors=0;
                for(int y=0;y<80;y++)for(int x=0;x<500;x++){
                    auto p=(unsigned char*)mapped.pData+y*mapped.RowPitch+x*4;
                    bool inside=x>=64+lastBadge&&x<100+lastBadge&&y>=32&&y<56;
                    if(inside?(p[0]!=153||p[1]!=102||p[2]!=51||p[3]!=255):p[3]!=0)errors++;
                }
                ctx->Unmap(read.Get(),0);
                printf("UI mask %d/40000 incorrect\n",errors);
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
            bool ok=accepted>70&&e->realCount==accepted&&e->generatedCount>accepted*0.8&&e->displayCount>accepted*1.8&&!e->fault;
            if(focus){
                printf("resumed %d/2 with same worker\n",resumed);
                ok&=resumed==2;
            }
            stage=10;release(session.e.release());DestroyWindow(out);
            if(mode=="anti-test"){
                printf("Anti-Lag calls %u end %u originals %u generated %u\n",probe.updates.load(),probe.ends.load(),probe.real.load(),probe.generated.load());
                ok&=probe.updates>=accepted&&probe.ends==accepted&&probe.real>=accepted-2&&probe.generated>accepted*.8;
            }
            if(!ok)return 19;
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
