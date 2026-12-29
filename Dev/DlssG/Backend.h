#pragma once
#include "HostApi.h"
#include <DirectXMath.h>
#include <cmath>
#include <limits>
#include <cstdio>

namespace sodium {
struct History {
    DirectX::XMFLOAT4X4 previous{};
    unsigned width{}, height{}, outputW{}, outputH{};
    static void store(sl::float4x4& dst, DirectX::FXMMATRIX m) {
        DirectX::XMFLOAT4X4 tmp;
        DirectX::XMStoreFloat4x4(&tmp,m);
        memcpy(&dst,&tmp,sizeof(tmp));
    }
    bool prepare(const Frame& f, sl::Constants& c) {
        using namespace DirectX;
        if (!f.camera || !f.rw || !f.rh || !f.width || !f.height ||
            !std::isfinite(f.mx) || !std::isfinite(f.my) ||
            !std::isfinite(f.jitterX) || !std::isfinite(f.jitterY)) return false;
        XMFLOAT4X4 v,p;
        memcpy(&v,f.camera,64);
        memcpy(&p,f.camera+16,64);
        if (fabsf(p._34)!=1 || p._44!=0 || !p._11 || !p._22) return false;
        auto view=XMLoadFloat4x4(&v), proj=XMLoadFloat4x4(&p);
        auto vp=view*proj;
        auto inverse=XMMatrixInverse(nullptr,vp);
        if (XMMatrixIsNaN(inverse) || XMMatrixIsInfinite(inverse)) return false;
        bool reset=f.reset || width!=f.rw || height!=f.rh || outputW!=f.width || outputH!=f.height;
        auto delta=reset ? XMMatrixIdentity() : inverse*XMLoadFloat4x4(&previous);
        store(c.cameraViewToClip,proj);
        store(c.clipToCameraView,XMMatrixInverse(nullptr,proj));
        store(c.clipToPrevClip,delta);
        store(c.prevClipToClip,XMMatrixInverse(nullptr,delta));
        XMFLOAT4X4 world;
        XMStoreFloat4x4(&world,XMMatrixInverse(nullptr,view));
        c.cameraPos={world._41,world._42,world._43};
        c.cameraRight={world._11,world._12,world._13};
        c.cameraUp={world._21,world._22,world._23};
        c.cameraFwd={world._31*p._34,world._32*p._34,world._33*p._34};
        auto distance=[&](float z) {
            float d=z*p._34-p._33;
            return d ? fabsf(p._43/d) : std::numeric_limits<float>::infinity();
        };
        float a=distance(0), b=distance(1);
        c.cameraNear=std::min(a,b);
        c.cameraFar=std::max(a,b);
        if (!(c.cameraNear>0 && c.cameraFar>c.cameraNear)) return false;
        c.depthInverted=a>b ? sl::eTrue : sl::eFalse;
        c.cameraFOV=2*atanf(1/fabsf(p._22));
        c.cameraAspectRatio=fabsf(p._22/p._11);
        c.cameraPinholeOffset={0,0};
        c.mvecScale={f.mx/f.rw,f.my/f.rh};
        c.jitterOffset={f.jitterX,f.jitterY};
        c.reset=reset ? sl::eTrue : sl::eFalse;
        c.cameraMotionIncluded=sl::eTrue;
        c.motionVectors3D=sl::eFalse;
        XMStoreFloat4x4(&previous,vp);
        width=f.rw;
        height=f.rh;
        outputW=f.width;
        outputH=f.height;
        return true;
    }
};

// Stable values for sodiumStreamlineBindFailureV1. A missing export and
// a successful SDK call with a null output are not SDK errors.
struct BindFailure {
    enum Step : UINT { Factory=1, SetDevice, SetOptions, GetState, ReflexOptions,
        ReflexSleep, Marker, Upgrade, GetFunction, FrameToken, Constants, Tag };
    enum Flag : UINT { LoadedBefore=1, LoadedAfter=2, MissingPointer=4 };
    UINT step{},raw{},flags{};
    void begin(){
        flags=GetModuleHandleW(L"sl.dlss_g.dll")?LoadedBefore:0;
    }
    void fail(Step at,UINT result,bool missing=false){
        step=at;raw=result;
        if(missing)flags|=MissingPointer;
        if(GetModuleHandleW(L"sl.dlss_g.dll"))flags|=LoadedAfter;
    }
};

class Backend {
    using R=sl::Result;
    using Marker=sl::PCLMarker;
    sl::ViewportHandle viewport{0};
    History history{};
    PFun_slGetNewFrameToken* acquire{};
    PFun_slSetConstants* constants{};
    PFun_slSetTagForFrame* tag{};
    PFun_slDLSSGSetOptions* configure{};
    PFun_slDLSSGGetState* state{};
    PFun_slReflexSetOptions* latency{};
    PFun_slReflexSleep* sleep{};
    PFun_slPCLSetMarker* mark{};
    sl::FrameToken* token{};
    bool enabled{}, bound{}, recorded{}, retained{}, unconfirmedEnable{};
    unsigned current=2;
    R setMultiplier(unsigned n){
        sl::DLSSGOptions opt{};
        opt.mode=sl::DLSSGMode::eOn;
        // Keep the viewport alive until the proxy has retired its last Present.
        opt.flags=sl::DLSSGFlags::eRetainResourcesWhenOff;
        opt.numFramesToGenerate=n-1;
        opt.queueParallelismMode=sl::DLSSGQueueParallelismMode::eBlockPresentingClientQueue;
        opt.enableUserInterfaceRecomposition=sl::eTrue;
        auto rc=configure(viewport,opt);
        if(rc==R::eOk){current=n;retained=true;}
        // A warning may arrive after the SDK has allocated the viewport.
        // Require explicit Off and resource release even on the first enable.
        if(rc==R::eWarnOutOfVRAM)unconfirmedEnable=retained=true;
        return rc;
    }
public:
    // Diagnostic detail for the last record() failure: stage in the high word,
    // sl::Result in the low word.
    unsigned lastFailure{};
    BindFailure binding{};
    // One session per isolated Streamline host. Call only after the LUID support check.
    R bind(HMODULE dll, ID3D12Device* device, ComPtr<IDXGIFactory2>& factory) {
        using B=BindFailure;
        binding.begin();
        auto missing=[&](B::Step at){
            binding.fail(at,0,true);
            return R::eErrorMissingOrInvalidAPI;
        };
        if(!device||!factory||!dll)return missing(!factory?B::Factory:B::SetDevice);
        auto bindDevice=(PFun_slSetD3DDevice*)GetProcAddress(dll,"slSetD3DDevice");
        auto upgrade=(PFun_slUpgradeInterface*)GetProcAddress(dll,"slUpgradeInterface");
        auto get=(PFun_slGetFeatureFunction*)GetProcAddress(dll,"slGetFeatureFunction");
        acquire=(PFun_slGetNewFrameToken*)GetProcAddress(dll,"slGetNewFrameToken");
        constants=(PFun_slSetConstants*)GetProcAddress(dll,"slSetConstants");
        tag=(PFun_slSetTagForFrame*)GetProcAddress(dll,"slSetTagForFrame");
        if(!bindDevice)return missing(B::SetDevice);
        if(!upgrade)return missing(B::Upgrade);
        if(!get)return missing(B::GetFunction);
        if(!acquire)return missing(B::FrameToken);
        if(!constants)return missing(B::Constants);
        if(!tag)return missing(B::Tag);
        R r=bindDevice(device);
        if(r!=R::eOk){binding.fail(B::SetDevice,UINT(r));return r;}
        auto load=[&](B::Step at,auto& fn,sl::Feature id,const char* name) {
            void* ptr{};
            r=get(id,name,ptr);
            if(r!=R::eOk){binding.fail(at,UINT(r));return false;}
            if(!ptr){r=missing(at);return false;}
            fn=reinterpret_cast<std::remove_reference_t<decltype(fn)>>(ptr);
            return true;
        };
        if (!load(B::SetOptions,configure,sl::kFeatureDLSS_G,"slDLSSGSetOptions") ||
            !load(B::GetState,state,sl::kFeatureDLSS_G,"slDLSSGGetState") ||
            !load(B::ReflexOptions,latency,sl::kFeatureReflex,"slReflexSetOptions") ||
            !load(B::ReflexSleep,sleep,sl::kFeatureReflex,"slReflexSleep") ||
            !load(B::Marker,mark,sl::kFeaturePCL,"slPCLSetMarker")) return r;
        r=upgrade(reinterpret_cast<void**>(factory.GetAddressOf()));
        if(r!=R::eOk){binding.fail(B::Upgrade,UINT(r));return r;}
        if(!factory)return missing(B::Upgrade);
        bound=true;
        return r;
    }
    R enable(unsigned initial=2) {
        if (!bound || !latency || !configure || !mark || enabled) return R::eErrorInvalidState;
        sl::ReflexOptions reflex{};
        reflex.mode=sl::ReflexMode::eLowLatency;
        R r=latency(reflex);
        if (r!=R::eOk) return r;
        r=setMultiplier(initial);
        enabled=r==R::eOk;
        if (!enabled) latency(sl::ReflexOptions{});
        return r;
    }
    unsigned multiplier()const{return current;}
    bool pending()const{return token!=nullptr;}
    R update(unsigned n){
        if(!enabled||recorded)return R::eErrorInvalidState;
        if(n==current)return R::eOk;
        return setMultiplier(n);
    }
    R begin() {
        if (!enabled || token) return R::eErrorInvalidState;
        R r=acquire(token,nullptr);
        if (r!=R::eOk) return r;
        if (!token) return R::eErrorInvalidState;
        r=sleep(*token);
        return r==R::eOk ? mark(Marker::eSimulationStart,*token) : r;
    }
    R record(const Frame& f, ID3D12GraphicsCommandList* cmd) {
        lastFailure=0;
        if (!enabled || !token || recorded || !cmd || !f.depth || !f.motion || !f.scene || !f.ui || !f.back)
            return R::eErrorInvalidParameter;
        sl::Constants c{};
        History next=history;
        if (!next.prepare(f,c)) {
            lastFailure=(1u<<16)|static_cast<unsigned>(R::eErrorInvalidParameter);
            return R::eErrorInvalidParameter;
        }
        R r=mark(Marker::eSimulationEnd,*token);
        if (r!=R::eOk) {
            lastFailure=(2u<<16)|static_cast<unsigned>(r);
            return r;
        }
        r=mark(Marker::eRenderSubmitStart,*token);
        if (r!=R::eOk) {
            lastFailure=(3u<<16)|static_cast<unsigned>(r);
            return r;
        }
        r=constants(c,*token,viewport);
        if (r!=R::eOk) {
            lastFailure=(4u<<16)|static_cast<unsigned>(r);
            return r;
        }
        auto texture=[](ID3D12Resource* res) {
            return sl::Resource{sl::ResourceType::eTex2d,res,nullptr,nullptr,D3D12_RESOURCE_STATE_COMMON};
        };
        auto d=texture(f.depth),m=texture(f.motion),h=texture(f.scene),u=texture(f.ui),b=texture(f.back);
        sl::Extent low{0,0,f.rw,f.rh},full{0,0,f.width,f.height};
        constexpr auto life=sl::ResourceLifecycle::eValidUntilPresent;
        const sl::ResourceTag tags[]{
            {&d,sl::kBufferTypeDepth,life,&low},{&m,sl::kBufferTypeMotionVectors,life,&low},
            {&h,sl::kBufferTypeHUDLessColor,life,&full},{&u,sl::kBufferTypeUIColorAndAlpha,life,&full},
            {&b,sl::kBufferTypeBackbuffer,life,&full}};
        r=tag(*token,viewport,tags,std::size(tags),cmd);
        if (r==R::eOk) { history=next; recorded=true; }
        else lastFailure=(5u<<16)|static_cast<unsigned>(r);
        return r;
    }
    R present(IDXGISwapChain* chain,sl::DLSSGState& out) {
        if (!enabled || !token || !recorded || !chain) return R::eErrorInvalidState;
        R r=mark(Marker::eRenderSubmitEnd,*token);
        if (r==R::eOk) r=mark(Marker::ePresentStart,*token);
        if (r!=R::eOk) return r;
        HRESULT hr=chain->Present(0,DXGI_PRESENT_ALLOW_TEARING);
        r=mark(Marker::ePresentEnd,*token);
        recorded=false;
        token=nullptr;
        if (hr!=S_OK) return R::eErrorInvalidState;
        return r==R::eOk ? state(viewport,out,nullptr) : r;
    }
    bool active() const { return enabled; }
    bool hasResources() const { return retained; }
    void released(){ retained=false; }
    R stop() {
        if (enabled || unconfirmedEnable) {
            sl::DLSSGOptions off{};
            off.mode=sl::DLSSGMode::eOff;
            off.flags=sl::DLSSGFlags::eRetainResourcesWhenOff;
            auto r=configure(viewport,off);
            if(r!=R::eOk)return r;
            latency(sl::ReflexOptions{});
        }
        enabled=unconfirmedEnable=false;
        // Only releaseOutput clears retained, after slFreeResources succeeds.
        recorded=false;
        token=nullptr;
        history={};
        return R::eOk;
    }
};
}
