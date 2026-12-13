#pragma once
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_5.h>
#include <wrl/client.h>

// An owned, non-activating popup keeps the game's swap chain and window intact.
// STATIC is a system class, so no window procedure survives plugin unload.
struct Borderless {
    HWND owner{},window{};
    RECT bounds{};
    Microsoft::WRL::ComPtr<IDXGISwapChain1> flip;
    Microsoft::WRL::ComPtr<ID3D11DeviceContext> context;
    Microsoft::WRL::ComPtr<ID3D11Texture2D> destination;
    UINT flags{};
    bool visible{};
    ~Borderless(){
        hide();
        destination.Reset();flip.Reset();
        if(window && IsWindow(window)){
            if(GetWindowThreadProcessId(window,nullptr)==GetCurrentThreadId())DestroyWindow(window);
            else PostMessageW(window,WM_CLOSE,0,0);
        }
    }
    void hide(){
        if(window && visible){
            if(GetWindowThreadProcessId(window,nullptr)==GetCurrentThreadId())ShowWindow(window,SW_HIDE);
            else ShowWindowAsync(window,SW_HIDE);
        }
        visible=false;
    }
    static bool active(HWND game,RECT& r){
        if(!game||GetForegroundWindow()!=game||IsIconic(game)||!IsWindowVisible(game))return false;
        MONITORINFO mi{sizeof(mi)};
        if(!GetClientRect(game,&r)||!GetMonitorInfoW(MonitorFromWindow(game,MONITOR_DEFAULTTONULL),&mi))return false;
        MapWindowPoints(game,nullptr,(POINT*)&r,2);
        return EqualRect(&r,&mi.rcMonitor);
    }
    HRESULT init(IDXGISwapChain* source,const DXGI_SWAP_CHAIN_DESC& desc,RECT r){
        owner=desc.OutputWindow;bounds=r;
        if(GetWindowThreadProcessId(owner,nullptr)!=GetCurrentThreadId())return E_ACCESSDENIED;
        Microsoft::WRL::ComPtr<ID3D11Device> device;
        Microsoft::WRL::ComPtr<IDXGIFactory5> factory;
        if(FAILED(source->GetDevice(IID_PPV_ARGS(&device))))return E_NOINTERFACE;
        if(FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))))return E_NOINTERFACE;
        device->GetImmediateContext(&context);
        BOOL tearing=FALSE;
        factory->CheckFeatureSupport(DXGI_FEATURE_PRESENT_ALLOW_TEARING,&tearing,sizeof(tearing));
        DXGI_SWAP_CHAIN_DESC1 d{};
        d.Width=r.right-r.left;d.Height=r.bottom-r.top;d.Format=desc.BufferDesc.Format;
        d.SampleDesc.Count=1;d.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;
        d.BufferCount=3;d.SwapEffect=DXGI_SWAP_EFFECT_FLIP_DISCARD;
        if(tearing){d.Flags=DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING;flags=DXGI_PRESENT_ALLOW_TEARING;}
        window=CreateWindowExW(WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW|WS_EX_TRANSPARENT,
            L"STATIC",L"",WS_POPUP|WS_DISABLED,r.left,r.top,d.Width,d.Height,owner,nullptr,GetModuleHandleW(nullptr),nullptr);
        if(!window)return E_FAIL;
        if(SendMessageW(window,WM_NCHITTEST,0,MAKELPARAM(r.left+8,r.top+8))!=HTTRANSPARENT)return E_UNEXPECTED;
        auto hr=factory->CreateSwapChainForHwnd(device.Get(),window,&d,nullptr,nullptr,&flip);
        if(FAILED(hr))return hr;
        return flip->GetBuffer(0,IID_PPV_ARGS(&destination));
    }
    HRESULT draw(IDXGISwapChain* source){
        DXGI_SWAP_CHAIN_DESC desc{};RECT r{};
        if(!source || FAILED(source->GetDesc(&desc)))return E_POINTER;
        if(!desc.Windowed || !active(desc.OutputWindow,r)){hide();return S_FALSE;}
        if(desc.SwapEffect!=DXGI_SWAP_EFFECT_DISCARD || desc.SampleDesc.Count!=1 ||
           desc.BufferDesc.Format!=DXGI_FORMAT_R8G8B8A8_UNORM ||
           desc.BufferDesc.Width!=UINT(r.right-r.left)||desc.BufferDesc.Height!=UINT(r.bottom-r.top))
            return DXGI_ERROR_UNSUPPORTED;
        if(!window){
            auto hr=init(source,desc,r);
            if(FAILED(hr))return hr;
        }
        if(owner!=desc.OutputWindow||!EqualRect(&bounds,&r)||!IsWindow(window)||!destination)return DXGI_ERROR_INVALID_CALL;
        Microsoft::WRL::ComPtr<ID3D11Texture2D> image;
        auto hr=source->GetBuffer(0,IID_PPV_ARGS(&image));
        if(FAILED(hr))return hr;
        Microsoft::WRL::ComPtr<ID3D11Device> a,b;
        image->GetDevice(&a);destination->GetDevice(&b);
        if(a.Get()!=b.Get())return DXGI_ERROR_DEVICE_RESET;
        context->CopyResource(destination.Get(),image.Get());
        DXGI_PRESENT_PARAMETERS params{};
        hr=flip->Present1(0,flags,&params);
        if(FAILED(hr))return hr;
        if(!visible){
            if(GetForegroundWindow()!=owner)return S_FALSE;
            if(!SetWindowPos(window,HWND_TOP,0,0,0,0,SWP_NOMOVE|SWP_NOSIZE|SWP_NOACTIVATE|SWP_SHOWWINDOW|SWP_NOOWNERZORDER))return E_FAIL;
            visible=true;
        }
        return hr==S_OK?S_OK:S_FALSE;
    }
};

extern "C" __declspec(dllexport) HRESULT flipDraw(Borderless** state, IDXGISwapChain* source,UINT_PTR* address){
    try{
        if(!*state)*state=new Borderless();
        auto hr=(*state)->draw(source);
        *address=(UINT_PTR)(*state)->flip.Get();
        if(FAILED(hr))(*state)->hide();
        return hr;
    }catch(...){return E_FAIL;}
}
extern "C" __declspec(dllexport) void flipHide(Borderless* state){if(state)state->hide();}
extern "C" __declspec(dllexport) void flipClose(Borderless* state){delete state;}

