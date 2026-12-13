#include <windows.h>
#include <d3d11_1.h>
#include <dxgi1_5.h>
#include <wrl/client.h>
#include <cstdio>
using Microsoft::WRL::ComPtr;
#define TRY(x) { HRESULT status=(x); if(FAILED(status)){printf("line %d HRESULT %08lx\n",__LINE__,status);return 2;} }
int main(int argc,char** argv){
    if(argc!=3) return 1;
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    HWND game=(HWND)_strtoui64(argv[1],nullptr,10);
    MONITORINFO mi={sizeof(mi)};
    if(!IsWindow(game)||!GetMonitorInfoW(MonitorFromWindow(game,MONITOR_DEFAULTTONULL),&mi))return 2;
    auto r=mi.rcMonitor;
    bool flip=atoi(argv[2])!=0;
    WNDCLASSW wc={};wc.hInstance=GetModuleHandle(nullptr);wc.lpfnWndProc=DefWindowProcW;wc.lpszClassName=L"FPCNPreview";RegisterClassW(&wc);
    HWND w=CreateWindowExW(WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW|WS_EX_TRANSPARENT,wc.lpszClassName,L"SodiumXIV - DXGI",WS_POPUP,r.left,r.top,r.right-r.left,r.bottom-r.top,nullptr,nullptr,wc.hInstance,nullptr);
    if(!w)return 3;
    ComPtr<IDXGIFactory5> fac;
    TRY(CreateDXGIFactory1(IID_PPV_ARGS(&fac)));
    ComPtr<IDXGIAdapter1> adapter;
    for(UINT i=0;fac->EnumAdapters1(i,&adapter)==S_OK;i++){
        DXGI_ADAPTER_DESC1 a;adapter->GetDesc1(&a);if(a.VendorId==0x10de)break;adapter.Reset();
    }
    if(!adapter)return 4;
    ComPtr<ID3D11Device> dev; ComPtr<ID3D11DeviceContext> ctx;
    TRY(D3D11CreateDevice(adapter.Get(),D3D_DRIVER_TYPE_UNKNOWN,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&dev,nullptr,&ctx));
    BOOL canTear=FALSE;fac->CheckFeatureSupport(DXGI_FEATURE_PRESENT_ALLOW_TEARING,&canTear,sizeof(canTear));
    DXGI_SWAP_CHAIN_DESC1 d={};d.Width=r.right-r.left;d.Height=r.bottom-r.top;d.Format=DXGI_FORMAT_R8G8B8A8_UNORM;
    d.SampleDesc.Count=1;d.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;d.BufferCount=flip?3:1;
    d.SwapEffect=flip?DXGI_SWAP_EFFECT_FLIP_DISCARD:DXGI_SWAP_EFFECT_DISCARD;
    if(flip&&canTear)d.Flags=DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING;
    ComPtr<IDXGISwapChain1> sc; TRY(fac->CreateSwapChainForHwnd(dev.Get(),w,&d,nullptr,nullptr,&sc));
    ComPtr<ID3D11Texture2D> buf;TRY(sc->GetBuffer(0,IID_PPV_ARGS(&buf)));
    ComPtr<ID3D11RenderTargetView> view;TRY(dev->CreateRenderTargetView(buf.Get(),nullptr,&view));
    ComPtr<ID3D11DeviceContext1> c1;TRY(ctx.As(&c1));
    Sleep(350);
    SetWindowPos(w,HWND_TOPMOST,0,0,0,0,SWP_NOMOVE|SWP_NOSIZE|SWP_NOACTIVATE|SWP_SHOWWINDOW);
    auto start=GetTickCount64();unsigned frames=0;
    while(GetTickCount64()-start<2300 && !(GetAsyncKeyState(VK_ESCAPE)&0x8000)){
        MSG m;while(PeekMessageW(&m,nullptr,0,0,PM_REMOVE)){TranslateMessage(&m);DispatchMessageW(&m);}
        if(!IsWindow(w))break;
        FLOAT bg[]={.045f,.077f,.13f,1},bar[]={.13f,.7f,.82f,1};
        ctx->ClearRenderTargetView(view.Get(),bg);
        LONG h=d.Height/2;D3D11_RECT rect={0,h-3,(LONG)((GetTickCount64()-start)*d.Width/2300),h+3};
        c1->ClearView(view.Get(),bar,&rect,1);
        TRY(sc->Present(0,d.Flags?DXGI_PRESENT_ALLOW_TEARING:0));frames++;Sleep(4);
    }
    ShowWindow(w,SW_HIDE);DestroyWindow(w);
    printf("%ux%u effect=%u flags=%u frames=%u\n",d.Width,d.Height,d.SwapEffect,d.Flags,frames);
}

