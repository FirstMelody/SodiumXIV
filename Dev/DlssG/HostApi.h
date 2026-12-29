#pragma once
#include <windows.h>
#include <d3d12.h>
#include <dxgi1_6.h>
#include <type_traits>

namespace sodium {
inline constexpr UINT flowForOutput(UINT flags,UINT w,UINT h){
    unsigned choice=(flags>>8)&3;
    return choice==0||(choice==3&&UINT64(w)*h>=8294400)?0x410:choice==2?0x208:0x408;
}
inline constexpr int outOfVram=0x27;
inline bool validHudPair(ID3D12Resource* scene,ID3D12Resource* ui,UINT width,UINT height,
                         DXGI_FORMAT format=DXGI_FORMAT_R8G8B8A8_UNORM,DXGI_FORMAT uiFormat=DXGI_FORMAT_UNKNOWN){
    if(!scene||!ui||scene==ui||!width||!height)return false;
    auto matches=[&](ID3D12Resource* plane,DXGI_FORMAT expected){
        const auto desc=plane->GetDesc();
        return desc.Dimension==D3D12_RESOURCE_DIMENSION_TEXTURE2D&&desc.Width==width&&desc.Height==height&&
            desc.Format==expected&&desc.SampleDesc.Count==1&&desc.DepthOrArraySize==1&&desc.MipLevels==1;
    };
    return matches(scene,format)&&matches(ui,uiFormat?uiFormat:format);
}

struct Frame {
    ID3D12Resource *depth, *motion, *scene, *ui, *back;
    UINT rw, rh, width, height;
    float mx, my, jitterX, jitterY;
    const float* camera;
    UINT reset;
};

struct PresentStats {
    ID3D12Fence* inputFence;
    UINT64 inputValue;
    UINT status, maxGenerated, presented;
};

inline constexpr UINT HostVersion=2;
struct HostApi {
    int (*acquire)();
    void (*release)();
    int (*busy)();
    int (*open)(const wchar_t*, LUID, UINT, UINT, ID3D12Device**, UINT*);
    int (*create)(ID3D12Device*, ID3D12CommandQueue*, IDXGIFactory4*, HWND, UINT, UINT, DXGI_FORMAT, IDXGISwapChain4**, LONG*, UINT*);
    int (*retire)(IDXGISwapChain4**, ID3D12CommandQueue*);
    void (*retirement)(UINT64*);
    int (*active)();
    int (*pending)();
    UINT (*multiplier)();
    int (*enable)();
    int (*stop)();
    int (*update)(UINT);
    int (*begin)();
    int (*record)(const Frame*, ID3D12GraphicsCommandList*, UINT*);
    int (*present)(IDXGISwapChain*, PresentStats*);
};
using QueryHost=const HostApi* (__cdecl *)(UINT,UINT,UINT,UINT);
inline const HostApi* queryHost(HMODULE library){
    auto query=library?reinterpret_cast<QueryHost>(GetProcAddress(library,"sodiumStreamlineHost")):nullptr;
    return query?query(HostVersion,sizeof(HostApi),sizeof(Frame),sizeof(PresentStats)):nullptr;
}
static_assert(std::is_trivially_copyable_v<Frame> && sizeof(Frame)==88);
static_assert(std::is_trivially_copyable_v<PresentStats> && sizeof(PresentStats)==32);
static_assert(std::is_standard_layout_v<HostApi> && sizeof(HostApi)==16*sizeof(void*));
}
