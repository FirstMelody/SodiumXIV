#pragma once
#include "../obj/XeSS/inc/xess_fg/xefg_swapchain_d3d12.h"
#include "../obj/XeSS/inc/xell/xell_d3d12.h"
#define INTEL_OK(expr) do{int status_=(expr); \
    if(status_==XEFG_SWAPCHAIN_RESULT_ERROR_DEVICE_OUT_OF_MEMORY)return fgsize::outOfMemory; \
    if(status_<0)return -2000+status_;}while(0)
#ifdef SODIUM_XEMFG
bool openXeMfg(HMODULE,HMODULE,const std::wstring&) noexcept;
void closeXeMfg();
#endif
struct IntelFG{
    bool port{};
    std::atomic<int> requested{2},applied{2};
    decltype(&::xefgSwapChainSetNumInterpolatedFrames) setCount{};
    int applyCount(){
        int n=requested.load();
        if(port&&n!=applied){
            INTEL_OK(setCount(handle,n-1));
            applied=n;
        }
        return 0;
    }
    HMODULE ll{},fg{};
    xefg_swapchain_handle_t handle{};
    xell_context_handle_t latency{};
    bool enabled{};
    decltype(&::xefgSwapChainD3D12CreateContext) xefgSwapChainD3D12CreateContext{};
    decltype(&::xefgSwapChainSetLatencyReduction) xefgSwapChainSetLatencyReduction{};
    decltype(&::xefgSwapChainD3D12InitFromSwapChainDesc) xefgSwapChainD3D12InitFromSwapChainDesc{};
    decltype(&::xefgSwapChainD3D12GetSwapChainPtr) xefgSwapChainD3D12GetSwapChainPtr{};
    decltype(&::xefgSwapChainSetUiCompositionState) setUiComposition{};
    bool composing{};
    std::atomic<bool> rejectedUi{};
    bool canCompose()const{return setUiComposition&&!rejectedUi.load();}
    int selectComposition(bool paired){
        if(!canCompose()||paired==composing)return 0;
        const int result=setUiComposition(handle,paired?XEFG_SWAPCHAIN_UI_COMPOSITION_STATE_ENABLED:XEFG_SWAPCHAIN_UI_COMPOSITION_STATE_DISABLED);
        if(result<0){
            if(!paired)return -2000+result;
            rejectedUi=true;
        }else composing=paired;
        return 0;
    }
#ifdef FPCN_COMBO_TEST
    UINT pairedInputs{};
#endif
    decltype(&::xefgSwapChainSetEnabled) xefgSwapChainSetEnabled{};
    decltype(&::xefgSwapChainDestroy) xefgSwapChainDestroy{};
    decltype(&::xefgSwapChainTagFrameConstants) xefgSwapChainTagFrameConstants{};
    decltype(&::xefgSwapChainD3D12TagFrameResource) xefgSwapChainD3D12TagFrameResource{};
    decltype(&::xefgSwapChainSetPresentId) xefgSwapChainSetPresentId{};
    decltype(&::xefgSwapChainGetLastPresentStatus) xefgSwapChainGetLastPresentStatus{};
    decltype(&::xellD3D12CreateContext) xellD3D12CreateContext{};
    decltype(&::xellSetSleepMode) xellSetSleepMode{};
    decltype(&::xellAddMarkerData) xellAddMarkerData{};
    decltype(&::xellSleep) xellSleep{};
    decltype(&::xellDestroyContext) xellDestroyContext{};

