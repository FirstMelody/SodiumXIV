#pragma once
#include <d3d11.h>
#include <dxgi1_4.h>
#include <wrl/client.h>

namespace fgsize {
inline constexpr int invalidSize=-4108, sizeMismatch=-4109, unsupportedDevice=-4110;
inline constexpr int outOfMemory=-3122;

constexpr int validate(UINT w,UINT h,bool unified){
    if(!w||!h||w>D3D11_REQ_TEXTURE2D_U_OR_V_DIMENSION||h>D3D11_REQ_TEXTURE2D_U_OR_V_DIMENSION||
       (!unified&&(w<640||h<360)))return invalidSize;
    return 0;
}
constexpr int window(UINT w,UINT h,UINT bufferW,UINT bufferH){
    if(int rc=validate(w,h,true))return rc;
    return w==bufferW&&h==bufferH?0:sizeMismatch;
}

// Lower bound only: shared D3D11/12 images count once. Each slot has
// depth + motion, and three colour images (four in standalone mode).
// The interface layer of RGB10 output may use RGBA16F instead.
// Also include the depth copy and the three output swap chain buffers.
// ReShade composition requests another three full-size colour textures.
constexpr UINT64 minimumBytes(UINT w,UINT h,DXGI_FORMAT format,UINT slots,bool layers=false,bool deepUi=false){
    const UINT64 color=format==DXGI_FORMAT_R16G16B16A16_FLOAT?8:4;
    const UINT64 ui=deepUi?4:0;
    return UINT64(w)*h*(slots*(8+(slots==1?4:3)*color+ui)+4+(layers?6:3)*color);
}
constexpr bool fits(UINT64 needed,UINT64 used,UINT64 budget){
    return !budget||(used<budget&&needed<=budget-used);
}

constexpr bool tempFits(UINT64 free,UINT64 buffers,UINT64 textures,UINT64 constants){
    return buffers<=free&&textures<=free-buffers&&constants<=free-buffers-textures;
}

// Runs once on the worker for the game adapter, before opening a backend.
// A missing DXGI budget is not a rejection. The backend still has to
// create its own context, resources and swap chain for this exact size.
inline int preflight(ID3D11Device* device,IDXGIAdapter* adapter,UINT w,UINT h,DXGI_FORMAT format,DXGI_FORMAT uiFormat,UINT slots,bool layers,UINT64& remaining){
    remaining=UINT64_MAX;
    if(device->GetFeatureLevel()<D3D_FEATURE_LEVEL_11_0)return unsupportedDevice;
    UINT support=0;
    constexpr UINT required=D3D11_FORMAT_SUPPORT_TEXTURE2D|D3D11_FORMAT_SUPPORT_TYPED_UNORDERED_ACCESS_VIEW;
    if(FAILED(device->CheckFormatSupport(format,&support))||(support&required)!=required)return unsupportedDevice;
    Microsoft::WRL::ComPtr<IDXGIAdapter3> local;
    DXGI_QUERY_VIDEO_MEMORY_INFO info{};
    if(SUCCEEDED(adapter->QueryInterface(IID_PPV_ARGS(&local)))&&
       SUCCEEDED(local->QueryVideoMemoryInfo(0,DXGI_MEMORY_SEGMENT_GROUP_LOCAL,&info))&&info.Budget){
        const auto needed=minimumBytes(w,h,format,slots,layers,uiFormat!=format);
        if(!fits(needed,info.CurrentUsage,info.Budget))return outOfMemory;
        remaining=info.Budget-info.CurrentUsage-needed;
    }
    return 0;
}
}
