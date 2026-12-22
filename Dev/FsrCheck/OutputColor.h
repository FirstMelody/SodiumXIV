#pragma once
// Stable bridge errors. The managed client distinguishes a change during
// ResizeBuffers from a surface that can never be submitted to this backend.
namespace fgcolor {
inline constexpr int invalidSurface=-4101, changed=-4102, unsupportedSpace=-4103,
    incompatibleBackend=-4104, wrongTarget=-4105, unavailableDisplay=-4106,
    hiddenImage=-4111;
inline constexpr auto sdr=DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709;
inline constexpr auto pq=DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020;
inline constexpr auto linear=DXGI_COLOR_SPACE_RGB_FULL_G10_NONE_P709;

struct Info {
    DXGI_FORMAT reported{},actual{};
    UINT samples{};
    DXGI_COLOR_SPACE_TYPE space=sdr;
    UINT width{},height{};
};
static_assert(sizeof(Info)==6*sizeof(UINT));

// DXGI exposes no GetColorSpace1 on the source swap chain. An 8-bit game
// stays SDR even on an HDR desktop. RGB10 is ambiguous, so consult the
// source first, then the monitor that owns the game HWND.
// RenoDX src/utils/swapchain.hpp writes SKID_SWAP_CHAIN_COLOR_SPACE after
// SetColorSpace1. This belongs to the input chain, never the output window.
inline constexpr GUID sourceSpaceId={0x018b57e4,0x1493,0x4953,{0xad,0xf2,0xde,0x6d,0x99,0xcc,0x05,0xe5}};
inline UINT sourceEncoding(IDXGISwapChain* sc){
    DXGI_COLOR_SPACE_TYPE value{};
    UINT bytes=sizeof(value);
    if(!sc||sc->GetPrivateData(sourceSpaceId,&bytes,&value)!=S_OK||bytes!=sizeof(value))return 0;
    return value==pq?2u:value==sdr?1u:0u;
}
struct Color {
    DXGI_FORMAT format=DXGI_FORMAT_R8G8B8A8_UNORM;
    DXGI_COLOR_SPACE_TYPE space=sdr;
    bool pqBlend=false; // the UI layer is composed over PQ values
    float minNits{},maxNits=80;
    bool followSource=false;
    UINT sourceMode=0,desktopMode=0;
    ULONGLONG nextSourceCheck=0;
    bool sourceChanged(IDXGISwapChain* sc,ULONGLONG now){
        if(!followSource||now<nextSourceCheck)return false;
        nextSourceCheck=now+500;
        auto mode=sourceEncoding(sc);
        if(mode==sourceMode)return false;
        sourceMode=mode;
        return (mode?mode:desktopMode)!=(space==pq?2u:1u);
    }
    bool hdr()const{return space==pq||space==linear;}
    bool wide()const{return format!=DXGI_FORMAT_R8G8B8A8_UNORM;}
    // Two alpha bits cannot hold the coverage of a translucent window, and Streamline
    // rules RGB10A2 out for this layer. The CUDA backend only blends a layer in the
    // output's own format, so its coverage is rounded instead (UiComposition.h).
    // Standalone output copies this image to the back buffer.
    DXGI_FORMAT uiFormat(bool unified,bool cuda)const{
        return unified&&!cuda&&format==DXGI_FORMAT_R10G10B10A2_UNORM?DXGI_FORMAT_R16G16B16A16_FLOAT:format;
    }
    bool supports(bool xe,bool compatDlss)const{
        return space!=linear||(!xe&&!compatDlss);
    }
    bool matches(const D3D11_TEXTURE2D_DESC& d)const{
        return d.Format==format&&d.SampleDesc.Count==1&&d.ArraySize==1&&d.MipLevels==1;
    }
    int select(const D3D11_TEXTURE2D_DESC& d,const DXGI_OUTPUT_DESC1* display,UINT rgb10=0){
        followSource=false;
        format=d.Format;
        if(!matches(d))return invalidSurface;
        space=sdr;minNits=0;maxNits=80;
        switch(format){
        case DXGI_FORMAT_R8G8B8A8_UNORM:break;
        case DXGI_FORMAT_R10G10B10A2_UNORM:
            // 0 follows the monitor, 1 is an explicit SDR override for
            // high-precision games and 2 is an explicit HDR10 source.
            if(rgb10==1)break;
            if(!display&&rgb10!=2)return unavailableDisplay;
            if(rgb10==2||display->ColorSpace==pq)space=pq;
            break;
        case DXGI_FORMAT_R16G16B16A16_FLOAT:space=linear;break;
        default:return invalidSurface;
        }
        pqBlend=space==pq;
        if(hdr()){
            maxNits=display&&display->MaxLuminance>=80&&display->MaxLuminance<=10000?display->MaxLuminance:1000;
            if(display&&display->MinLuminance>0&&display->MinLuminance<maxNits)minNits=display->MinLuminance;
        }
        return 0;
    }
    void transfer(ffxDispatchDescFrameGeneration& gen)const{
        gen.backbufferTransferFunction=space==pq?FFX_API_BACKBUFFER_TRANSFER_FUNCTION_PQ:
            space==linear?FFX_API_BACKBUFFER_TRANSFER_FUNCTION_SCRGB:FFX_API_BACKBUFFER_TRANSFER_FUNCTION_SRGB;
        gen.minMaxLuminance[0]=minNits;gen.minMaxLuminance[1]=maxNits;
    }
    int configure(IDXGISwapChain4* chain,UINT width,UINT height,std::atomic<unsigned>& error)const{
        // A second add-on may also have replaced the output. Never issue a
        // cross-format CopyResource (void, silently discarded by the driver).
        ComPtr<ID3D12Resource> image;
        HRESULT hr=chain->GetBuffer(0,IID_PPV_ARGS(&image));
        if(FAILED(hr)){error=hr;return wrongTarget;}
        const auto d=image->GetDesc();
        if(d.Format!=format||d.Width!=width||d.Height!=height||d.SampleDesc.Count!=1){
            error=d.Format;return wrongTarget;
        }
        if(!wide())return 0;
        UINT support{};
        hr=chain->CheckColorSpaceSupport(space,&support);
        if(SUCCEEDED(hr)&&!(support&DXGI_SWAP_CHAIN_COLOR_SPACE_SUPPORT_FLAG_PRESENT))hr=DXGI_ERROR_UNSUPPORTED;
        if(SUCCEEDED(hr))hr=chain->SetColorSpace1(space);
        if(FAILED(hr)){error=hr;return unsupportedSpace;}
        return 0;
    }
};

struct Display {
    ComPtr<IDXGIFactory1> factory;
    HMONITOR monitor{};
    ULONGLONG nextCheck{};
    bool read(HWND owner,DXGI_OUTPUT_DESC1& result){
        monitor=MonitorFromWindow(owner,MONITOR_DEFAULTTONEAREST);
        if(!monitor||FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))))return false;
        for(UINT i=0;;i++){
            ComPtr<IDXGIAdapter1> adapter;
            if(FAILED(factory->EnumAdapters1(i,&adapter)))break;
            for(UINT j=0;;j++){
                ComPtr<IDXGIOutput> base;
                if(FAILED(adapter->EnumOutputs(j,&base)))break;
                ComPtr<IDXGIOutput6> output;
                if(SUCCEEDED(base.As(&output))&&SUCCEEDED(output->GetDesc1(&result))&&result.Monitor==monitor)return true;
            }
        }
        return false;
    }
    bool stale(HWND owner,ULONGLONG now){
        if(!factory||now<nextCheck)return false;
        nextCheck=now+1000;
        return !factory->IsCurrent()||MonitorFromWindow(owner,MONITOR_DEFAULTTONEAREST)!=monitor;
    }
};
inline HRESULT probe(IDXGISwapChain* sc,const DXGI_SWAP_CHAIN_DESC& desc,Color& color,Display& output,Info* info,UINT rgb10=0){
    // ReShade can deliberately report the game's original RGBA8 descriptor
    // while RenoDX has upgraded buffer zero to RGB10. Release it before launch.
    ComPtr<ID3D11Texture2D> back;
    HRESULT hr=sc->GetBuffer(0,IID_PPV_ARGS(&back));
    if(FAILED(hr))return hr;
    D3D11_TEXTURE2D_DESC d{};back->GetDesc(&d);
    if(info)*info={desc.BufferDesc.Format,d.Format,d.SampleDesc.Count,sdr,d.Width,d.Height};
    if(d.Width!=desc.BufferDesc.Width||d.Height!=desc.BufferDesc.Height)return E_INVALIDARG;
    DXGI_OUTPUT_DESC1 display{};
    const bool found=(d.Format==DXGI_FORMAT_R10G10B10A2_UNORM||d.Format==DXGI_FORMAT_R16G16B16A16_FLOAT)&&
        output.read(desc.OutputWindow,display);
    const bool automatic=d.Format==DXGI_FORMAT_R10G10B10A2_UNORM&&rgb10==0;
    const UINT encoding=automatic?sourceEncoding(sc):rgb10;
    int rc=color.select(d,found?&display:nullptr,encoding);
    if(!rc&&automatic){
        color.followSource=true;
        color.sourceMode=encoding;
        color.desktopMode=found?(display.ColorSpace==pq?2u:1u):0;
        color.nextSourceCheck=0;
    }
    if(info)info->space=color.space;
    return rc;
}
}
