#define FPCN_SMOKE_TEST
#include "Bridge.cpp"
// Tests only. Shipped code uses STEP with a fixed number.
#define CHECK(x) do { auto rc_=(x); if(rc_!=0){error=(unsigned)rc_;return -__LINE__;} }while(0)
int main(int argc,char** argv){
    testLegacyDevice=argc>1&&std::string_view(argv[1])=="--issue11";
    const bool rgb10=argc>1&&std::string_view(argv[1])=="rgb10";
    const bool tintTest=argc>1&&std::string_view(argv[1])=="--tint";
    const bool ultrawide=argc>1&&std::string_view(argv[1])=="--uw2160";
    // Match the reported original-window case, including the partial last
    // thread group at the bottom of the SDR back buffer.
    const UINT W=ultrawide?5120:tintTest?2560:1920,H=ultrawide?2160:tintTest?1494:1080;
    printf("Testing standalone %ux%u\n",W,H);
    HWND window=CreateWindowExW(WS_EX_NOACTIVATE,L"STATIC",L"Test",WS_POPUP,0,0,W,H,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);
    DXGI_SWAP_CHAIN_DESC d{};d.BufferDesc.Width=W;d.BufferDesc.Height=H;d.BufferDesc.Format=DXGI_FORMAT_R8G8B8A8_UNORM;d.SampleDesc.Count=1;d.BufferCount=2;d.OutputWindow=window;d.Windowed=TRUE;d.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;
    if(rgb10){d.BufferDesc.Format=DXGI_FORMAT_R10G10B10A2_UNORM;d.SwapEffect=DXGI_SWAP_EFFECT_FLIP_DISCARD;}
    ComPtr<IDXGISwapChain> sc;ComPtr<ID3D11Device> a;ComPtr<ID3D11DeviceContext> ctx;
    unsigned error{};
    CHECK(D3D11CreateDeviceAndSwapChain(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&d,&sc,&a,nullptr,&ctx));
    ComPtr<ID3D11Texture2D> z,v,back;
    CHECK(sc->GetBuffer(0,IID_PPV_ARGS(&back)));
    D3D11_TEXTURE2D_DESC td{};back->GetDesc(&td);td.Format=DXGI_FORMAT_R24G8_TYPELESS;td.BindFlags=D3D11_BIND_DEPTH_STENCIL;
    CHECK(a->CreateTexture2D(&td,nullptr,&z));
    td.Format=DXGI_FORMAT_R16G16_FLOAT;td.BindFlags=D3D11_BIND_RENDER_TARGET;
    CHECK(a->CreateTexture2D(&td,nullptr,&v));
    wchar_t path[MAX_PATH];GetFullPathNameW(L"amd_fidelityfx_framegeneration_dx12.dll",MAX_PATH,path,nullptr);
    ComPtr<ID3D11DeviceContext1> ctx1;CHECK(ctx.As(&ctx1));
    ComPtr<ID3D11RenderTargetView> color,motion;
    CHECK(a->CreateRenderTargetView(back.Get(),nullptr,&color));
    CHECK(a->CreateRenderTargetView(v.Get(),nullptr,&motion));
    ComPtr<ID3D11Texture2D> read;
    back->GetDesc(&td);td.BindFlags=td.MiscFlags=0;td.Usage=D3D11_USAGE_STAGING;td.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
    CHECK(a->CreateTexture2D(&td,nullptr,&read));
    td.Format=DXGI_FORMAT_R24G8_TYPELESS;td.Usage=D3D11_USAGE_DEFAULT;td.CPUAccessFlags=0;td.BindFlags=D3D11_BIND_SHADER_RESOURCE;
    ComPtr<ID3D11Texture2D> source;CHECK(a->CreateTexture2D(&td,nullptr,&source));
    std::vector<UINT> pixels(W*H);
    Engine* e=nullptr;
    UnifiedRef* standalone=nullptr;
    fgcolor::Info info{};
    CHECK(standaloneOpenColor(&standalone,&e,z.Get(),path,sc.Get(),&info));
    if(info.actual!=d.BufferDesc.Format)return 20;
    if(!e||!standalone||e->unified)return 16;
    // A filter attached only to the game swap chain must see both halves
    // of an interpolated pair. Do not count the worker's hidden DX12 chain.
    UINT initial=0,expected=0;
    auto deadline=GetTickCount64()+15000;
    int passed=0;
    // A cold driver can take >100 ms on the first dispatch and cause a real
    // history reset. Prime the pair, then make a cut before measuring frame 0.
    for(int sample=-3;sample<12;sample++){
        const int i=sample<0?sample+3:sample;
        if(GetTickCount64()>deadline)return 7;
        LONG left=300+16*i; D3D11_RECT rect{left,400,left+320,680};
        float bg[4]={},fg[4]={1,.4f,.1f,1},mv[4]={-16.f/W};
        ctx->ClearRenderTargetView(color.Get(),bg);ctx->ClearRenderTargetView(motion.Get(),bg);
        ctx1->ClearView(color.Get(),fg,&rect,1);ctx1->ClearView(motion.Get(),mv,&rect,1);
        std::fill(pixels.begin(),pixels.end(),0x0cccccu);
        for(int y=400;y<680;y++)std::fill_n(pixels.begin()+y*W+left,320,0xccccccu);
        ctx->UpdateSubresource(source.Get(),0,nullptr,pixels.data(),W*4,0);
        ctx->CopyResource(z.Get(),source.Get());
        auto r=capture(&e,path,z.Get(),v.Get(),W,H,0,0,W,H,i==0);
        if(r>0){Sleep(1);sample--;continue;}
        if(!r&&saveScene(e,sc.Get())!=1)return 11;
        if(!e->compositor.coverage.read)return 14;
        e->compositor.coverage.next=0;
        if(rgb10&&e->compositor.tintSupported)return 38;
        // A post-scene filter must not replace the interpolated object by
        // the current original. Change the offset and remove it mid-run.
        int offset=tintTest&&e->compositor.tintSupported?(i%4)*8:0;
        if(offset){
            float t=offset/255.f;
            float tinted[4]={t,t,t,1},lit[4]={1,.4f+t,.1f+t,1};
            ctx->ClearRenderTargetView(color.Get(),tinted);
            ctx1->ClearView(color.Get(),lit,&rect,1);
        }
        // Move the simulated HUD every frame. Its old position must be empty,
        // including when an earlier frame placed the HUD over a different pixel.
        LONG start=80+i*40;
        D3D11_RECT badge{start,90,start+24,130};
        float white[4]={1,1,1,1};
        ctx1->ClearView(color.Get(),white,&badge,1);
        if(sample==0)CHECK(sc->GetLastPresentCount(&initial));
        if(!r)r=e->present(sc.Get(),true);
        if(sample<0){
            if(r!=1&&r!=2)return 3;
            CHECK(sc->Present(0,0));
            if(!e->wait(e->frame*2))return 10;
            continue;
        }
        printf("frame %d result %d detail %x\n",i,r,detail(e));
        if(r!=(i>=2?2:1))return 3;
        ctx->CopyResource(read.Get(),back.Get());
        D3D11_MAPPED_SUBRESOURCE map{};CHECK(ctx->Map(read.Get(),0,D3D11_MAP_READ,0,&map));
        auto row=(unsigned char*)map.pData+540*map.RowPitch;
        auto red=[&](unsigned char* row,int x){
            return rgb10?int((reinterpret_cast<UINT*>(row)[x]&1023)>>2):int(row[x*4]);
        };
        int first=0;while(first<W&&red(row,first)<120)first++;
        auto hud=(unsigned char*)map.pData+110*map.RowPitch;
        for(int x=0;x<640;x++){
            bool inside=x>=start&&x<start+24;
            if(inside?red(hud,x)!=255:abs(red(hud,x)-offset)>1)return 12;
        }
        ctx->Unmap(read.Get(),0);
        printf("source %d midpoint %d observed %d\n",left,left-8,first);
        if(i&&abs(first-left+8)<=2)passed++;
        CHECK(sc->Present(0,0));
        expected+=r;
        UINT submitted=0;
        CHECK(sc->GetLastPresentCount(&submitted));
        if(submitted-initial!=expected){
            printf("game swap chain: expected %u presents, saw %u\n",expected,submitted-initial);
            return 19;
        }
    }
    printf("PASS: %u presents on the game swap chain including the extra real frames\n",expected);
    printf("caller=%lu worker=%lu passed=%d/11\n",GetCurrentThreadId(),e->workerId,passed);
    if(tintTest)puts(e->compositor.tintSupported?"Tested SDR tint with moving HUD":"No typed UAV loads; tested standard HUD");
    if(uiSamples(e)>>32&65535)return 15;
    if(e->workerId==GetCurrentThreadId())return 6;
    // Repeat without staging Map, which would otherwise force a submission.
    int generated=0;float black[4]{};
    e->alignPacing=!rgb10&&!ultrawide&&!testLegacyDevice&&!tintTest;
    setCadence(e,UINT(Cadence::LowLatency));
    UINT peak{};
    readCadence(e,&peak);
    int covered=0;
    for(int i=0;i<50;i++){
        ctx->ClearRenderTargetView(color.Get(),black);
        auto status=capture(&e,path,z.Get(),v.Get(),W,H,0,0,W,H,i==0||i==25);
        if(status<0)return 8;
        if(!status&&saveScene(e,sc.Get())!=1)return 13;
        protectCapture(e,1);
        e->compositor.coverage.next=0;
        if(i>=4&&i<24){
            float fade[]={.05f,.05f,.05f,1};
            ctx->ClearRenderTargetView(color.Get(),fade);
        }
        int rc=e->present(sc.Get(),true);
        auto stats=uiSamples(e);
        if((stats&65535)==2304&&((stats>>32)&65535)==0)++covered;
        if(e->midpointCooldown||takeUiFailure(e))return 36;
        if(rc<0){
            printf("submission failed %d after %u pacing wakes\n",rc,e->pacingWakes.load());
            return 9;
        }
        if(rc==2)generated++;
        CHECK(sc->Present(0,0));
        Sleep(12);
    }
    printf("asynchronous pairs %d/46\n",generated);
    auto timing=readCadence(e,&peak);
    auto pairs=UINT(timing&0xfffff);
    double delay=pairs?(timing>>20)/(1000.*pairs):0;
    printf("Low latency: %u pairs, gate avg %.2f ms, peak %.2f ms, full coverage %d frames\n",pairs,delay,peak*.001,covered);
    if(covered<4||pairs<25||(!e->alignPacing&&delay<2.5))return 37;
    if(e->alignPacing){
        printf("#17 submissions waking the pacing timer: %u\n",e->pacingWakes.load());
        if(!e->pacingWakes)return 35;
    }
    if(!e->wait(e->frame*2))return 10;
    if(!rgb10&&!ultrawide&&!tintTest){
        // A stalled recorder must not leave the game GPU waiting on a
        // future worker signal. Read the current original before it wakes.
        if(e->busy)return 30;
        ComPtr<IUnknown> proxy;
        if(SUCCEEDED(e->queue->QueryInterface(unwrapped,reinterpret_cast<void**>(proxy.GetAddressOf()))))return 31;
        float green[]={0,1,0,1};
        ctx->ClearRenderTargetView(color.Get(),green);
        if(capture(&e,path,z.Get(),v.Get(),W,H,0,0,W,H,0)!=0||saveScene(e,sc.Get())!=1)return 32;
        e->stallRecording=true;
        auto start=GetTickCount64();
        int result=e->present(sc.Get(),true);
        ctx->CopyResource(read.Get(),back.Get());
        D3D11_MAPPED_SUBRESOURCE map{};
        CHECK(ctx->Map(read.Get(),0,D3D11_MAP_READ,0,&map));
        auto pixel=*static_cast<UINT*>(map.pData);
        ctx->Unmap(read.Get(),0);
        auto elapsed=GetTickCount64()-start;
        printf("%s stalled FSR worker: result %d, pixel %08x after %llu ms\n",
            testLegacyDevice?"#11 legacy":"#17 native",result,pixel,elapsed);
        if(result!=-3123||e->fault!=-3123)return 33;
        if(pixel!=0xff00ff00||elapsed>=900||!e->busy)return 34;
        printf("PASS: stalled FSR worker leaves original frame readable\n");
    }
    HANDLE worker=unifiedCloseAsync(standalone);
    if(!worker)return 17;
    DWORD exited=WaitForSingleObject(worker,3000);
    CloseHandle(worker);
    if(exited!=WAIT_OBJECT_0)return 18;
    printf("standalone worker retired asynchronously\n");
    return passed>=9&&generated>=36?0:4;
}
