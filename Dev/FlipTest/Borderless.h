#pragma once
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_5.h>
#include <wrl/client.h>

// Short foreground grants during desktop switches must not expose an
// independent output surface. The game's own window keeps rendering.
struct OutputFocus {
    static constexpr ULONGLONG settleMs=500;
    ULONGLONG since{};
    bool tracking{};
    void lost(){tracking=false;}
    bool stable(ULONGLONG now){
        if(!tracking){tracking=true;since=now;}
        return now-since>=settleMs;
    }
};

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
    OutputFocus focus;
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
        if(!GetClientRect(game,&r)||IsRectEmpty(&r))return false;
        SetLastError(0);
        return MapWindowPoints(game,nullptr,(POINT*)&r,2)!=0||GetLastError()==0;
    }
    // Ownership already places the popup above the game. Never raise the
    // pair above another application. Window-manager calls can change focus
    // synchronously, so recheck the owner and bounds on both sides of show.
    template<class ReadActive>
    static HRESULT reveal(HWND popup,const RECT& bounds,ReadActive readActive){
        RECT current{};
        if(!readActive(current)||!EqualRect(&current,&bounds))return S_FALSE;
        constexpr UINT flags=SWP_NOMOVE|SWP_NOSIZE|SWP_NOACTIVATE|SWP_NOZORDER|SWP_NOOWNERZORDER|SWP_SHOWWINDOW;
        if(!SetWindowPos(popup,nullptr,0,0,0,0,flags))return E_FAIL;
        if(!readActive(current)||!EqualRect(&current,&bounds)){
            ShowWindow(popup,SW_HIDE);
            return S_FALSE;
        }
        return S_OK;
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
    HRESULT submit(ID3D11Texture2D* image){
        context->CopyResource(destination.Get(),image);
        DXGI_PRESENT_PARAMETERS params{};
        auto hr=flip->Present1(0,flags|DXGI_PRESENT_DO_NOT_WAIT,&params);
        return hr==DXGI_ERROR_WAS_STILL_DRAWING?S_FALSE:hr;
    }
    static bool supportsEffect(DXGI_SWAP_EFFECT effect){
        return effect==DXGI_SWAP_EFFECT_DISCARD||effect==DXGI_SWAP_EFFECT_FLIP_DISCARD;
    }
    static HRESULT eligible(IDXGISwapChain* source,DXGI_SWAP_CHAIN_DESC& desc,RECT& r,bool unified=false){
        if(!source || FAILED(source->GetDesc(&desc)))return E_POINTER;
        if(!desc.Windowed || !active(desc.OutputWindow,r))return S_FALSE;
        // The production bridge checks buffer zero at open. The legacy test
        // presenter still copies RGBA8 only and must retain its strict guard.
        if(!supportsEffect(desc.SwapEffect)||(!unified&&(desc.SwapEffect!=DXGI_SWAP_EFFECT_DISCARD||
           desc.SampleDesc.Count!=1||desc.BufferDesc.Format!=DXGI_FORMAT_R8G8B8A8_UNORM))||
           desc.BufferDesc.Width!=UINT(r.right-r.left)||desc.BufferDesc.Height!=UINT(r.bottom-r.top))
            return DXGI_ERROR_UNSUPPORTED;
        return S_OK;
    }
    HRESULT draw(IDXGISwapChain* source){
        DXGI_SWAP_CHAIN_DESC desc{};RECT r{};
        auto status=eligible(source,desc,r);
        if(status!=S_OK){focus.lost();hide();return status;}
        if(!focus.stable(GetTickCount64()))return S_FALSE;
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
        hr=submit(image.Get());
        if(FAILED(hr)||hr==S_FALSE)return hr;
        if(!visible){
            auto shown=reveal(window,bounds,[&](RECT& current){return active(owner,current);});
            if(shown!=S_OK){focus.lost();return shown;}
            visible=true;
        }
        return hr==S_OK?S_OK:S_FALSE;
    }
};

extern "C" __declspec(dllexport) HRESULT flipEligible(IDXGISwapChain* source){
    DXGI_SWAP_CHAIN_DESC desc{};RECT bounds{};
    return Borderless::eligible(source,desc,bounds,true);
}
