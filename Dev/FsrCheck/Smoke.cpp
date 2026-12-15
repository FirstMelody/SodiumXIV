#include "Bridge.cpp"
int main(){
    const UINT W=1920,H=1080;
    HWND window=CreateWindowExW(WS_EX_NOACTIVATE,L"STATIC",L"Test",WS_POPUP,0,0,W,H,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);
    DXGI_SWAP_CHAIN_DESC d{};d.BufferDesc.Width=W;d.BufferDesc.Height=H;d.BufferDesc.Format=DXGI_FORMAT_R8G8B8A8_UNORM;d.SampleDesc.Count=1;d.BufferCount=2;d.OutputWindow=window;d.Windowed=TRUE;d.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;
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
    CHECK(standaloneOpen(&standalone,&e,z.Get(),path));
    if(!e||!standalone||e->unified)return 16;
    auto deadline=GetTickCount64()+15000;
    int passed=0;
    for(int i=0;i<12;i++){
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
        if(r>0){Sleep(1);i--;continue;}
        if(!r&&saveScene(e,sc.Get())!=1)return 11;
        if(!e->compositor.coverage.read)return 14;
        e->compositor.coverage.next=0;
        // Move the simulated HUD every frame. Its old position must be empty,
        // including when an earlier frame placed the HUD over a different pixel.
        LONG start=80+i*40;
        D3D11_RECT badge{start,90,start+24,130};
        float white[4]={1,1,1,1};
        ctx1->ClearView(color.Get(),white,&badge,1);
        if(!r)r=e->present(sc.Get(),true);
        printf("frame %d result %d detail %x\n",i,r,detail(e));
        if(r!=(i>=2?2:1))return 3;
        ctx->CopyResource(read.Get(),back.Get());
        D3D11_MAPPED_SUBRESOURCE map{};CHECK(ctx->Map(read.Get(),0,D3D11_MAP_READ,0,&map));
        auto row=(unsigned char*)map.pData+540*map.RowPitch;
        int first=0;while(first<W&&row[first*4]<120)first++;
        auto hud=(unsigned char*)map.pData+110*map.RowPitch;
        for(int x=0;x<640;x++){
            bool inside=x>=start&&x<start+24;
            if(inside?hud[x*4]!=255:hud[x*4]>10)return 12;
        }
        ctx->Unmap(read.Get(),0);
        printf("source %d midpoint %d observed %d\n",left,left-8,first);
        if(i&&abs(first-left+8)<=2)passed++;
        CHECK(sc->Present(0,0));
    }
    printf("caller=%lu worker=%lu passed=%d/11\n",GetCurrentThreadId(),e->workerId,passed);
    if(uiSamples(e)>>32&65535)return 15;
    if(e->workerId==GetCurrentThreadId())return 6;
    // Repeat without staging Map, which would otherwise force a submission.
    int generated=0;float black[4]{};
    for(int i=0;i<50;i++){
        ctx->ClearRenderTargetView(color.Get(),black);
        auto status=capture(&e,path,z.Get(),v.Get(),W,H,0,0,W,H,i==0||i==25);
        if(status<0)return 8;
        if(!status&&saveScene(e,sc.Get())!=1)return 13;
        int rc=e->present(sc.Get(),true);
        if(rc<0)return 9;
        if(rc==2)generated++;
        CHECK(sc->Present(0,0));
        Sleep(12);
    }
    printf("asynchronous pairs %d/46\n",generated);
    if(!e->wait(e->frame*2))return 10;
    HANDLE worker=unifiedCloseAsync(standalone);
    if(!worker)return 17;
    DWORD exited=WaitForSingleObject(worker,3000);
    CloseHandle(worker);
    if(exited!=WAIT_OBJECT_0)return 18;
    printf("standalone worker retired asynchronously\n");
    return passed>=9&&generated>=36?0:4;
}
