// Run beside a staged dxgi.dll, unmodified Lightwarden and the 11-effect preset.
#include <windows.h>
#include <d3d11.h>
#include <wrl/client.h>
#include <reshade.hpp>
#include <chrono>
#include <cstdio>
#include <cstring>
using Microsoft::WRL::ComPtr;
using namespace reshade;
static float exposure;
static bool effects;
struct Setting {const char *file,*name; char kind; float low, high;};
#include "Controls.inc"
static unsigned total, active, finished, overlays, techniques;
static bool groupsTest, coldTest;
static void on_present(api::effect_runtime *rt) {
    effects=rt->get_effects_state();
    auto e=rt->find_uniform_variable("Lightwarden_Light.fx","LightExposure");
    if(e.handle)rt->get_uniform_value_float(e,&exposure,1);
    total = active = 0;
    rt->enumerate_techniques(nullptr, [](api::effect_runtime *r, api::effect_technique t) {
        ++total;
        if (r->get_technique_state(t)) ++active;
    });
}
static void on_overlay(api::effect_runtime *) { ++overlays; }
static void on_finish(api::effect_runtime *, api::command_list *, api::resource_view, api::resource_view) { ++finished; }
static void on_render(api::effect_runtime *, api::effect_technique, api::command_list *, api::resource_view, api::resource_view) {
    ++techniques;
}
#define CHECK(x) if (FAILED(x)) { printf("Failure at %d\n",__LINE__); return 1; }
static int run(HWND wnd) {
    total=active=finished=overlays=techniques=0;
    DXGI_SWAP_CHAIN_DESC desc={};
    desc.BufferDesc={960,544,{0,1},DXGI_FORMAT_R8G8B8A8_UNORM};
    desc.SampleDesc.Count=1;
    desc.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;
    desc.OutputWindow=wnd;
    desc.Windowed=TRUE;
    desc.BufferCount=2;
    ComPtr<ID3D11Device> dev;
    ComPtr<ID3D11DeviceContext> ctx;
    ComPtr<IDXGISwapChain> sc;
    CHECK(D3D11CreateDeviceAndSwapChain(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&desc,&sc,&dev,nullptr,&ctx));
    if ((!groupsTest&&!coldTest&&!GetModuleHandleW(L"Lightwarden.addon64")) || !register_addon(GetModuleHandleW(nullptr))) return 2;
    register_event<addon_event::reshade_present>(on_present);
    register_event<addon_event::reshade_overlay>(on_overlay);
    register_event<addon_event::reshade_finish_effects>(on_finish);
    register_event<addon_event::reshade_render_technique>(on_render);
    ComPtr<ID3D11Texture2D> back;
    ComPtr<ID3D11RenderTargetView> view;
    CHECK(sc->GetBuffer(0,IID_PPV_ARGS(&back)));
    CHECK(dev->CreateRenderTargetView(back.Get(),nullptr,&view));
    D3D11_QUERY_DESC qd={D3D11_QUERY_EVENT};
    ComPtr<ID3D11Query> fence;
    CHECK(dev->CreateQuery(&qd,&fence));
    using clock=std::chrono::steady_clock;
    auto start=clock::now(), begin=start;
    unsigned frames=0, initialDraws=0;
    while(clock::now()-start<std::chrono::seconds(45)) {
        const float color[]={0.8f,0.5f,0.4f,1};
        ctx->ClearRenderTargetView(view.Get(),color);
        CHECK(sc->Present(0,0));
        if(active!=(groupsTest?12:11)){ Sleep(2); continue; }
        if(++frames==30 || frames==210) {
            ctx->End(fence.Get());
            ctx->Flush();
            HRESULT hr;
            while((hr=ctx->GetData(fence.Get(),nullptr,0,0))==S_FALSE && clock::now()-start<std::chrono::seconds(45)) Sleep(1);
            if(hr!=S_OK)return 3;
            if(frames==210) break;
            initialDraws=techniques;
            techniques=finished=overlays=0;
            begin=clock::now();
        }
    }
    printf("frames=%u active=%u finish=%u overlay=%u render=%u batch_ms_per_frame=%.4f\n",frames,active,finished,overlays,techniques,std::chrono::duration<double,std::milli>(clock::now()-begin).count()/180);
    const bool dedicated=GetModuleHandleW(L"SodiumLightApi.dll")!=nullptr;
    const bool timing=frames==210 && total==16 && overlays==180 &&
        (dedicated ? !effects && !initialDraws && !finished && !techniques : finished==180 && techniques==1980);
    wchar_t name[80];
    swprintf_s(name,L"Local\\SodiumXIV.Light.%lu",GetCurrentProcessId());
    HANDLE file=OpenFileMappingW(FILE_MAP_ALL_ACCESS,FALSE,name);
    if(!file)return 10;
    auto c=static_cast<DWORD*>(MapViewOfFile(file,FILE_MAP_ALL_ACCESS,0,0,360));
    if(!c || c[0]!=0x584C5753 || c[1]!=layout)return 11;
    const float original=exposure;
    if(c[13]!=(dedicated?1u:0u)||c[88]!=(dedicated?0u:1u))return 14;
    if(dedicated){
        printf("cold master=%lu effects=%d initial draws=%u steady draws=%u\n",c[14],effects,initialDraws,techniques);
        if(!timing||c[14]!=2)return 19;
    }
    *reinterpret_cast<HWND*>(c+8)=wnd;
    if(groupsTest){
        if(dedicated || c[15]!=0x31475846)return 15;
        for(DWORD mode:{3u,1u,2u,3u,0u}){
            *reinterpret_cast<UINT64*>(c+86)=GetTickCount64();
            InterlockedExchange(reinterpret_cast<LONG*>(c+80),mode|8);
            for(int i=0;i<40;++i){CHECK(sc->Present(0,0));Sleep(2);}
            techniques=0;
            for(int i=0;i<4;++i){CHECK(sc->Present(0,0));}
            const float a=reinterpret_cast<float*>(c)[82],b=reinterpret_cast<float*>(c)[83];
            printf("mode=%u active=%u draws=%u overlap=%lu LW=%.4f user=%.4f\n",mode,active,techniques,c[81],a,b);
            if(!effects||active!=12||techniques!=4*(mode==1?11:mode==2?1:12))return 16;
            if(mode && (!(mode&1)!=(a==0) || !(mode&2)!=(b==0) || (mode==3)!=!!(c[81]&1)))return 17;
        }
        *reinterpret_cast<UINT64*>(c+86)=GetTickCount64();
        InterlockedExchange(reinterpret_cast<LONG*>(c+89),1);
        CHECK(sc->Present(0,0));
        if(c[89]!=2)return 18;
        printf("ReShade overlay request accepted\n");
        UnmapViewOfFile(c); CloseHandle(file);
        unregister_addon(GetModuleHandleW(nullptr));
        return 0;
    }
    for(DWORD state:{2u,1u,2u,1u,0u}){
        InterlockedExchange(reinterpret_cast<LONG*>(c+14),state);
        CHECK(sc->Present(0,0));
        techniques=0;
        for(int i=0;i<4;i++){CHECK(sc->Present(0,0));}
        const bool expected=!(dedicated && state==2);
        printf("master=%lu effects=%d preset=%u rendered=%u\n",state,effects,active,techniques);
        if(effects!=expected || active!=11 || techniques!=(expected?44u:0u) || exposure!=original)return 13;
    }
    c[2]=1; c[3]=std::size(settings);
    *reinterpret_cast<UINT64*>(c+4)=GetTickCount64();
    *reinterpret_cast<HWND*>(c+8)=wnd;
    for(unsigned i=0;i<std::size(settings);++i)
        reinterpret_cast<float*>(c+16)[i]=!strcmp(settings[i].name,"LightExposure")?1.75f:settings[i].low;
    InterlockedExchange(reinterpret_cast<LONG*>(c+2),2);
    for(int i=0;i<3;i++) { CHECK(sc->Present(0,0)); }
    printf("controls=%lu/%lu exposure=%.3f enabled=%u\n",c[7],c[3],exposure,active);
    bool changed=c[6]==2 && c[7]==c[3] && exposure==1.75f && active==0;
    *reinterpret_cast<UINT64*>(c+4)=0;
    for(int i=0;i<3;i++) { CHECK(sc->Present(0,0)); }
    UnmapViewOfFile(c);
    CloseHandle(file);
    if(!changed || exposure!=original || active!=11)return 12;
    unregister_event<addon_event::reshade_render_technique>(on_render);
    unregister_event<addon_event::reshade_finish_effects>(on_finish);
    unregister_event<addon_event::reshade_overlay>(on_overlay);
    unregister_event<addon_event::reshade_present>(on_present);
    unregister_addon(GetModuleHandleW(nullptr));
    return timing ? 0 : 4;
}
int main(int argc, char **argv) {
    groupsTest=argc==2 && strcmp(argv[1],"groups")==0;
    coldTest=argc==2 && strcmp(argv[1],"cold")==0;
    // Require both imports during process startup. A duplicate ReShadeVersion
    // used to terminate the process with STATUS_DLL_INIT_FAILED before main.
    const auto proxy=GetModuleHandleW(L"dxgi.dll");
    if(!proxy || GetProcAddress(proxy,"ReShadeVersion") || GetProcAddress(proxy,"ReShadeRegisterAddon"))return 6;
    const auto route=reinterpret_cast<const volatile LONG *>(GetProcAddress(proxy,"SodiumLightRoute"));
    const bool external=GetProcAddress(GetModuleHandleW(L"d3d11.dll"),"ReShadeVersion")!=nullptr;
    if(!route || (external && *route!=2))return 7;
    {
        ComPtr<IDXGIFactory1> factory;
        CHECK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    }
    if(argc==2 && strcmp(argv[1],"missing")==0)
        return *route==4 && !GetModuleHandleW(L"SodiumLightApi.dll") ? 0 : 9;
    if(*route!=(external?2:1) || !!GetModuleHandleW(L"SodiumLightApi.dll")==external)return 8;
    printf("DXGI route=%ld external=%d\n",*route,external);
    for (int i=0;i<(argc>1&&!groupsTest?3:1);++i) {
        HWND wnd=CreateWindowW(L"STATIC", L"SodiumLight test", WS_POPUP,0,0,960,544,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);
        if(!wnd)return 5;
        int result=run(wnd);
        DestroyWindow(wnd);
        // The public add-on can retain a module reference through process exit.
        // Test device recreation without touching anyone else's reference count.
        printf("cycle=%d resident_after_device_release=%d\n",i+1,GetModuleHandleW(L"Lightwarden.addon64")!=nullptr);
        if(result)return result;
    }
    return 0;
}
