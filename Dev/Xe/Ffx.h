#pragma once
// AMD FSR upscaler behind the same shared textures as XeSS. The vendor DLL
// picks the best version for the adapter: 4.1 (ML) where the GPU and driver
// support it, otherwise 3.1. Never force one, only report what it chose.
#include "../obj/FSR/upscalers/include/ffx_upscale.h"
#include "../obj/FSR/api/include/dx12/ffx_api_dx12.h"

// Written by the game's framework thread, read when a frame is recorded.
struct Camera{std::atomic<float> nearPlane{.1f},farPlane{100000.f},fov{.785f};};
static Camera camera;
API void setCamera(float nearPlane,float farPlane,float fov){
    if(std::isfinite(nearPlane)&&nearPlane>0)camera.nearPlane=nearPlane;
    // The game's projection is reversed with an infinite far plane.
    camera.farPlane=std::isfinite(farPlane)&&farPlane>nearPlane?farPlane:100000.f;
    if(std::isfinite(fov)&&fov>.01f&&fov<3.1f)camera.fov=fov;
}
struct Ffx{
    ffxContext model{};
    PfnFfxCreateContext create{};
    PfnFfxDestroyContext destroy{};
    PfnFfxDispatch dispatch{};
    PfnFfxQuery query{};
    char version[32]{};
    LONGLONG last{};
    static bool match(HMODULE dll){return GetProcAddress(dll,"ffxCreateContext")!=nullptr;}
    ~Ffx(){if(model&&destroy)destroy(&model,nullptr);}
    // Add the vendor return code (1..7) to a fixed 57x0 block.
    static int fail(int block,ffxReturnCode_t rc){return -(block+int(std::min(rc,9u)));}
    int open(HMODULE dll,ID3D12Device* gpu,UINT W,UINT H,DXGI_FORMAT color){
#define FFX(id,v,f) v=reinterpret_cast<decltype(v)>(GetProcAddress(dll,#f));if(!v)return -(id)
        FFX(5701,create,ffxCreateContext);FFX(5702,destroy,ffxDestroyContext);
        FFX(5703,dispatch,ffxDispatch);FFX(5704,query,ffxQuery);
#undef FFX
        const bool eightBit=color==DXGI_FORMAT_R8G8B8A8_UNORM||color==DXGI_FORMAT_B8G8R8A8_UNORM||color==DXGI_FORMAT_B8G8R8X8_UNORM;
        ffxCreateContextDescUpscale desc{};desc.header.type=FFX_API_CREATE_CONTEXT_DESC_TYPE_UPSCALE;
        ffxCreateContextDescUpscaleVersion api{};api.header.type=FFX_API_CREATE_CONTEXT_DESC_TYPE_UPSCALE_VERSION;
        ffxCreateBackendDX12Desc backend{};backend.header.type=FFX_API_CREATE_CONTEXT_DESC_TYPE_BACKEND_DX12;
        desc.header.pNext=&api.header;api.header.pNext=&backend.header;
        api.version=FFX_UPSCALER_VERSION;backend.device=gpu;
        // The game hands over display-referred colour (its own DLSS feature is
        // created without IsHDR). Float targets can still exceed 1 with HDR mods.
        desc.flags=FFX_UPSCALE_ENABLE_DEPTH_INVERTED|FFX_UPSCALE_ENABLE_AUTO_EXPOSURE|
            FFX_UPSCALE_ENABLE_DYNAMIC_RESOLUTION|FFX_UPSCALE_ENABLE_NON_LINEAR_COLORSPACE;
        if(!eightBit&&color!=DXGI_FORMAT_R10G10B10A2_UNORM)desc.flags|=FFX_UPSCALE_ENABLE_HIGH_DYNAMIC_RANGE;
        desc.maxRenderSize=desc.maxUpscaleSize={W,H};
        if(auto rc=create(&model,&desc.header,nullptr)){model=nullptr;return fail(5710,rc);}
        ffxQueryGetProviderVersion provider{};provider.header.type=FFX_API_QUERY_DESC_TYPE_GET_PROVIDER_VERSION;
        if(!query(&model,&provider.header)&&provider.versionName)strncpy_s(version,provider.versionName,_TRUNCATE);
        return 0;
    }
    int record(ID3D12GraphicsCommandList* cmd,ID3D12Resource* color,ID3D12Resource* motion,ID3D12Resource* depth,
               ID3D12Resource* output,UINT w,UINT h,UINT W,UINT H,float jx,float jy,float mx,float my,bool reset){
        LARGE_INTEGER now,rate;QueryPerformanceCounter(&now);QueryPerformanceFrequency(&rate);
        float ms=last?float(double(now.QuadPart-last)*1000/double(rate.QuadPart)):16.67f;
        ffxDispatchDescUpscale p{};p.header.type=FFX_API_DISPATCH_DESC_TYPE_UPSCALE;
        p.commandList=cmd;
        p.color=ffxApiGetResourceDX12(color,FFX_API_RESOURCE_STATE_COMPUTE_READ);
        p.depth=ffxApiGetResourceDX12(depth,FFX_API_RESOURCE_STATE_COMPUTE_READ);
        p.motionVectors=ffxApiGetResourceDX12(motion,FFX_API_RESOURCE_STATE_COMPUTE_READ);
        p.output=ffxApiGetResourceDX12(output,FFX_API_RESOURCE_STATE_UNORDERED_ACCESS);
        p.jitterOffset={jx,jy};p.motionVectorScale={mx,my};
        p.renderSize={w,h};p.upscaleSize={W,H};
        p.frameTimeDelta=std::clamp(ms,1.f,200.f);p.preExposure=1;p.reset=reset;
        p.cameraNear=camera.nearPlane;p.cameraFar=camera.farPlane;p.cameraFovAngleVertical=camera.fov;
        p.viewSpaceToMetersFactor=1;p.flags=FFX_UPSCALE_FLAG_NON_LINEAR_COLOR_SRGB;
        if(auto rc=dispatch(&model,&p.header))return fail(5720,rc);
        last=now.QuadPart;
        return 0;
    }
};
