#include <windows.h>
#include <d3d12.h>
#include <dxgi1_6.h>
#include <wrl/client.h>
#include <cstdio>
#include <filesystem>
#include <sl.h>
#include <sl_helpers.h>
#include <sl_dlss_g.h>
#include <sl_reflex.h>
#include <sl_pcl.h>

using Microsoft::WRL::ComPtr;
#include "Runtime.h"

static bool sm86(LUID target) {
    static auto cuda = LoadLibraryExW(L"nvcuda.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!cuda) return false;
    auto init = (int(*)(unsigned))GetProcAddress(cuda,"cuInit");
    auto count = (int(*)(int*))GetProcAddress(cuda,"cuDeviceGetCount");
    auto luid = (int(*)(char*,unsigned*,int))GetProcAddress(cuda,"cuDeviceGetLuid");
    auto attr = (int(*)(int*,int,int))GetProcAddress(cuda,"cuDeviceGetAttribute");
    int n = 0;
    if (!init || !count || !luid || !attr || init(0) || count(&n)) return false;
    for (int i=0; i<n; ++i) {
        LUID id{};
        unsigned mask{};
        int major{},minor{};
        if (!luid((char*)&id,&mask,i) && !memcmp(&id,&target,sizeof(id))
            && !attr(&major,75,i) && !attr(&minor,76,i))
            return major == 8 && minor == 6;
    }
    return false;
}

static bool testCamera() {
    using namespace DirectX;
    float matrices[32]{};
    auto set=[&](XMMATRIX v,XMMATRIX p) {
        XMFLOAT4X4 data[2];
        XMStoreFloat4x4(data,v);
        XMStoreFloat4x4(data+1,p);
        memcpy(matrices,data,sizeof(data));
    };
    auto projection=XMMatrixPerspectiveFovRH(1.f,16.f/9.f,1000.f,.1f);
    set(XMMatrixIdentity(),projection);
    sodium::Frame f{};
    f.camera=matrices;
    f.width=1920; f.height=1080; f.rw=1280; f.rh=720;
    f.mx=1; f.my=-1;
    sodium::History h{};
    sl::Constants c{};
    if (!h.prepare(f,c) || c.reset!=sl::eTrue || c.depthInverted!=sl::eTrue ||
        fabsf(c.cameraNear-.1f)>.001f || fabsf(c.cameraFar-1000.f)>.1f ||
        c.mvecScale.x!=1.f/1280 || c.mvecScale.y!=-1.f/720) return false;
    set(XMMatrixTranslation(1,0,0),projection);
    if (!h.prepare(f,c) || c.reset!=sl::eFalse || c.cameraPos.x!=-1) return false;
    // Mirror the plugin's signed pixel scale under a moving camera.
    for(unsigned i=0;i<360;i++){
        set(XMMatrixRotationY(i*XM_PI/180.f),projection);
        f.mx=float(f.rw);f.my=-float(f.rh);
        if(!h.prepare(f,c)||c.reset!=sl::eFalse||c.mvecScale.x!=1||c.mvecScale.y!=-1)return false;
        XMFLOAT4X4 forward,back;
        memcpy(&forward,&c.clipToPrevClip,64);memcpy(&back,&c.prevClipToClip,64);
        auto pair=XMLoadFloat4x4(&forward)*XMLoadFloat4x4(&back);
        for(int k=0;k<4;k++)
            if(!XMVector4NearEqual(pair.r[k],XMMatrixIdentity().r[k],XMVectorReplicate(.001f)))return false;
    }
    f.rw=1200;
    if (!h.prepare(f,c) || c.reset!=sl::eTrue) return false;
    set(XMMatrixIdentity(),XMMatrixPerspectiveFovLH(1.f,1.f,.2f,200.f));
    f.reset=true;
    if (!h.prepare(f,c) || c.reset!=sl::eTrue || c.depthInverted!=sl::eFalse) return false;
    matrices[0]=0;
    return !h.prepare(f,c);
}

static bool testBinding(HMODULE dll, IDXGIFactory1* factory, IDXGIAdapter1* gpu) {
    ComPtr<ID3D12Device> device;
    ComPtr<IDXGIFactory2> proxy;
    if (FAILED(D3D12CreateDevice(gpu,D3D_FEATURE_LEVEL_11_0,IID_PPV_ARGS(&device))) ||
        FAILED(factory->QueryInterface(IID_PPV_ARGS(&proxy)))) return false;
    sodium::Backend backend;
    auto r=backend.bind(dll,device.Get(),proxy);
    printf("Streamline D3D12 binding %s\n",sl::getResultAsStr(r));
    return r==sl::Result::eOk;
}

int main(int argc,char** argv) {
    if(argc==2 && !strcmp(argv[1],"--camera")){
        float data[32]{};
        sodium::Frame f{};
        f.width=1920;f.height=1009;f.rw=1534;f.rh=806;
        f.mx=1;f.my=-1;f.camera=data;
        sodium::History history{};
        sl::Constants c{};
        for(int i=0;i<32;i++)if(scanf_s("%f",&data[i])!=1)return 9;
        bool ok=history.prepare(f,c);
        printf("camera accepted=%d near=%g far=%g\n",int(ok),c.cameraNear,c.cameraFar);
        return ok?0:10;
    }
    if(argc==2 && (!strcmp(argv[1],"--host")||!strcmp(argv[1],"--resident"))){
        ComPtr<IDXGIFactory1> factory;
        if(FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))))return 7;
        ComPtr<IDXGIAdapter1> adapter;
        for(UINT i=0;SUCCEEDED(factory->EnumAdapters1(i,adapter.ReleaseAndGetAddressOf()));i++){
            DXGI_ADAPTER_DESC1 desc{};
            if(FAILED(adapter->GetDesc1(&desc))||desc.VendorId!=0x10de)continue;
            if(!strcmp(argv[1],"--resident")){
                auto folder=std::filesystem::current_path();
                auto library=LoadLibraryW((folder.parent_path()/L"FsrCheck"/L"SodiumStreamlineHost.dll").c_str());
                auto api=sodium::queryHost(library);
                if(!api)return 11;
                int previous{};
                for(int pass=0;pass<3;++pass){
                    if(api->acquire()!=0)return 12;
                    ComPtr<ID3D12Device> device;
                    UINT detail{};
                    int result=api->open((folder/L"sl.interposer.dll").c_str(),desc.AdapterLuid,2,0x408,device.GetAddressOf(),&detail);
                    api->release();
                    printf("Resident admission %d: %d (SDK %u)\n",pass,result,detail);
                    if((result&&result!=-3104&&result!=-3105)||(pass&&previous!=result)||api->busy())return 13;
                    previous=result;
                }
                return 0;
            }
            sodium::Runtime host;
            int rc=host.open((std::filesystem::current_path()/L"sl.interposer.dll").c_str(),desc.AdapterLuid);
            printf("Sodium host admission %d\n",rc);
            return rc==0||rc==-3104||rc==-3105 ? 0:8;
        }
        return 0;
    }
    if (!testCamera()) return 5;
    puts("Camera tests passed");
    if(argc==2&&!strcmp(argv[1],"--camera-test"))return 0;
    auto dir = std::filesystem::current_path();
    auto dll = LoadLibraryExW((dir/L"sl.interposer.dll").c_str(),nullptr,
        LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!dll) return 1;
    auto init = (PFun_slInit*)GetProcAddress(dll,"slInit");
    auto supported = (PFun_slIsFeatureSupported*)GetProcAddress(dll,"slIsFeatureSupported");
    auto shutdown = (PFun_slShutdown*)GetProcAddress(dll,"slShutdown");
    if (!init || !supported || !shutdown) return 2;
    sl::Preferences prefs{};
    const wchar_t* paths[]{dir.c_str()};
    const sl::Feature features[]{sl::kFeatureDLSS_G,sl::kFeatureReflex,sl::kFeaturePCL};
    prefs.pathsToPlugins = paths;
    prefs.numPathsToPlugins = 1;
    prefs.featuresToLoad = features;
    prefs.numFeaturesToLoad = std::size(features);
    using F = sl::PreferenceFlags;
    prefs.flags = F::eUseManualHooking | F::eUseDXGIFactoryProxy |
        F::eUseFrameBasedResourceTagging | F::eDisableCLStateTracking;
    prefs.engine = sl::EngineType::eCustom;
    prefs.engineVersion = "SodiumXIV-dev";
    prefs.projectId = "48e01768-e44b-4194-978f-4ff90ab124ef";
    prefs.renderAPI = sl::RenderAPI::eD3D12;
    auto result = init(prefs,sl::kSDKVersion);
    printf("Streamline init %s\n",sl::getResultAsStr(result));
    if (result != sl::Result::eOk) return 3;
    ComPtr<IDXGIFactory1> factory;
    HRESULT hr = CreateDXGIFactory1(IID_PPV_ARGS(&factory));
    bool bindingOk=true;
    if (SUCCEEDED(hr)) {
        ComPtr<IDXGIAdapter1> gpu;
        for (UINT i=0; SUCCEEDED(hr=factory->EnumAdapters1(i,gpu.ReleaseAndGetAddressOf())); ++i) {
            DXGI_ADAPTER_DESC1 desc{};
            if (FAILED(gpu->GetDesc1(&desc)) || desc.VendorId != 0x10de) continue;
            sl::AdapterInfo info{};
            info.deviceLUID = (uint8_t*)&desc.AdapterLuid;
            info.deviceLUIDSizeInBytes = sizeof(LUID);
            auto fg = supported(sl::kFeatureDLSS_G,info);
            printf("%ls LUID=%08x:%08x DLSS-G=%s Reflex=%s SM86=%d\n",desc.Description,desc.AdapterLuid.HighPart,desc.AdapterLuid.LowPart,sl::getResultAsStr(fg),
                sl::getResultAsStr(supported(sl::kFeatureReflex,info)),sm86(desc.AdapterLuid));
            if (fg==sl::Result::eOk && supported(sl::kFeatureReflex,info)==sl::Result::eOk) {
                bindingOk=testBinding(dll,factory.Get(),gpu.Get());
                hr=DXGI_ERROR_NOT_FOUND;
                break;
            }
        }
    }
    factory.Reset();
    return shutdown()==sl::Result::eOk && bindingOk && hr==DXGI_ERROR_NOT_FOUND ? 0 : 4;
}
