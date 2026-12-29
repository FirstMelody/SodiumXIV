// External ReShade 6.8.0, real DX11 Generic Depth. A full allocation with a
// smaller viewport imitates the game's pre-upscale depth. No game required.
#include <windows.h>
#include <d3d11.h>
#include <d3dcompiler.h>
#include <wrl/client.h>
#include <reshade.hpp>
#include <algorithm>
#include <cstdio>
#include <cstdlib>
using Microsoft::WRL::ComPtr;
using namespace reshade;
constexpr UINT W=2560,H=1440;
static int target=-1,ghost=-1,ghostHalf=-1;
static bool occlusion;
static unsigned samples;
static api::effect_runtime *runtime;
static ComPtr<ID3D11Texture2D> readback;
static void finish(api::effect_runtime *rt,api::command_list *cmd,api::resource_view view,api::resource_view){
    runtime=rt;
    auto ctx=reinterpret_cast<ID3D11DeviceContext*>(cmd->get_native());
    auto color=reinterpret_cast<ID3D11Texture2D*>(rt->get_device()->get_resource_from_view(view).handle);
    if(!readback){
        D3D11_TEXTURE2D_DESC d{};color->GetDesc(&d);
        d.Usage=D3D11_USAGE_STAGING;d.BindFlags=d.MiscFlags=0;d.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
        ComPtr<ID3D11Device> dev;ctx->GetDevice(&dev);
        if(FAILED(dev->CreateTexture2D(&d,nullptr,&readback)))return;
    }
    ctx->CopyResource(readback.Get(),color);
    D3D11_MAPPED_SUBRESOURCE m{};
    if(FAILED(ctx->Map(readback.Get(),0,D3D11_MAP_READ,0,&m)))return;
    auto red=[&](int x,int y){return int(static_cast<BYTE*>(m.pData)[y*m.RowPitch+4*x]);};
    // Ambient occlusion darkens the outline, not the object. Take the darkest
    // pixel around each position.
    auto darkest=[&](int l,int t,int r,int b){
        int v=255;
        for(int y=t;y<b;++y)for(int x=l;x<r;++x)v=std::min(v,red(x,y));
        return v;
    };
    if(occlusion){target=darkest(1100,740,1460,990);ghost=darkest(658,443,873,592);}
    else{target=red(1280,864);ghost=red(765,517);ghostHalf=red(640,432);}
    ctx->Unmap(readback.Get(),0);
    ++samples;
}
#define CHECK(x) do{if(FAILED(x)){printf("Failure at %d\n",__LINE__);return 1;}}while(0)
static api::resource_view replacement{};
static void rebind(api::effect_runtime *rt,api::command_list*,api::resource_view,api::resource_view){
    if(replacement.handle)rt->update_texture_bindings("LIGHTWARDEN_MOTION",replacement,replacement);
}

