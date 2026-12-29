#pragma once
#include <d3d12.h>
#include <dxgi1_6.h>
#include <wrl/client.h>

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

static int prepareOutputDevice(IDXGIAdapter* adapter,ComPtr<ID3D12Device>& device,
                               ComPtr<ID3D12Device>& owner,UINT& error){
    const bool reused=device!=nullptr;
    if(!device){
        HRESULT hr=createOutputDevice(adapter,device.GetAddressOf());
        if(FAILED(hr)){error=UINT(hr);return -5006;}
    }
    // A legacy ReShade proxy would attach another effect runtime to the
    // output chain. Use the original device but retain the proxy owner.
    ComPtr<IUnknown> original;
    if(SUCCEEDED(device->QueryInterface(unwrapped,reinterpret_cast<void**>(original.GetAddressOf())))&&original){
        if(reused)return -3118; // A resident binding must keep its identity.
        ComPtr<ID3D12Device> native;
        HRESULT hr=original.As(&native);
        if(FAILED(hr)){error=UINT(hr);return -5007;}
        owner=std::move(device);
        device=std::move(native);
    }
    return 0;
}