    int init(std::wstring file,ID3D12Device* device,ID3D12CommandQueue* queue,IDXGIFactory4* factory,
        HWND win,UINT w,UINT h,Microsoft::WRL::ComPtr<IDXGISwapChain4>& chain,DXGI_FORMAT format,UINT64 remaining){
        if(requested>2&&(GetModuleHandleW(L"libxess_fg.dll")||GetModuleHandleW(L"libxell.dll"))){
            // The private pair may already be pinned by a previous session.
            if(!GetModuleHandleW(file.c_str()))return -2110;
        }
        auto dir=file.substr(0,file.find_last_of(L"\\/")+1);
        auto load=[&](const wchar_t* name){return LoadLibraryExW((dir+name).c_str(),nullptr,LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);};
        ll=load(L"libxell.dll");fg=load(L"libxess_fg.dll");
        if(!ll||!fg)return -2100;
#define RESOLVE(m,f) f=reinterpret_cast<decltype(f)>(GetProcAddress(m,#f));if(!f)return -2101
        RESOLVE(fg,xefgSwapChainD3D12CreateContext);
        RESOLVE(fg,xefgSwapChainSetLatencyReduction);
        RESOLVE(fg,xefgSwapChainD3D12InitFromSwapChainDesc);
        RESOLVE(fg,xefgSwapChainD3D12GetSwapChainPtr);
        RESOLVE(fg,xefgSwapChainSetEnabled);
        // Older runtimes already default to interpolation and may lack this entry point.
        setUiComposition=reinterpret_cast<decltype(setUiComposition)>(GetProcAddress(fg,"xefgSwapChainSetUiCompositionState"));
        RESOLVE(fg,xefgSwapChainDestroy);
        RESOLVE(fg,xefgSwapChainTagFrameConstants);
        RESOLVE(fg,xefgSwapChainD3D12TagFrameResource);
        RESOLVE(fg,xefgSwapChainSetPresentId);
        RESOLVE(fg,xefgSwapChainGetLastPresentStatus);
        RESOLVE(ll,xellD3D12CreateContext);
        RESOLVE(ll,xellSetSleepMode);
        RESOLVE(ll,xellAddMarkerData);
        RESOLVE(ll,xellSleep);
        RESOLVE(ll,xellDestroyContext);

#undef RESOLVE
#ifdef SODIUM_XEMFG
        if(requested>2){
            setCount=reinterpret_cast<decltype(setCount)>(GetProcAddress(fg,"xefgSwapChainSetNumInterpolatedFrames"));
            if(!setCount||!openXeMfg(fg,ll,file))return -2110;
            port=true;
        }
#endif
        INTEL_OK(xefgSwapChainD3D12CreateContext(device,&handle));
        int create=xellD3D12CreateContext(device,&latency);
        if(create!=XELL_RESULT_SUCCESS){fail(create,0,-2);return -2000+create;}
        INTEL_OK(xefgSwapChainSetLatencyReduction(handle,latency));
        DXGI_SWAP_CHAIN_DESC1 d{};d.Width=w;d.Height=h;d.Format=format;
        d.SampleDesc.Count=1;d.BufferCount=3;d.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;
        d.SwapEffect=DXGI_SWAP_EFFECT_FLIP_DISCARD;d.Flags=DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING;
        xefg_swapchain_d3d12_init_params_t p{};p.maxInterpolatedFrames=1;
        if(port){
            decltype(&::xefgSwapChainGetProperties) props{};
            props=reinterpret_cast<decltype(props)>(GetProcAddress(fg,"xefgSwapChainGetProperties"));
            xefg_swapchain_properties_t caps{};
            if(!props||props(handle,&caps)<0||caps.maxSupportedInterpolations<3)return -2111;
            p.maxInterpolatedFrames=3;
        }
        p.initFlags=XEFG_SWAPCHAIN_INIT_FLAG_INVERTED_DEPTH;
        // Automatic selection treats any interface over RGB10 output as opaque.
        p.uiMode=format==DXGI_FORMAT_R10G10B10A2_UNORM?XEFG_SWAPCHAIN_UI_MODE_BACKBUFFER_HUDLESS_UITEXTURE:XEFG_SWAPCHAIN_UI_MODE_AUTO;
        // Use the pre-allocation snapshot: input textures may already be
        // allocated on the parallel worker by the time the SDK answers.
        decltype(&::xefgSwapChainD3D12GetProperties) query{};
        query=reinterpret_cast<decltype(query)>(GetProcAddress(fg,"xefgSwapChainD3D12GetProperties"));
        if(query&&remaining!=UINT64_MAX){
            xefg_swapchain_properties_t sizes{};
            auto rc=query(handle,&p,w,h,format,&sizes);
#ifdef SODIUM_SIZE_TEST
            printf("XeFG properties=%d spare=%llu buffers=%llu textures=%llu constants=%llu\n",
                int(rc),remaining,sizes.tempBufferHeapSize,sizes.tempTextureHeapSize,sizes.constantBufferSize);
#endif
            if(rc==XEFG_SWAPCHAIN_RESULT_ERROR_DEVICE_OUT_OF_MEMORY||
               (rc==XEFG_SWAPCHAIN_RESULT_SUCCESS&&!fgsize::tempFits(remaining,sizes.tempBufferHeapSize,
                   sizes.tempTextureHeapSize,sizes.constantBufferSize)))return fgsize::outOfMemory;
        }
        INTEL_OK(xefgSwapChainD3D12InitFromSwapChainDesc(handle,win,&d,nullptr,queue,factory,&p));
        INTEL_OK(xefgSwapChainD3D12GetSwapChainPtr(handle,IID_PPV_ARGS(&chain)));
        if(port){
            applied=4;
            if(int rc=applyCount())return rc;
        }
        if(setUiComposition&&setUiComposition(handle,XEFG_SWAPCHAIN_UI_COMPOSITION_STATE_DISABLED)<0)rejectedUi=true;
        xell_sleep_params_t params{};params.bLowLatencyMode=1;
        int sleepMode=xellSetSleepMode(latency,&params);
        if(sleepMode!=XELL_RESULT_SUCCESS){fail(sleepMode,0,-3);return -2000+sleepMode;}
        INTEL_OK(xefgSwapChainSetEnabled(handle,1));enabled=true;return 0;
    }
    int tag(ID3D12GraphicsCommandList* cmd,UINT id,ID3D12Resource* tex,xefg_swapchain_resource_type_t type,UINT w,UINT h){
        xefg_swapchain_d3d12_resource_data_t r{};r.type=type;r.pResource=tex;r.resourceSize={w,h};
        r.validity=XEFG_SWAPCHAIN_RV_ONLY_NOW;r.incomingState=D3D12_RESOURCE_STATE_COMMON;
        return xefgSwapChainD3D12TagFrameResource(handle,cmd,id,&r);
    }
    std::atomic<int> markerError{};
    std::atomic_flag failed=ATOMIC_FLAG_INIT;
    int tagHud(ID3D12GraphicsCommandList* cmd,UINT id,ID3D12Resource* clean,ID3D12Resource* ui,UINT w,UINT h){
        INTEL_OK(tag(cmd,id,clean,XEFG_SWAPCHAIN_RES_HUDLESS_COLOR,w,h));
        INTEL_OK(tag(cmd,id,ui,XEFG_SWAPCHAIN_RES_UI,w,h));
#ifdef FPCN_COMBO_TEST
        ++pairedInputs;
#endif
        return 0;
    }
    UINT errorId{};
    int errorStage{};
    void fail(int rc,UINT id,int stage){
        if(failed.test_and_set())return;
        errorId=id;errorStage=stage;
        markerError.store(rc);
    }
    void mark(UINT id,xell_latency_marker_type_t type){
        const int rc=xellAddMarkerData(latency,id,type);
        if(rc!=XELL_RESULT_SUCCESS)fail(rc,id,int(type));
    }
    void close(){
        if(enabled)xefgSwapChainSetEnabled(handle,0);
        if(handle)xefgSwapChainDestroy(handle);
        if(latency)xellDestroyContext(latency);
#ifdef SODIUM_XEMFG
        if(port)closeXeMfg();
#endif
        if(fg)FreeLibrary(fg);
        if(ll)FreeLibrary(ll);
    }
};
