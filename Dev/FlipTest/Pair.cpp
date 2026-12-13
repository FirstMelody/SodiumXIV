#include "Borderless.h"
#include <cstdio>
using Microsoft::WRL::ComPtr;
int main(){
    HWND game=CreateWindowExW(WS_EX_NOACTIVATE,L"STATIC",L"Pair",WS_POPUP,0,0,1920,1080,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);
    if(!game)return 1;
    DXGI_SWAP_CHAIN_DESC d{};
    d.OutputWindow=game;d.Windowed=TRUE;d.BufferCount=2;d.SampleDesc.Count=1;
    d.BufferDesc.Width=1920;d.BufferDesc.Height=1080;d.BufferDesc.Format=DXGI_FORMAT_R8G8B8A8_UNORM;
    d.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;d.Flags=DXGI_SWAP_CHAIN_FLAG_ALLOW_MODE_SWITCH;
    ComPtr<ID3D11Device> dev;ComPtr<ID3D11DeviceContext> ctx;ComPtr<IDXGISwapChain> sc;
    if(FAILED(D3D11CreateDeviceAndSwapChain(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&d,&sc,&dev,nullptr,&ctx)))return 2;
    for(int i=0;i<3;i++){
        Borderless b;
        auto status=b.init(sc.Get(),d,{0,0,1920,1080});
        printf("create %d hr %08x hit %lld\n",i,status,SendMessageW(b.window,WM_NCHITTEST,0,0));
        if(FAILED(status))return 3;
        ComPtr<ID3D11Texture2D> back,read;
        ComPtr<ID3D11RenderTargetView> view;
        if(FAILED(sc->GetBuffer(0,IID_PPV_ARGS(&back)))||FAILED(dev->CreateRenderTargetView(back.Get(),nullptr,&view)))return 4;
        D3D11_TEXTURE2D_DESC td{};back->GetDesc(&td);td.MiscFlags=td.BindFlags=0;
        td.Usage=D3D11_USAGE_STAGING;td.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
        if(FAILED(dev->CreateTexture2D(&td,nullptr,&read)))return 5;
        for(int j=0;j<8;j++){
            FLOAT c[]={float(j%2),0,0,1};ctx->ClearRenderTargetView(view.Get(),c);
            ctx->CopyResource(b.destination.Get(),back.Get());
            ctx->CopyResource(read.Get(),b.destination.Get());
            D3D11_MAPPED_SUBRESOURCE m{};
            if(FAILED(ctx->Map(read.Get(),0,D3D11_MAP_READ,0,&m)))return 6;
            bool ok=*(BYTE*)m.pData==255*(j%2);ctx->Unmap(read.Get(),0);
            if(!ok)return 7;
            DXGI_PRESENT_PARAMETERS params{};
            if(FAILED(b.flip->Present1(0,b.flags,&params))||FAILED(sc->Present(0,0)))return 8;
        }
        if(b.draw(sc.Get())!=S_FALSE||b.visible)return 9;
    }
    printf("24/24 copies, input transparency, hidden fallback and repeated creation passed\n");
    DestroyWindow(game);
}