template<class Draw>
static int testMotion(const char *scenario,ID3D11Device *dev,ID3D11DeviceContext *ctx,IDXGISwapChain *sc,DWORD *data,Draw draw){
    auto q=reinterpret_cast<UINT64*>(data);
    auto seq=reinterpret_cast<LONG*>(data+91);
    // Lightwarden normally supplies its own separate SRV-only copy of the
    // game's velocity. Exercise that path without shipping the game or LW.
    if(data[103]!=1)return 30;
    constexpr auto effect="Lightwarden_MotionBlur.fx";
    auto tech=runtime->find_technique(effect,"Lightwarden_MotionBlur");
    auto ready=runtime->find_uniform_variable(effect,"LW_Motion");
    auto tex=runtime->find_texture_variable(effect,"LWMB_MotionTex");
    if(!tech.handle||!ready.handle||!tex.handle)return 31;
    ComPtr<ID3D11Texture2D> velocity,copy;
    ComPtr<ID3D11ShaderResourceView> direct,mirror;
    D3D11_TEXTURE2D_DESC d{W,H,1,1,DXGI_FORMAT_R16G16_FLOAT,{1,0},D3D11_USAGE_DEFAULT};
    d.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET;
    CHECK(dev->CreateTexture2D(&d,nullptr,&velocity));
    CHECK(dev->CreateShaderResourceView(velocity.Get(),nullptr,&direct));
    d.BindFlags=D3D11_BIND_SHADER_RESOURCE;
    CHECK(dev->CreateTexture2D(&d,nullptr,&copy));
    CHECK(dev->CreateShaderResourceView(copy.Get(),nullptr,&mirror));
    ComPtr<ID3D11RenderTargetView> output;
    CHECK(dev->CreateRenderTargetView(velocity.Get(),nullptr,&output));
    const float zero[4]{};
    DWORD pixels[16*16];
    std::fill_n(pixels,16*16,0x3c00u); // half2(1,0)
    enum Mode { NoFrame, Direct, Copy, WrongSource, NoVelocity, NoBridge, Half, Stale, Unmatched, Off, Disabled, Rebound, Again };
    const DWORD statuses[]={0,1,1,3,3,6,1,0,8,7,5,9,1};
    const DWORD depth=!strcmp(scenario,"motion")?6:!strcmp(scenario,"motion-manual")?2:1;
    for(int phase=NoFrame;phase<=Again;++phase){
        const bool half=phase==Half;
        UINT x=half?640:765,y=half?432:517;
        D3D11_BOX rect{x-8,y-8,0,x+8,y+8,1};
        ctx->ClearRenderTargetView(output.Get(),zero);
        ctx->UpdateSubresource(velocity.Get(),0,&rect,pixels,16*4,0);
        ctx->CopyResource(copy.Get(),velocity.Get());
        api::resource_view original{reinterpret_cast<UINT64>(
            phase==Direct||phase==WrongSource?direct.Get():mirror.Get())};
        runtime->update_texture_bindings("LIGHTWARDEN_MOTION",original,original);
        replacement={phase==Rebound?reinterpret_cast<UINT64>(direct.Get()):0};
        runtime->set_effects_state(phase!=Off);
        runtime->set_technique_state(tech,phase!=Disabled);
        runtime->set_uniform_value_bool(ready,phase!=NoBridge);
        for(int i=0;i<3;++i){
            draw();
            InterlockedExchange(seq,1);
            q[48]=GetTickCount64()-(phase==Stale?500:0);
            data[98]=half?1280:1530;data[99]=half?720:861;
            data[100]=phase==Unmatched?1920:W;data[101]=phase==Unmatched?1080:H;
            q[52]=phase==NoVelocity?0:phase==WrongSource?q[47]:reinterpret_cast<UINT64>(velocity.Get());
            InterlockedExchange(seq,phase==NoFrame?0:2+phase*10+i*2);
            target=ghost=ghostHalf=-1;
            CHECK(sc->Present(0,0));
            api::resource_view restored{},alt{};
            runtime->get_texture_binding(tex,&restored,&alt);
            auto expected=phase==Rebound?replacement:original;
            if(restored!=expected||alt!=expected)return 32;
        }
        printf("phase=%d depth=%lu motion=%lu object=%d ghost=%d half=%d\n",phase,data[102],data[106],target,ghost,ghostHalf);
        if(data[106]!=statuses[phase])return 40+phase;
        if(statuses[phase]==1&&(data[102]!=depth||target<0||target>10||ghost<240||ghostHalf<240))return 60+phase;
        if((phase==NoFrame||phase==WrongSource||phase==NoVelocity||phase==Stale||phase==Unmatched||phase==Rebound)&&
           (target<240||ghost<0||ghost>10))return 80+phase;
        if((phase==Off||phase==Unmatched)&&data[102]!=statuses[phase])return 33;
    }
    runtime->update_texture_bindings("LIGHTWARDEN_MOTION",{},{});
    return 0;
}

int main(int argc,char **argv){
    if(argc!=2)return 1;
    const bool backup=!strncmp(argv[1],"backup",6);
    const bool motion=!strncmp(argv[1],"motion",6);
    occlusion=!strcmp(argv[1],"mxao");
    const bool manual=!strcmp(argv[1],"manual")||!strcmp(argv[1],"effect")||!strcmp(argv[1],"offset");
    const DWORD bypass=manual?2:0;
    const char *fx=occlusion?"MartysMods_MXAO.fx":"DepthProbe.fx",*tech=occlusion?"MartysMods_MXAO":"DepthProbe";
    // Occlusion needs a wall behind the object and is invisible on pure white.
    const float wall=occlusion?.9533f:1.f;
    const int dark=occlusion?118:60,clear=occlusion?122:240;
    HWND wnd=CreateWindowW(L"STATIC",L"Depth test",WS_POPUP,0,0,W,H,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);
    DXGI_SWAP_CHAIN_DESC scd{};
    scd.BufferDesc={W,H,{0,1},DXGI_FORMAT_R8G8B8A8_UNORM};
    scd.SampleDesc.Count=1;scd.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;
    scd.OutputWindow=wnd;scd.Windowed=TRUE;scd.BufferCount=2;
    ComPtr<ID3D11Device> dev;
    ComPtr<ID3D11DeviceContext> ctx;
    ComPtr<IDXGISwapChain> sc;
    CHECK(D3D11CreateDeviceAndSwapChain(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&scd,&sc,&dev,nullptr,&ctx));
    if(!register_addon(GetModuleHandleW(nullptr)))return 2;
    if(motion)register_event<addon_event::reshade_begin_effects>(rebind);
    register_event<addon_event::reshade_finish_effects>(finish);
    ComPtr<ID3D11Texture2D> back,z;
    ComPtr<ID3D11RenderTargetView> rtv;
    ComPtr<ID3D11DepthStencilView> dsv;
    CHECK(sc->GetBuffer(0,IID_PPV_ARGS(&back)));
    CHECK(dev->CreateRenderTargetView(back.Get(),nullptr,&rtv));
    D3D11_TEXTURE2D_DESC d{W,H,1,1,DXGI_FORMAT_R24G8_TYPELESS,{1,0},D3D11_USAGE_DEFAULT,D3D11_BIND_DEPTH_STENCIL|D3D11_BIND_SHADER_RESOURCE};
    CHECK(dev->CreateTexture2D(&d,nullptr,&z));
    D3D11_DEPTH_STENCIL_VIEW_DESC v{DXGI_FORMAT_D24_UNORM_S8_UINT,D3D11_DSV_DIMENSION_TEXTURE2D};
    CHECK(dev->CreateDepthStencilView(z.Get(),&v,&dsv));
    const char shader[]=R"(
        float4 main(uint i:SV_VertexID):SV_Position{
            float2 pos[6]={float2(-.1,-.1),float2(.1,-.1),float2(.1,-.3),float2(-.1,-.1),float2(.1,-.3),float2(-.1,-.3)};
            return float4(pos[i],DEPTH,1);
        })";
    const D3D_SHADER_MACRO macros[]={{"DEPTH",occlusion?".9521":".15"},{}};
    ComPtr<ID3DBlob> code;
    CHECK(D3DCompile(shader,sizeof(shader)-1,nullptr,macros,nullptr,"main","vs_5_0",0,0,&code,nullptr));
    ComPtr<ID3D11VertexShader> vs;
    CHECK(dev->CreateVertexShader(code->GetBufferPointer(),code->GetBufferSize(),nullptr,&vs));
    D3D11_VIEWPORT viewport{0,0,1530,861,0,1};
    auto draw=[&]{
        ctx->ClearDepthStencilView(dsv.Get(),D3D11_CLEAR_DEPTH,wall,0);
        ctx->RSSetViewports(1,&viewport);
        ctx->OMSetRenderTargets(0,nullptr,dsv.Get());
        ctx->VSSetShader(vs.Get(),nullptr,0);
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        // Generic Depth deliberately ignores frames with <= 8 draws.
        for(int j=0;j<10;++j)ctx->Draw(6,0);
        ctx->OMSetRenderTargets(1,rtv.GetAddressOf(),nullptr);
        const float white[]={1,1,1,1},gray[]={.5f,.5f,.5f,1};
        ctx->ClearRenderTargetView(rtv.Get(),occlusion?gray:white);
    };
    // iMMERSE takes several seconds to compile on the first run.
    const ULONGLONG started=GetTickCount64();
    while((samples<20||(!motion&&ghost>dark))&&GetTickCount64()-started<25000){
        draw();
        CHECK(sc->Present(0,0));
        Sleep(5);
    }
    printf("%s baseline samples=%u object=%d ghost=%d\n",argv[1],samples,target,ghost);
    if(samples<10||(!motion&&(target<clear||ghost<0||ghost>dark)))return 3;
    wchar_t name[80];
    swprintf_s(name,L"Local\\SodiumXIV.Light.%lu",GetCurrentProcessId());
    HANDLE file=OpenFileMappingW(FILE_MAP_ALL_ACCESS,FALSE,name);
    if(!file)return 4;
    auto data=static_cast<DWORD*>(MapViewOfFile(file,FILE_MAP_ALL_ACCESS,0,0,432));
    if(!data||data[90]!=1)return 5;
    auto q=reinterpret_cast<UINT64*>(data);
    auto seq=reinterpret_cast<LONG*>(data+91);
    if(motion){
        q[46]=reinterpret_cast<UINT64>(wnd);
        q[47]=reinterpret_cast<UINT64>(z.Get());
        const int result=testMotion(argv[1],dev.Get(),ctx.Get(),sc.Get(),data,draw);
        UnmapViewOfFile(data);CloseHandle(file);
        unregister_addon(GetModuleHandleW(nullptr));
        readback.Reset();
        return result;
    }
    // Correct, skip a frame, wrong resource, resize, native size, unload,
    // expired, scaled again, disable the only depth effect, re-enable it.
    const DWORD expected[]={1,0,3,1,0,0,0,1,5,1};
    int corrected=-1;
    for(int phase=0;phase<(bypass?1:10);++phase){
        if(phase==8||phase==9){
            auto probe=runtime->find_technique(fx,tech);
            if(!probe.handle)return 6;
            runtime->set_technique_state(probe,phase==9);
        }
        viewport.Width=phase==3?1280.f:phase==4?2560.f:1530.f;
        viewport.Height=phase==3?720.f:phase==4?1440.f:861.f;
        // MXAO accumulates over time. Let the previous phase fade out.
        for(int i=0;i<(occlusion?60:5);++i){
            draw();
            if(phase!=1){
                InterlockedExchange(seq,1);
                q[46]=reinterpret_cast<UINT64>(wnd);
                q[47]=reinterpret_cast<UINT64>(phase==2?back.Get():z.Get());
                q[48]=GetTickCount64()-(phase==6?500:0);
                data[98]=UINT(viewport.Width);data[99]=UINT(viewport.Height);
                data[100]=W;data[101]=H;
                InterlockedExchange(seq,phase==4||phase==5?0:2+phase*200+i*2);
            }
            target=ghost=-1;
            CHECK(sc->Present(0,0));
        }
        printf("phase=%d status=%lu object=%d ghost=%d\n",phase,data[102],target,ghost);
        // Generic Depth's own copy has no identity to compare with.
        const bool copied=backup&&phase==2;
        if(data[102]!=(bypass?bypass:copied?1:expected[phase]))return 20+phase;
        if(phase==8){
            if(target<clear||ghost<clear)return 18;
            continue;
        }
        bool aligned=!bypass&&(copied||phase==0||phase==3||phase==4||phase==7||phase==9);
        // Phase 4 renders at native size, the reference for a corrected frame.
        if(phase==3)corrected=target;
        if(phase==4&&std::abs(target-corrected)>8)return 19;
        if(aligned?(target<0||target>dark||ghost<clear):(target<clear||ghost<0||ghost>dark))return 10+phase;
    }
    UnmapViewOfFile(data);CloseHandle(file);
    unregister_addon(GetModuleHandleW(nullptr));
    readback.Reset();
    return 0;
}
