// Offline DX11 -> DX12 test. Run from the native build directory.
// ColorSmoke [rgb10|pq|scrgb|sdr] [fsr|xe|cuda|dlss] [--foreground] [--plates|--plates-low|--issue3|--issue4|--issue4-padded|--issue5|--issue10|--issue11|--issue13|--issue19].
// --issue19 needs an add-on build of ReShade 6 as dxgi.dll next to this program.
// --issue19-effects is the same with a colour-changing effect enabled in its preset.
// --issue19-renodx also needs renodx-ffxiv.addon64 there, with its default HDR10 output.
// --issue19-renodx-offscreen draws scene and HUD off screen first, as the game does when its brightness is not 50.
// --issue13-filter: SDR, the same add-on build without its effect callbacks. Something recolours the scene under the HUD.
// --issue13-control exercises the CUDA worker/host API only, without desktop focus.
// Resolution scenarios: --uw1440, --uw2160, --5k, --8k, --8k-direct.
// --glass and --glass-renodx pan a striped scene under a translucent window for a few seconds. They need the
// same files as --issue19 and --issue19-renodx. --glass-renodx-black uses a pure black window.
// Run "ColorSmoke watch [pixels] [verbose]" from a folder without ReShade at the same time: it reads the desktop and
// fails when the window flickers or the scene under it is out of place by more than the limit (1.5 pixels; a full
// split is 4). The CUDA backend has two alpha bits in HDR10 and needs a limit of 2.5.
// The desktop HDR setting is never changed.
#define FPCN_COLOR_TEST
#include "Bridge.cpp"
// Tests only. Shipped code uses STEP with a fixed number.
#define CHECK(x) do { auto rc_=(x); if(rc_!=0){error=(unsigned)rc_;return -__LINE__;} }while(0)
#include <DirectXMath.h>
#include <DirectXPackedVector.h>
#include "../DlssG/ProbeFocus.h"
#include "PixelPack.h"

static int rules(){
    D3D11_TEXTURE2D_DESC d{};
    d.MipLevels=d.ArraySize=d.SampleDesc.Count=1;
    DXGI_OUTPUT_DESC1 display{};
    display.ColorSpace=fgcolor::pq;display.MaxLuminance=630;display.MinLuminance=.01f;
    fgcolor::Color color;
    ffxDispatchDescFrameGeneration gen{};
    d.Format=DXGI_FORMAT_R8G8B8A8_UNORM;
    if(color.select(d,&display)||color.hdr())return 1;
    d.Format=DXGI_FORMAT_R10G10B10A2_UNORM;
    if(color.select(d,nullptr)!=fgcolor::unavailableDisplay||color.select(d,&display)||color.space!=fgcolor::pq)return 2;
    color.transfer(gen);
    if(gen.backbufferTransferFunction!=FFX_API_BACKBUFFER_TRANSFER_FUNCTION_PQ||
        gen.minMaxLuminance[0]!=.01f||gen.minMaxLuminance[1]!=630)return 3;
    if(color.select(d,&display,1)||color.hdr())return 24;
    display.ColorSpace=fgcolor::sdr;
    if(color.select(d,&display,2)||color.space!=fgcolor::pq||!color.supports(true,true))return 25;
    if(color.select(d,&display)||color.hdr())return 4;
    d.Format=DXGI_FORMAT_R16G16B16A16_FLOAT;
    if(color.select(d,&display)||color.space!=fgcolor::linear)return 5;
    if(color.supports(true,false)||color.supports(false,true)||!color.supports(false,false))return 26;
    color.transfer(gen);
    if(gen.backbufferTransferFunction!=FFX_API_BACKBUFFER_TRANSFER_FUNCTION_SCRGB)return 6;
    d.SampleDesc.Count=4;
    if(color.select(d,&display)!=fgcolor::invalidSurface)return 7;
    d.SampleDesc.Count=1;d.Format=DXGI_FORMAT_R11G11B10_FLOAT;
    if(color.select(d,&display)!=fgcolor::invalidSurface)return 8;
    return 0;
}
// What RenoDX does in HDR10: the game draws into a private FP16 copy, copies of
// the back buffer whose format differs are dropped, and the real buffer is
// written on Present with a full-screen draw whose state stays bound.
namespace redirectTest {
static ID3D11Texture2D* back{};
static ID3D11DeviceContext* raw{};
static ID3D11RenderTargetView* target{};
static bool enabled{},loseState{};
static UINT dropped{},drawn{};
static ComPtr<ID3D11VertexShader> vs;
static ComPtr<ID3D11PixelShader> ps;
static ComPtr<ID3D11Buffer> params;
static ComPtr<ID3D11SamplerState> sampler;
static ComPtr<ID3D11Texture2D> clone;
static ComPtr<ID3D11RenderTargetView> cloneTarget;
static ComPtr<ID3D11ShaderResourceView> cloneView;
static bool copy(void*,UINT64 source,UINT64){
    if(!enabled||source!=reinterpret_cast<UINT64>(back))return false;
    ++dropped;return true;
}
static void present(void*,void*,const void*,const void*,UINT,const void*){
    if(!enabled)return;
    D3D11_TEXTURE2D_DESC d{};back->GetDesc(&d);
    const D3D11_VIEWPORT port{0,0,float(d.Width),float(d.Height),0,1};
    const float mask[4]{};
    raw->IASetInputLayout(nullptr);raw->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    raw->VSSetShader(vs.Get(),nullptr,0);raw->PSSetShader(ps.Get(),nullptr,0);
    raw->PSSetConstantBuffers(13,1,params.GetAddressOf());raw->PSSetSamplers(0,1,sampler.GetAddressOf());
    raw->RSSetState(nullptr);raw->RSSetViewports(1,&port);
    raw->OMSetBlendState(nullptr,mask,~0u);raw->OMSetDepthStencilState(nullptr,0);
    raw->OMSetRenderTargets(1,&target,nullptr);
    raw->PSSetShaderResources(0,1,cloneView.GetAddressOf());
    raw->Draw(3,0);
    raw->OMSetRenderTargets(0,nullptr,nullptr);
    if(loseState)raw->PSSetShader(nullptr,nullptr,0);
    ++drawn;
}
static HRESULT create(ID3D11Device* device,UINT w,UINT h){
    const char code[]=R"(
        cbuffer P:register(b13){float4 scale;};
        Texture2D image:register(t0);SamplerState s:register(s0);
        void vs(uint id:SV_VertexID,out float4 p:SV_Position,out float2 uv:TEXCOORD){
            uv=float2((id<<1)&2,id&2);p=float4(uv*float2(2,-2)+float2(-1,1),0,1);
        }
        float4 ps(float4 p:SV_Position,float2 uv:TEXCOORD):SV_Target{
            float3 c=image.Sample(s,uv).rgb;return float4(c*c*scale.x,1);
        })";
    ComPtr<ID3DBlob> blob;HRESULT hr;
    if(FAILED(hr=D3DCompile(code,sizeof(code)-1,nullptr,nullptr,nullptr,"vs","vs_5_0",0,0,&blob,nullptr))||
       FAILED(hr=device->CreateVertexShader(blob->GetBufferPointer(),blob->GetBufferSize(),nullptr,&vs)))return hr;
    if(FAILED(hr=D3DCompile(code,sizeof(code)-1,nullptr,nullptr,nullptr,"ps","ps_5_0",0,0,&blob,nullptr))||
       FAILED(hr=device->CreatePixelShader(blob->GetBufferPointer(),blob->GetBufferSize(),nullptr,&ps)))return hr;
    const float scale[4]{4};
    D3D11_SUBRESOURCE_DATA data{scale};
    CD3D11_BUFFER_DESC bd(16,D3D11_BIND_CONSTANT_BUFFER);
    CD3D11_SAMPLER_DESC sd(D3D11_DEFAULT);
    sd.Filter=D3D11_FILTER_MIN_MAG_MIP_POINT;
    CD3D11_TEXTURE2D_DESC td(DXGI_FORMAT_R16G16B16A16_FLOAT,w,h,1,1,D3D11_BIND_RENDER_TARGET|D3D11_BIND_SHADER_RESOURCE);
    if(FAILED(hr=device->CreateBuffer(&bd,&data,&params))||FAILED(hr=device->CreateSamplerState(&sd,&sampler))||
       FAILED(hr=device->CreateTexture2D(&td,nullptr,&clone))||
       FAILED(hr=device->CreateRenderTargetView(clone.Get(),nullptr,&cloneTarget)))return hr;
    return device->CreateShaderResourceView(clone.Get(),nullptr,&cloneView);
}
template<class Check> static int run(Engine& e,IDXGISwapChain* sc,ID3D11Device* device,ID3D11DeviceContext* ctx,ID3D11Texture2D* image,
        ID3D11RenderTargetView* view,ID3D11Texture2D* z,ID3D11Texture2D* v,UINT w,UINT h,bool effects,Check&& check){
    ComPtr<ID3D11DeviceContext> native;ComPtr<ID3D11DeviceContext1> native1;ComPtr<ID3D11Device> plainDevice;
    if(FAILED(ctx->QueryInterface(unwrapped,reinterpret_cast<void**>(native.GetAddressOf())))||FAILED(native.As(&native1))){
        puts("no ReShade context");return 80;
    }
    native->GetDevice(&plainDevice);
    if(FAILED(create(plainDevice.Get(),w,h)))return 95;
    if(!layers::connect(sc)){puts("ReShade not registered");return 81;}
    auto add=reinterpret_cast<void(*)(UINT,void*)>(GetProcAddress(layers::host,"ReShadeRegisterEvent"));
    if(!add)return 82;
    back=image;raw=native.Get();target=view;
    add(56,reinterpret_cast<void*>(&copy));
    add(74,reinterpret_cast<void*>(&present));
    const float black[4]{};
    const D3D11_RECT hud{640,600,832,664}; // below ReShade's start-up banner
    // 0: nothing hidden. 1: RenoDX. 2: its state is gone when ReShade calls us.
    for(int pass=0;pass<3;pass++){
        enabled=pass>0;loseState=pass==2;dropped=drawn=0;
        // A new colour: a stale capture from the previous pass must not pass here.
        UINT code[]{513u+100*pass,1,256},hudCode[]{900u-50*pass,700,40};
        auto packed=[](const UINT* c){return 0xc0000000u|(c[2]<<20)|(c[1]<<10)|c[0];};
        float scene[4]{0,0,0,1},ui[4]{0,0,0,1};
        auto encode=[](UINT& code){
            if(!enabled)return code/1023.f;
            // The code this FP16 value really turns into.
            using namespace DirectX::PackedVector;
            const float value=XMConvertHalfToFloat(XMConvertFloatToHalf(std::sqrt(code/1023.f/4)));
            code=UINT(std::lround(value*value*4*1023));
            return value;
        };
        for(int i=0;i<3;i++){scene[i]=encode(code[i]);ui[i]=encode(hudCode[i]);}
        auto draw=enabled?cloneTarget.Get():view;
        if(pass==1)e.redirect=Engine::Redirect::unknown;
        int scenes=0,clean=0,generated=0;
        for(int i=0;i<30;i++){
            const bool plain=i<6;
            if(enabled)native->ClearRenderTargetView(view,black);
            native->OMSetRenderTargets(1,&draw,nullptr);
            native->ClearRenderTargetView(draw,scene);
            if(!plain){
                if(e.capture(z,v,w,h,0,0,w,h,i==6))return 83;
                const int saved=e.saveScene(sc);
                if(saved==1)++scenes;
                else if(saved!=-12)return 84;
            }
            native1->ClearView(draw,ui,&hud,1);
            if(!e.beginLayers(sc,plain,true))return 85;
            if(sc->Present(0,0)!=S_OK)return 94;
            const int stage=stageLayers(1);
            if(!stage)return 86;
            if(!plain&&e.gotScene&&stage!=4){
                if(!check(e.sceneDestination(),packed(code))||!check(e.sceneDestination(),packed(code),hud.left,hud.top)){
                    printf("pass %d frame %d: scene without HUD is wrong\n",pass,i);return 96;
                }
                ++clean;
            }
            if(e.enqueue(sc,plain)!=1)return 87;
            stageLayers(2);
            // An enabled test effect changes the final colours, never the scene above.
            if(!effects&&(!check(e.input[0].image.Get(),packed(code))||!check(e.input[0].image.Get(),packed(code),w-1,h-1)||
               !check(e.input[0].image.Get(),packed(hudCode),hud.left,hud.top))){
                printf("pass %d frame %d: captured image is wrong, dropped copies %u\n",pass,i,dropped);return 88;
            }
            generated+=!e.queuedPlain;
            if(int rc=e.generate()){printf("generate %d\n",rc);return 89;}
            e.rendering=false;
            Sleep(8);
        }
        printf("#19 pass %d: redirected %d, scenes %d, without HUD %d, generated %d, dropped %u, presents %u\n",
            pass,int(e.redirect),scenes,clean,generated,dropped,drawn);
        if(enabled!=(e.redirect==Engine::Redirect::yes)||scenes<20||generated<20||(enabled&&drawn<30)||(pass==1&&!dropped))return 90;
        if(pass==2?clean!=0:clean<20)return 97;
    }
    // Paths with no Present callback must refuse instead of showing black.
    e.hasLayers=false;
    if(e.enqueue(sc,true)!=fgcolor::hiddenImage)return 91;
    enabled=false;e.redirect=Engine::Redirect::unknown;
    int rc=0;
    for(int i=0;i<50&&!rc;i++){rc=e.enqueue(sc,true);Sleep(2);}
    if(rc!=1||e.finalOnly())return 92;
    puts("PASS: #19 back buffer kept in a private copy by another add-on, with and without callbacks");
    return 0;
}
}
// The released add-on instead of the imitation above. Everything goes through the
// wrapped context, as in the game. RenoDX decides the final colours, so frames
// without HUD provide the reference.
namespace renodxTest {
template<class Check> static int run(Engine& e,IDXGISwapChain* sc,ID3D11DeviceContext* ctx,ID3D11RenderTargetView* view,
        ID3D11Texture2D* z,ID3D11Texture2D* v,UINT w,UINT h,ID3D11Texture2D* read,Check&& check,bool offscreen,bool filter=false){
    ComPtr<ID3D11DeviceContext> native;ComPtr<ID3D11Device> device;
    if(FAILED(ctx->QueryInterface(unwrapped,reinterpret_cast<void**>(native.GetAddressOf())))){
        // ReShade 6.5 or older, as used by AuroraShade.
        if(!filter)return 80;
        native=ctx;
        puts("This ReShade cannot unwrap its context");
    }
    if(!layers::connect(sc))return 81;
    UINT error{};
    ctx->GetDevice(&device);
    const char code[]=R"(
        cbuffer P:register(b0){float4 color;};
        float4 vs(uint id:SV_VertexID):SV_Position{float2 uv=float2((id<<1)&2,id&2);return float4(uv*float2(2,-2)+float2(-1,1),0,1);}
        float4 ps():SV_Target{return color;}
        Texture2D<float4> game:register(t0);
        float4 curve(float4 p:SV_Position):SV_Target{return float4(pow(saturate(game[p.xy].rgb),1.3),1);})";
    ComPtr<ID3DBlob> blob;ComPtr<ID3D11VertexShader> vs;ComPtr<ID3D11PixelShader> ps,curve;ComPtr<ID3D11Buffer> params;
    CHECK(D3DCompile(code,sizeof(code)-1,nullptr,nullptr,nullptr,"vs","vs_5_0",0,0,&blob,nullptr));
    CHECK(device->CreateVertexShader(blob->GetBufferPointer(),blob->GetBufferSize(),nullptr,&vs));
    CHECK(D3DCompile(code,sizeof(code)-1,nullptr,nullptr,nullptr,"ps","ps_5_0",0,0,&blob,nullptr));
    CHECK(device->CreatePixelShader(blob->GetBufferPointer(),blob->GetBufferSize(),nullptr,&ps));
    CHECK(D3DCompile(code,sizeof(code)-1,nullptr,nullptr,nullptr,"curve","ps_5_0",0,0,&blob,nullptr));
    CHECK(device->CreatePixelShader(blob->GetBufferPointer(),blob->GetBufferSize(),nullptr,&curve));
    CD3D11_BUFFER_DESC bd(16,D3D11_BIND_CONSTANT_BUFFER);CHECK(device->CreateBuffer(&bd,nullptr,&params));
    ComPtr<ID3D11Texture2D> game;ComPtr<ID3D11RenderTargetView> gameTarget;ComPtr<ID3D11ShaderResourceView> gameView;
    CD3D11_TEXTURE2D_DESC gd(DXGI_FORMAT_B8G8R8A8_UNORM,w,h,1,1,D3D11_BIND_RENDER_TARGET|D3D11_BIND_SHADER_RESOURCE);
    CHECK(device->CreateTexture2D(&gd,nullptr,&game));
    CHECK(device->CreateRenderTargetView(game.Get(),nullptr,&gameTarget));
    CHECK(device->CreateShaderResourceView(game.Get(),nullptr,&gameView));
    CD3D11_RASTERIZER_DESC rd(D3D11_DEFAULT);rd.ScissorEnable=TRUE;
    ComPtr<ID3D11RasterizerState> raster;CHECK(device->CreateRasterizerState(&rd,&raster));
    CD3D11_BLEND_DESC blendDesc(D3D11_DEFAULT);
    auto& target=blendDesc.RenderTarget[0];
    target.BlendEnable=TRUE;target.SrcBlend=D3D11_BLEND_SRC_ALPHA;target.DestBlend=D3D11_BLEND_INV_SRC_ALPHA;
    ComPtr<ID3D11BlendState> blend;CHECK(device->CreateBlendState(&blendDesc,&blend));
    const D3D11_VIEWPORT port{0,0,float(w),float(h),0,1};
    auto fill=[&](D3D11_RECT area,float r,float g,float b,float a){
        const float color[]{r,g,b,a};
        ctx->UpdateSubresource(params.Get(),0,nullptr,color,0,0);
        ctx->IASetInputLayout(nullptr);ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->VSSetShader(vs.Get(),nullptr,0);ctx->PSSetShader(ps.Get(),nullptr,0);ctx->PSSetConstantBuffers(0,1,params.GetAddressOf());
        ctx->RSSetState(raster.Get());ctx->RSSetViewports(1,&port);ctx->RSSetScissorRects(1,&area);
        ctx->OMSetBlendState(blend.Get(),nullptr,~0u);
        ctx->OMSetRenderTargets(1,offscreen?gameTarget.GetAddressOf():&view,nullptr);
        ctx->Draw(3,0);
    };
    auto blit=[&]{
        ID3D11ShaderResourceView* none=nullptr;
        ctx->OMSetRenderTargets(1,&view,nullptr);
        ctx->OMSetBlendState(nullptr,nullptr,~0u);
        ctx->RSSetScissorRects(1,std::addressof(static_cast<const D3D11_RECT&>(CD3D11_RECT(0,0,LONG(w),LONG(h)))));
        ctx->PSSetShader(curve.Get(),nullptr,0);
        ctx->PSSetShaderResources(0,1,gameView.GetAddressOf());
        ctx->Draw(3,0);
        ctx->PSSetShaderResources(0,1,&none);
    };
    auto pixel=[&](ID3D11Texture2D* image,UINT x,UINT y){
        D3D11_BOX point{x,y,0,x+1,y+1,1};
        native->CopySubresourceRegion(read,0,0,0,0,image,0,&point);
        D3D11_MAPPED_SUBRESOURCE map{};UINT value=0;
        if(SUCCEEDED(native->Map(read,0,D3D11_MAP_READ,0,&map))){value=*static_cast<UINT*>(map.pData);native->Unmap(read,0);}
        return value;
    };
    const D3D11_RECT all{0,0,LONG(w),LONG(h)},hud{640,600,832,664};
    UINT world=0,panel=0;
    if(filter){
        // Every pixel differs from the snapshot. Without the native mask the generated frames repeat the real one.
        auto drop=reinterpret_cast<void(*)(UINT,void*)>(GetProcAddress(layers::host,"ReShadeUnregisterEvent"));
        if(!drop)return 82;
        drop(76,reinterpret_cast<void*>(&layers::relayBegin));drop(77,reinterpret_cast<void*>(&layers::relayEnd));
        int flooded=0,separated=0,lost=0;
        UINT64 began=GetTickCount64();
        for(int i=0;GetTickCount64()-began<6000;i++){
            fill(all,.35f,.5f,.2f,1);
            if(e.capture(z,v,w,h,0,0,w,h,i==0))return 83;
            const int saved=e.saveOffscreen(game.Get());
            if(saved==-11){
                if(i||!e.hud.prepare(e.a.Get(),e.input,e.work,e.hudRequest.load(),nullptr))return 84;
                e.hudRequest=DXGI_FORMAT_UNKNOWN;
            }else if(saved!=1){printf("save %d\n",saved);return 84;}
            const float graded[]={.8f,.3f,.6f,1};
            native->ClearRenderTargetView(gameTarget.Get(),graded);
            fill(hud,.9f,.8f,.7f,.75f);
            blit();
            e.finishHud(sc);
            if(!e.beginLayers(sc,false,true))return 85;
            if(sc->Present(0,0)!=S_OK)return 94;
            const int stage=stageLayers(1);
            if(saved==1&&stage!=2){printf("stage %d\n",stage);return 86;}
            if(e.enqueue(sc)!=1)return 87;
            stageLayers(2);
            if(saved==1){
                const UINT outside=pixel(e.input[3].image.Get(),100,600)>>24,inside=pixel(e.input[3].image.Get(),700,620)>>24;
                if(inside!=255&&!e.queuedPlain){printf("HUD alpha %u at %d\n",inside,i);return 88;}
                if(outside){++flooded;if(separated)++lost;}
                else if(!e.queuedPlain&&pixel(e.input[5].image.Get(),100,600)==pixel(e.input[0].image.Get(),100,600))++separated;
            }
            if(int rc=e.generate()){printf("generate %d\n",rc);return 89;}
            e.rendering=false;
            Sleep(8);
        }
        printf("Filter without callbacks: whole picture as UI %d, separated %d, lost again %d, state %d\n",flooded,separated,lost,e.uiState.load());
        if(!flooded||separated<100||lost||e.uiState!=6||e.health.unsafe)return 97;
        puts("PASS: #13 HUD separated from a filter drawn without effect callbacks");
        return 0;
    }
    int scenes=0,clean=0,generated=0;
    for(int i=0;i<60;i++){
        const bool plain=i<12;
        fill(all,.35f,.5f,.2f,1);
        if(!plain){
            if(e.capture(z,v,w,h,0,0,w,h,i==12))return 83;
            const int saved=offscreen?e.saveOffscreen(game.Get()):e.saveScene(sc);
            if(saved==1)++scenes;
            else if(saved!=-12){printf("save %d\n",saved);return 84;}
            fill(hud,.9f,.8f,.7f,.75f);
        }
        if(offscreen){
            // The brightness pass is missing in one frame: show that one as it is.
            if(i!=40)blit();
            if(!plain)e.finishHud(sc);
            if(i==40&&e.gotScene)return 99;
        }
        if(!e.beginLayers(sc,plain,true))return 85;
        if(sc->Present(0,0)!=S_OK)return 94;
        const int stage=stageLayers(1);
        if(!stage)return 86;
        const UINT scene=pixel(e.input[0].image.Get(),640,600);
        if(i==11)world=scene;
        if(i==12)panel=scene;
        if(i==12&&(!(world&0x3fffffff)||world==panel)){printf("world %08x panel %08x\n",world,panel);return 98;}
        if(!plain){
            if(scene!=panel||pixel(e.input[0].image.Get(),100,600)!=world)return 88;
            if(e.gotScene&&stage!=4){
                if(!check(e.sceneDestination(),world,640,600)||!check(e.sceneDestination(),world,100,600)){printf("frame %d\n",i);return 96;}
                ++clean;
            }
        }
        if(e.enqueue(sc,plain)!=1)return 87;
        stageLayers(2);
        generated+=!e.queuedPlain;
        if(int rc=e.generate()){printf("generate %d\n",rc);return 89;}
        e.rendering=false;
        Sleep(8);
    }
    printf("RenoDX: redirected %d, world %08x, with HUD %08x, scenes %d, without HUD %d, generated %d\n",
        int(e.redirect),world,panel,scenes,clean,generated);
    if(e.redirect!=Engine::Redirect::yes||clean<44||generated<44)return 97;
    puts("PASS: #19 scene without HUD from the real RenoDX HDR10 add-on");
    return 0;
}
}
// Generated frames must show the scene behind a translucent window where the scene around it is.
namespace glassTest {
constexpr int step=8,period=160,frames=150;
constexpr RECT glass{400,200,900,500},text{420,440,470,480};
static int run(Engine& e,IDXGISwapChain* sc,ID3D11DeviceContext* ctx,ID3D11RenderTargetView* view,ID3D11Texture2D* z,ID3D11Texture2D* v,
        UINT w,UINT h,HWND owner,float tint){
    if(!layers::connect(sc)){puts("ReShade not registered");return 81;}
    UINT error{};
    ComPtr<ID3D11Device> device;ctx->GetDevice(&device);
    const char code[]=R"(
        cbuffer P:register(b0){float4 color;};
        float4 vs(uint id:SV_VertexID):SV_Position{float2 uv=float2((id<<1)&2,id&2);return float4(uv*float2(2,-2)+float2(-1,1),0,1);}
        float4 ps():SV_Target{return color;})";
    ComPtr<ID3DBlob> blob;ComPtr<ID3D11VertexShader> vs;ComPtr<ID3D11PixelShader> ps;ComPtr<ID3D11Buffer> params;
    CHECK(D3DCompile(code,sizeof(code)-1,nullptr,nullptr,nullptr,"vs","vs_5_0",0,0,&blob,nullptr));
    CHECK(device->CreateVertexShader(blob->GetBufferPointer(),blob->GetBufferSize(),nullptr,&vs));
    CHECK(D3DCompile(code,sizeof(code)-1,nullptr,nullptr,nullptr,"ps","ps_5_0",0,0,&blob,nullptr));
    CHECK(device->CreatePixelShader(blob->GetBufferPointer(),blob->GetBufferSize(),nullptr,&ps));
    CD3D11_BUFFER_DESC bd(16,D3D11_BIND_CONSTANT_BUFFER);CHECK(device->CreateBuffer(&bd,nullptr,&params));
    CD3D11_RASTERIZER_DESC rd(D3D11_DEFAULT);rd.ScissorEnable=TRUE;
    ComPtr<ID3D11RasterizerState> raster;CHECK(device->CreateRasterizerState(&rd,&raster));
    CD3D11_BLEND_DESC blendDesc(D3D11_DEFAULT);
    auto& target=blendDesc.RenderTarget[0];
    target.BlendEnable=TRUE;target.SrcBlend=D3D11_BLEND_SRC_ALPHA;target.DestBlend=D3D11_BLEND_INV_SRC_ALPHA;
    ComPtr<ID3D11BlendState> blend;CHECK(device->CreateBlendState(&blendDesc,&blend));
    const D3D11_VIEWPORT port{0,0,float(w),float(h),0,1};
    auto fill=[&](RECT area,float grey,float a){
        const float color[]{grey,grey,grey,a};
        ctx->UpdateSubresource(params.Get(),0,nullptr,color,0,0);
        ctx->IASetInputLayout(nullptr);ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->VSSetShader(vs.Get(),nullptr,0);ctx->PSSetShader(ps.Get(),nullptr,0);ctx->PSSetConstantBuffers(0,1,params.GetAddressOf());
        ctx->RSSetState(raster.Get());ctx->RSSetViewports(1,&port);ctx->RSSetScissorRects(1,&area);
        ctx->OMSetBlendState(blend.Get(),nullptr,~0u);
        ctx->OMSetRenderTargets(1,&view,nullptr);
        ctx->Draw(3,0);
    };
    ComPtr<ID3D11RenderTargetView> motion;CHECK(device->CreateRenderTargetView(v,nullptr,&motion));
    const float pan[]{-float(step)/w,0,0,0};
    ctx->ClearRenderTargetView(motion.Get(),pan);
    SetWindowPos(owner,HWND_TOPMOST,0,0,int(w),int(h),SWP_NOACTIVATE|SWP_SHOWWINDOW);
    SetWindowPos(e.window,HWND_TOPMOST,0,0,int(w),int(h),SWP_NOACTIVATE|SWP_SHOWWINDOW);
    // Streamline only generates for the foreground window.
    HWND previous=GetForegroundWindow();
    if(e.useNv)ForceForeground(owner);
    uiSetMode(1);
    int generated=0,native=0,focused=0;
    for(int i=0;i<frames;i++){
        const auto start=steady_clock::now();
        MSG msg{};
        while(PeekMessageW(&msg,nullptr,0,0,PM_REMOVE)){TranslateMessage(&msg);DispatchMessageW(&msg);}
        const bool plain=i<12;
        if(e.useNv&&plain&&GetForegroundWindow()!=owner)ForceForeground(owner);
        focused+=GetForegroundWindow()==owner;
        if(e.useIntel&&e.startLatency(!plain,false)<0)return 13;
        fill({0,0,LONG(w),LONG(h)},.25f,1);
        for(int x=i*step%period-period;x<int(w);x+=period)fill({std::max(x,0),0,std::max(x+period/2,0),LONG(h)},.7f,1);
        if(!plain){
            if(e.capture(z,v,w,h,0,0,w,h,i==12))return 83;
            if(int saved=e.saveScene(sc);saved!=1&&saved!=-12){printf("save %d\n",saved);return 84;}
            e.protection.active=true;
        }
        fill(glass,tint,.6f);fill(text,.85f,1);
        if(!plain)finishHud(&e,sc,1);
        if(!e.beginLayers(sc,plain,true))return 85;
        if(sc->Present(0,0)!=S_OK)return 94;
        if(!stageLayers(1))return 86;
        if(int rc=e.enqueue(sc,plain);rc!=1){printf("enqueue %d\n",rc);return 87;}
        stageLayers(2);
        generated+=!e.queuedPlain;native+=!e.queuedPlain&&(e.uiState==25||e.uiState==1);
        if(int rc=e.generate()){printf("generate %d detail=%08x\n",rc,e.error.load());return 89;}
        e.rendering=false;
        std::this_thread::sleep_until(start+milliseconds(33));
    }
    if(GetForegroundWindow()==owner&&IsWindow(previous))SetForegroundWindow(previous);
    uiSetMode(0);
    printf("glass: generated inputs %d, native mask %d, state %d, presented %u, foreground %d of %d\n",generated,native,e.uiState.load(),e.displayCount.load(),focused,frames);
    if(e.useNv&&focused<frames-12){puts("the test window lost the foreground: nothing measured");return 98;}
    return generated<120?90:0;
}
// Position of the stripes along a row, from the first harmonic.
static float phase(const float* row){
    float x=0,y=0;
    for(int i=0;i<2*period;i++){
        const float angle=6.2831853f*i/period;
        x+=row[i]*cosf(angle);y+=row[i]*sinf(angle);
    }
    return atan2f(y,x)*period/6.2831853f;
}
static int watch(float limit,bool verbose){
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    auto find=[]{return FindWindowW(L"STATIC",L"Sodium color test");};
    UINT error{};
    HWND window=nullptr;
    for(auto until=GetTickCount64()+30000;!window||!IsWindowVisible(window);window=find()){
        if(GetTickCount64()>until){puts("no test window");return 1;}
        Sleep(5);
    }
    const auto monitor=MonitorFromWindow(window,MONITOR_DEFAULTTONEAREST);
    ComPtr<IDXGIFactory1> factory;CHECK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    ComPtr<IDXGIAdapter1> adapter;ComPtr<IDXGIOutput5> output;RECT desktop{};
    for(UINT i=0;!output&&SUCCEEDED(factory->EnumAdapters1(i,adapter.ReleaseAndGetAddressOf()));i++){
        ComPtr<IDXGIOutput> next;
        for(UINT j=0;!output&&SUCCEEDED(adapter->EnumOutputs(j,next.ReleaseAndGetAddressOf()));j++){
            DXGI_OUTPUT_DESC d{};next->GetDesc(&d);
            if(d.Monitor==monitor){desktop=d.DesktopCoordinates;CHECK(next.As(&output));break;}
        }
        if(output)break;
    }
    if(!output)return 2;
    ComPtr<ID3D11Device> device;ComPtr<ID3D11DeviceContext> ctx;
    CHECK(D3D11CreateDevice(adapter.Get(),D3D_DRIVER_TYPE_UNKNOWN,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&device,nullptr,&ctx));
    ComPtr<IDXGIOutputDuplication> copy;
    const DXGI_FORMAT formats[]{DXGI_FORMAT_R16G16B16A16_FLOAT};
    CHECK(output->DuplicateOutput1(device.Get(),0,1,formats,&copy));
    ComPtr<ID3D11Texture2D> read;
    D3D11_TEXTURE2D_DESC td{};td.Width=2*period;td.Height=3;td.MipLevels=td.ArraySize=td.SampleDesc.Count=1;
    td.Format=formats[0];td.Usage=D3D11_USAGE_STAGING;td.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
    CHECK(device->CreateTexture2D(&td,nullptr,&read));
    std::vector<float> outside,inside,dark,bright,label;
    while(IsWindow(window)&&IsWindowVisible(window)){
        DXGI_OUTDUPL_FRAME_INFO info{};ComPtr<IDXGIResource> frame;
        const auto hr=copy->AcquireNextFrame(50,&info,&frame);
        if(hr==DXGI_ERROR_WAIT_TIMEOUT)continue;
        CHECK(hr);
        if(info.LastPresentTime.QuadPart){
            ComPtr<ID3D11Texture2D> image;CHECK(frame.As(&image));
            // The reference row is below ReShade's start-up banner.
            const UINT rows[]{600,320,460},from[]{480,480,430};
            for(UINT i=0;i<3;i++){
                const UINT x=from[i]-desktop.left,y=rows[i]-desktop.top,n=i==2?20:2*period;
                D3D11_BOX box{x,y,0,x+n,y+1,1};
                ctx->CopySubresourceRegion(read.Get(),0,0,i,0,image.Get(),0,&box);
            }
            D3D11_MAPPED_SUBRESOURCE map{};CHECK(ctx->Map(read.Get(),0,D3D11_MAP_READ,0,&map));
            float line[3][2*period]{};
            for(int i=0;i<3;i++)for(int x=0;x<2*period;x++)
                line[i][x]=DirectX::PackedVector::XMConvertHalfToFloat(reinterpret_cast<const UINT16*>(static_cast<const BYTE*>(map.pData)+i*map.RowPitch)[4*x+1]);
            ctx->Unmap(read.Get(),0);
            auto range=[](const float* v){return std::minmax_element(v,v+2*period);};
            const auto [low,high]=range(line[0]);const auto [dim,lit]=range(line[1]);
            if(*high>2* *low&&*lit>2* *dim){
                outside.push_back(phase(line[0]));inside.push_back(phase(line[1]));
                if(verbose)printf("%.1f %.1f %.4f %.4f %.4f %.4f\n",outside.back(),inside.back(),*low,*high,*dim,*lit);
                dark.push_back(*dim/ *low);bright.push_back(*lit/ *high);label.push_back(line[2][10]);
            }
        }
        copy->ReleaseFrame();
    }
    // The first inputs are shown without generation while the runtimes warm up.
    const size_t skip=outside.size()/4;
    if(outside.size()<100){printf("only %zu frames seen\n",outside.size());return 3;}
    int split=0,moved=0,half=0;float worst=0;
    auto wrap=[](float d){return d-period*std::round(d/period);};
    for(size_t i=skip;i<outside.size();i++){
        const float d=std::abs(wrap(inside[i]-outside[i]));
        worst=std::max(worst,d);split+=d>limit;
        const float s=wrap(outside[i]-outside[i-1]);
        moved+=std::abs(s)>.5f;half+=std::abs(s)>.5f&&std::abs(s)<step*.75f;
    }
    auto report=[&](const char* name,std::vector<float>& v){
        std::sort(v.begin()+skip,v.end());const size_t n=v.size()-skip;
        printf("  %s %.4f .. %.4f (median %.4f)\n",name,v[skip+n/50],v[skip+n-1-n/50],v[skip+n/2]);
    };
    const int seen=int(outside.size()-skip);
    printf("watched %d frames, %d moved, %d by less than a full step; under the window %d out of place, worst %.1f px\n",seen,moved,half,split,worst);
    report("window over dark",dark);report("window over bright",bright);report("opaque text",label);
    if(half<10){puts("FAIL: no generated frames seen");return 4;}
    if(split>seen/50){puts("FAIL: the scene under the window is split from the scene around it");return 5;}
    // Generated frames may not change the window's brightness.
    int flicker=0;
    for(auto* v:{&dark,&bright}){
        const float middle=(*v)[skip+seen/2];
        for(size_t i=skip;i<v->size();i++)flicker+=std::abs((*v)[i]/middle-1)>.03f;
    }
    printf("window brightness off in %d samples\n",flicker);
    if(flicker>seen/50){puts("FAIL: the window flickers");return 6;}
    puts("PASS: the scene under a translucent window moves with the scene around it");
    return 0;
}
}

int main(int argc,char** argv){
    setvbuf(stdout,nullptr,_IONBF,0);
    if(argc>1&&std::string_view(argv[1])=="watch")return glassTest::watch(argc>2?float(atof(argv[2])):1.5f,argc>3);
    if(int rc=rules())return rc;
    const std::string_view mode=argc>1?argv[1]:"rgb10",backend=argc>2?argv[2]:"fsr";
    const bool fp16=mode=="scrgb",ten=mode=="rgb10"||mode=="pq",nv=backend=="cuda"||backend=="dlss";
    bool foreground=argc>3&&std::string_view(argv[3])=="--foreground";
    if(fp16&&(backend=="cuda"||backend=="xe"))return 9;
    const int next=foreground?4:3;
    const std::string_view scenario=argc>next?argv[next]:"";
    const bool issue3=scenario=="--issue3",padded=scenario=="--issue4-padded",issue4=scenario=="--issue4"||padded,issue5=scenario=="--issue5";
    if(issue4&&(mode!="sdr"||backend!="fsr"))return 46;
    if(issue5&&mode!="rgb10")return 41;
    const bool low=scenario=="--plates-low"&&backend=="cuda";
    const bool slow=low||(scenario=="--plates"&&backend=="cuda");
    const UINT multiplier=slow&&!low?4:2;
    UINT w=1280,h=720;
    if(slow){w=1920;h=1009;}
    if(issue3){w=2560;h=1600;}
    if(issue4){w=1080;h=1920;}
    if(issue5){w=1920;h=1080;}
    testLegacyDevice=scenario=="--issue11";
    if(testLegacyDevice){w=1920;h=1080;}
    const bool issue10=scenario=="--issue10";
    const bool controls=scenario=="--issue13-control"&&backend=="cuda";
    const bool issue13=controls||(scenario=="--issue13"&&backend=="cuda");
    if(issue10){w=3840;h=2160;}
    if(padded){w=2560;h=1440;}
    if(scenario=="--uw1440"){w=5120;h=1440;}
    if(scenario=="--uw2160"){w=5120;h=2160;}
    if(scenario=="--5k"){w=5120;h=2880;}
    const bool direct8k=scenario=="--8k-direct";
    if(scenario=="--8k"||direct8k){w=7680;h=4320;}
    printf("Testing %ux%u ",w,h);
    const UINT rw=padded?1969:issue4?972:slow?1522:w,rh=padded?1108:issue4?1728:slow?800:h;
    DXGI_SWAP_CHAIN_DESC d{};
    d.BufferDesc.Width=w;d.BufferDesc.Height=h;d.SampleDesc.Count=1;d.BufferCount=2;
    d.BufferDesc.Format=fp16?DXGI_FORMAT_R16G16B16A16_FLOAT:ten?DXGI_FORMAT_R10G10B10A2_UNORM:DXGI_FORMAT_R8G8B8A8_UNORM;
    d.SwapEffect=DXGI_SWAP_EFFECT_FLIP_DISCARD;d.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;d.Windowed=TRUE;
    if(issue5||issue10)d.Flags=DXGI_SWAP_CHAIN_FLAG_ALLOW_MODE_SWITCH;
    const int cw=foreground?240:int(w),ch=foreground?135:int(h);
    d.OutputWindow=CreateWindowExW(foreground?0:WS_EX_NOACTIVATE,L"STATIC",L"Sodium color test",WS_POPUP,0,0,cw,ch,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> ctx;
    ComPtr<IDXGISwapChain> sc;
    UINT error{};
    const bool glass=scenario=="--glass"||scenario.starts_with("--glass-renodx");
    const bool renodx=scenario.starts_with("--issue19-renodx")||scenario.starts_with("--glass-renodx");
    if(glass)SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    if(renodx)d.BufferDesc.Format=DXGI_FORMAT_R8G8B8A8_UNORM;
    CHECK(D3D11CreateDeviceAndSwapChain(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&d,&sc,&device,nullptr,&ctx));
    if(renodx){
        // It upgrades the 8-bit chain from its first Present callbacks.
        for(int i=0;i<5;i++)sc->Present(0,0);
        d.BufferDesc.Format=DXGI_FORMAT_R10G10B10A2_UNORM;
    }
    // Emulate the original game descriptor and the upgraded buffer in #3/#5.
    auto original=d;
    original.BufferDesc.Format=DXGI_FORMAT_R8G8B8A8_UNORM;original.SwapEffect=DXGI_SWAP_EFFECT_DISCARD;
    fgcolor::Info info{};fgcolor::Display output;
    Engine e;
    CHECK(fgcolor::probe(sc.Get(),original,e.color,output,&info));
    if(info.reported!=DXGI_FORMAT_R8G8B8A8_UNORM||info.actual!=d.BufferDesc.Format||info.samples!=1)return 10;
    if(ten){
        auto mark=[&](DXGI_COLOR_SPACE_TYPE space){return sc->SetPrivateData(fgcolor::sourceSpaceId,sizeof(space),&space);};
        CHECK(mark(fgcolor::pq));
        CHECK(fgcolor::probe(sc.Get(),original,e.color,output,&info));
        if(info.space!=fgcolor::pq||!e.color.followSource||e.color.sourceChanged(sc.Get(),100))return 51;
        CHECK(mark(fgcolor::sdr));
        if(e.color.sourceChanged(sc.Get(),101)||!e.color.sourceChanged(sc.Get(),600))return 52;
        CHECK(fgcolor::probe(sc.Get(),original,e.color,output,&info));
        if(info.space!=fgcolor::sdr)return 53;
        CHECK(fgcolor::probe(sc.Get(),original,e.color,output,&info,2));
        if(info.space!=fgcolor::pq||e.color.sourceChanged(sc.Get(),2000))return 54;
        CHECK(mark(fgcolor::linear));
        if(fgcolor::sourceEncoding(sc.Get())!=0)return 55;
        BYTE malformed=0;
        CHECK(sc->SetPrivateData(fgcolor::sourceSpaceId,sizeof(malformed),&malformed));
        if(fgcolor::sourceEncoding(sc.Get())!=0)return 56;
        CHECK(sc->SetPrivateData(fgcolor::sourceSpaceId,0,nullptr));
        CHECK(fgcolor::probe(sc.Get(),original,e.color,output,&info));
        puts("PASS: RenoDX RGB10 source PQ, late SDR, manual override and invalid/missing tags");
    }
    if(issue5){
        // Lightwarden retains its RGB10 upgrade across the game's resize.
        // The first probe must not hold the old buffer or trust format 28.
        CHECK(sc->ResizeBuffers(2,w,h,d.BufferDesc.Format,d.Flags));
        CHECK(fgcolor::probe(sc.Get(),original,e.color,output,&info));
        if(info.actual!=DXGI_FORMAT_R10G10B10A2_UNORM||info.reported!=DXGI_FORMAT_R8G8B8A8_UNORM)return 42;
    }
    printf("reported=%d actual=%d desktop-selected space=%d ",info.reported,info.actual,info.space);
    ComPtr<ID3D11Texture2D> back,z,v,read,readMotion;
    CHECK(sc->GetBuffer(0,IID_PPV_ARGS(&back)));
    D3D11_TEXTURE2D_DESC td{};back->GetDesc(&td);
    if(!foreground){
        RECT r{};
        if(!GetClientRect(d.OutputWindow,&r))return 58;
        if(int rc=fgsize::window(r.right,r.bottom,td.Width,td.Height))return rc;
    }
    DXGI_OUTPUT_DESC1 testDisplay{};testDisplay.ColorSpace=mode=="pq"?fgcolor::pq:fgcolor::sdr;
    if(mode=="pq"){
        auto source=fgcolor::pq;
        CHECK(sc->SetPrivateData(fgcolor::sourceSpaceId,sizeof(source),&source));
        CHECK(fgcolor::probe(sc.Get(),original,e.color,output,&info));
        if(!e.color.followSource||e.color.space!=fgcolor::pq)return 57;
    }else CHECK(e.color.select(td,&testDisplay));
    // RenoDX writes PQ even while the test display stays in SDR.
    if(scenario.starts_with("--glass-renodx"))e.color.pqBlend=true;
    if(issue5&&(!e.color.wide()||e.color.hdr()||e.color.space!=fgcolor::sdr))return 43;
    td.MiscFlags=td.BindFlags=0;td.Usage=D3D11_USAGE_STAGING;td.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
    auto motionSample=td;
    motionSample.Width=motionSample.Height=1;
    CHECK(device->CreateTexture2D(&motionSample,nullptr,&read));
    motionSample.Format=DXGI_FORMAT_R16G16_FLOAT;
    CHECK(device->CreateTexture2D(&motionSample,nullptr,&readMotion));
    td.Usage=D3D11_USAGE_DEFAULT;td.CPUAccessFlags=0;
    // #4 has actual render-sized depth and motion textures, not just
    // a smaller active rectangle inside display-sized allocations.
    if(issue4&&!padded){td.Width=rw;td.Height=rh;}
    td.Format=DXGI_FORMAT_R24G8_TYPELESS;td.BindFlags=D3D11_BIND_DEPTH_STENCIL;
    CHECK(device->CreateTexture2D(&td,nullptr,&z));
    td.Format=DXGI_FORMAT_R16G16_FLOAT;td.BindFlags=D3D11_BIND_RENDER_TARGET;
    CHECK(device->CreateTexture2D(&td,nullptr,&v));
    ComPtr<ID3D11RenderTargetView> target,motion;
    CHECK(device->CreateRenderTargetView(back.Get(),nullptr,&target));
    CHECK(device->CreateRenderTargetView(v.Get(),nullptr,&motion));
    float zero[4]{};
    const float displacement[]={1.f/1024,0,0,0};
    ctx->ClearRenderTargetView(motion.Get(),issue4?displacement:zero);
    ComPtr<ID3D11DepthStencilView> depth;
    D3D11_DEPTH_STENCIL_VIEW_DESC ds{};ds.ViewDimension=D3D11_DSV_DIMENSION_TEXTURE2D;ds.Format=DXGI_FORMAT_D24_UNORM_S8_UINT;
    CHECK(device->CreateDepthStencilView(z.Get(),&ds,&depth));
    ctx->ClearDepthStencilView(depth.Get(),D3D11_CLEAR_DEPTH,.5f,0);
    e.unified=true;e.hasLayers=!direct8k;e.useIntel=backend=="xe";
    e.window=makeComboWindow(d.OutputWindow,{0,0,cw,ch});
    wchar_t path[MAX_PATH]{};
    GetFullPathNameW(e.useIntel?L"libxess_fg.dll":L"amd_fidelityfx_framegeneration_dx12.dll",MAX_PATH,path,nullptr);
#ifdef SODIUM_DLSSG
    if(nv){
        e.nv=sodium::queryHost(LoadLibraryW(L"SodiumStreamlineHost.dll"));
        if(!e.nv||e.nv->acquire())return 11;
        e.useNv=true;e.nvFlags=backend=="cuda";e.nvFlow=0x410;
        GetFullPathNameW(L"..\\DLSSG\\sl.interposer.dll",MAX_PATH,path,nullptr);
    }
#else
    if(nv)return 11;
#endif
    using namespace DirectX;
    XMFLOAT4X4 matrices[2];
    XMStoreFloat4x4(matrices,XMMatrixIdentity());
    XMStoreFloat4x4(matrices+1,XMMatrixPerspectiveFovRH(1.f,float(w)/h,1000.f,.1f));
    memcpy(e.camera,matrices,sizeof(matrices));
    ComPtr<ID3D11Texture2D> readLayer;
    const auto checkPixel=[&](ID3D11Texture2D* tex,UINT64 expected,UINT x=0,UINT y=0,bool mv=false){
        D3D11_BOX point{x,y,0,x+1,y+1,1};
        D3D11_TEXTURE2D_DESC td{};tex->GetDesc(&td);
        // HDR10 keeps its interface layer in RGBA16F: compare it as packed RGB10.
        const bool layer=!fp16&&!mv&&td.Format==DXGI_FORMAT_R16G16B16A16_FLOAT;
        if(layer&&!readLayer){
            read->GetDesc(&td);td.Format=DXGI_FORMAT_R16G16B16A16_FLOAT;
            if(FAILED(device->CreateTexture2D(&td,nullptr,&readLayer)))return false;
        }
        auto sample=mv?readMotion.Get():layer?readLayer.Get():read.Get();
        ctx->CopySubresourceRegion(sample,0,0,0,0,tex,0,&point);
        D3D11_MAPPED_SUBRESOURCE map{};
        if(FAILED(ctx->Map(sample,0,D3D11_MAP_READ,0,&map)))return false;
        UINT64 pixel=0;memcpy(&pixel,map.pData,(fp16&&!mv)||layer?8:4);ctx->Unmap(sample,0);
        if(layer)pixel=packedPixel(pixel);
        // A typed R16G16_FLOAT store can truncate instead of rounding.
        // At 18 px / 1920 the adjacent values give 17.9883 and 18.0029 px.
        // Allow that pair only if it brackets the requested integer shift.
        // Zero vectors (including the game's own resource) must stay exact.
        if(mv&&expected&&!(pixel>>16)&&abs(int(pixel)-int(expected))<=1){
            float dx=PackedVector::XMConvertHalfToFloat(UINT16(pixel))*w;
            float cpu=PackedVector::XMConvertHalfToFloat(UINT16(expected))*w;
            float target=std::round(cpu);
            if(std::abs(dx-target)<.01f || ((cpu-target)*(dx-target)<0 && std::abs(dx-target)<.015f))return true;
        }
        if(pixel!=expected)printf("read (%u,%u) %llx expected %llx\n",x,y,pixel,expected);
        return pixel==expected;
    };
    const auto run=[&]()->int{
        if(int rc=e.init(device.Get(),path,w,h)){
            printf("init %d detail=%08x\n",rc,e.error.load());
            if(rc==fgcolor::unsupportedSpace&&mode=="pq"&&info.space!=fgcolor::pq){
                puts("SKIP: display rejects PQ; no frames submitted");return 77;
            }
            return 12;
        }
        e.initialized=true;
        if(testLegacyDevice){
            ComPtr<IUnknown> proxy;
            if(!e.outputProxy||SUCCEEDED(e.queue->QueryInterface(unwrapped,reinterpret_cast<void**>(proxy.GetAddressOf()))))return 71;
            puts("PASS: #11 ReShade proxy detected, native DX12 output queue");
        }
        if(scenario=="--issue19"||scenario=="--issue19-effects"){
            if(!ten)return 93;
            return redirectTest::run(e,sc.Get(),device.Get(),ctx.Get(),back.Get(),target.Get(),z.Get(),v.Get(),w,h,scenario=="--issue19-effects",checkPixel);
        }
        if(scenario=="--issue13-filter")
            return mode!="sdr"?93:renodxTest::run(e,sc.Get(),ctx.Get(),target.Get(),z.Get(),v.Get(),w,h,read.Get(),checkPixel,true,true);
        if(glass)return glassTest::run(e,sc.Get(),ctx.Get(),target.Get(),z.Get(),v.Get(),w,h,d.OutputWindow,scenario=="--glass-renodx-black"?0.f:.1f);
        if(renodx){
            if(!ten)return 93;
            return renodxTest::run(e,sc.Get(),ctx.Get(),target.Get(),z.Get(),v.Get(),w,h,read.Get(),checkPixel,scenario=="--issue19-renodx-offscreen");
        }
        if(issue10){
            // #13: ReShade reported the frame but the ImGui end marker never ran.
            for(const bool plain:{true,false}){
                e.ready=!plain;e.skipped=false;
                if(!e.beginLayers(sc.Get(),plain,true))return 65;
                layers::afterOverlay(&e);
                if(stageLayers(1)<1||stageLayers(3)!=0)return 65;
                if(e.enqueue(sc.Get(),plain)!=0||e.busy||e.ready||!e.skipped)return 66;
                stageLayers(2);
            }
            puts("PASS: #13 frame without the window layer is dropped");
            // Kernel::SwapChain::Present can resize between beginLayers and
            // stageLayers(2), including when only the render scale changed.
            target.Reset();
            back.Reset();
            for(int pass=0;pass<4;++pass){
                const bool plain=pass<2;
                e.ready=!plain;e.skipped=false;
                if(!e.beginLayers(sc.Get(),plain,true))return 61;
                if((pass&1)&&stageLayers(0)!=1)return 64;
                const UINT nextW=pass==3?w/2:w;
                auto hr=sc->ResizeBuffers(2,nextW,h,d.BufferDesc.Format,d.Flags);
                printf("#10 pass=%d ResizeBuffers %ux%u hr=0x%08X\n",pass,nextW,h,unsigned(hr));
                if(FAILED(hr)){stageLayers(2);return 62;}
                // Include a silent resize after the last callback, a resize
                // before any callback and a callback on the replacement.
                if(pass>=2){
                    layers::beginEffects(&e,nullptr,0,0);
                    layers::finishEffects(&e,nullptr,0,0);
                    layers::afterOverlay(&e);
                }
                int status=stageLayers(1);
                if(status!=(pass==1?1:-1)||e.enqueue(sc.Get(),plain)!=0||e.busy||e.ready||!e.skipped)return 63;
                stageLayers(2);
                if(nextW!=w)CHECK(sc->ResizeBuffers(2,w,h,d.BufferDesc.Format,d.Flags));
            }
            CHECK(sc->GetBuffer(0,IID_PPV_ARGS(&back)));
            CHECK(device->CreateRenderTargetView(back.Get(),nullptr,&target));
            puts("PASS: #10 in-scope resize discards stale Flip and FG layers");
        }
#ifdef SODIUM_DLSSG
        if(slow)nvOptions(&e,multiplier,0);
#endif
        ComPtr<ID3D11Texture2D> preHud;
        ComPtr<ID3D11RenderTargetView> offscreen;
        if(e.color.wide()){
            td.Format=DXGI_FORMAT_R16G16B16A16_FLOAT;
            CHECK(device->CreateTexture2D(&td,nullptr,&preHud));
            CHECK(device->CreateRenderTargetView(preHud.Get(),nullptr,&offscreen));
            if(!e.hud.prepare(device.Get(),e.input,e.work,td.Format,e.retainHistory()?e.historySlot:nullptr))return 27;
        }
        ComPtr<ID3D11DeviceContext1> clear;
        const bool testPlates=backend=="cuda";
        if(testPlates)CHECK(ctx.As(&clear));
        else if(plateMotion(&e,nullptr,0)!=-1||e.plates.enabled)return 31;
        HWND previous=GetForegroundWindow();
        if(foreground){
            // The launcher's STARTUPINFO can hide the first ShowWindow.
            ShowWindow(d.OutputWindow,SW_SHOWNOACTIVATE);
            ForceForeground(d.OutputWindow);
            if(issue13&&GetForegroundWindow()!=d.OutputWindow){
                puts("#13 waiting for test window focus");
                const auto until=GetTickCount64()+45000;
                while(GetForegroundWindow()!=d.OutputWindow){
                    MSG msg{};
                    while(PeekMessageW(&msg,nullptr,0,0,PM_REMOVE)){TranslateMessage(&msg);DispatchMessageW(&msg);}
                    if(GetTickCount64()>=until)return 75;
                    Sleep(30);
                }
            }
            ShowWindow(e.window,SW_SHOWNOACTIVATE);
        }
        UINT active=0,smoothed=0,consecutive=0,atTarget=0,verifiedRates=0;
        int x=100;
        float elapsed=0;
        const int frames=nv?40:20;
        for(int i=0;i<frames;i++){
            const auto frameStart=steady_clock::now();
            MSG msg{};
            while(PeekMessageW(&msg,nullptr,0,0,PM_REMOVE)){TranslateMessage(&msg);DispatchMessageW(&msg);}
            active+=GetForegroundWindow()==d.OutputWindow;
            const bool plain=i<3||i>=frames-3;
#ifdef SODIUM_DLSSG
            if(issue13){
                if(i==3||i==11||i==21){
                    nvOptions(&e,i==3?2:i==11?3:4,0);
                    if(nvRetryMultiplierV1(&e,0)!=0)return 76;
                }
                if(i==15||i==25){
                    UINT n=i==15?3:4;
                    if(nvRetryMultiplierV1(&e,2)||nvRetryMultiplierV1(&e,7)||
                       nvRetryMultiplierV1(&e,n==3?4:3)||nvRetryMultiplierV1(&e,n)!=1)return 71;
                }
            }
#endif
            const bool mixed=preHud&&(i==6||i==13);
            const bool moving=testPlates&&i>=16&&i<=32;
            // Short plateaus alternate with motion at low original FPS.
            constexpr int shifts[]={0,5,5,5,1,0,1,0,2,0,0,2,1,2,6,8,11};
            constexpr int pan[]={0,13,17,12,9,7,4,1,0,-5,-11,-15,-18,-16,-14,-8,-7};
            const int shift=moving&&i>16?(low?pan[i-16]:slow?shifts[i-16]:5):0;
            x+=shift;
            // Two glyphs at the game UI stage, then a colour transform and a
            // stationary overlay. In HDR the UI is drawn on FP16 before the blit.
            D3D11_RECT glyphs[]={{x,100,x+3,114},{x+3,106,x+10,109},{x+10,100,x+13,114},
                                 {x+17,100,x+26,103},{x+20,103,x+23,111},{x+17,111,x+26,114}};
            const float baseGlyph[]={.2f,.6f,.4f,1.f};
            float pixel[4]={fp16?4.f:ten?513.f/1023:1,fp16?-.5f:ten?1.f/1023:0,.25f,1};
            if(e.useIntel&&e.startLatency(!plain,false)<0)return 13;
            ctx->ClearRenderTargetView(target.Get(),zero);
            if(!plain){
                const bool cut=i==3||(issue4&&i==10);
                if(e.capture(z.Get(),v.Get(),rw,rh,0,0,rw,rh,cut))return 14;
                if(issue4&&(e.rw!=rw||e.rh!=rh||(cut&&!e.reset)||
                    !checkPixel(e.input[2].image.Get(),0x1400,rw-1,rh-1,true)))return 47;
                if(moving&&preHud){
                    const float bright[]={4.f,2.f,.3f,1.f};
                    ctx->ClearRenderTargetView(offscreen.Get(),zero);
                    if(e.saveOffscreen(preHud.Get())!=1)return 38;
                    clear->ClearView(offscreen.Get(),bright,glyphs,_countof(glyphs));
                    clear->ClearView(target.Get(),baseGlyph,glyphs,_countof(glyphs));
                    if(e.finishHud(sc.Get())!=1)return 39;
                }else if(mixed){
                    float highlight[4]={8.f,2.f,3.f,1.f};
                    ctx->ClearRenderTargetView(offscreen.Get(),highlight);
                    if(e.saveOffscreen(preHud.Get())!=1)return 28;
                    ctx->ClearRenderTargetView(offscreen.Get(),zero);
                    ctx->ClearRenderTargetView(target.Get(),pixel);
                    if(e.finishHud(sc.Get())!=1)return 29;
                }else{
                    if(e.saveScene(sc.Get())!=1)return 14;
                    if(moving)clear->ClearView(target.Get(),baseGlyph,glyphs,_countof(glyphs));
                }
                e.protection.active=true;
            }
            // Exercise both ways of reaching enqueue: a scoped ReShade image
            // and a direct GetBuffer, with and without frame generation.
            bool direct=direct8k||(issue5&&(i==1||i==8||i==frames-1));
            if(!direct&&!e.beginLayers(sc.Get(),plain,true))return 15;
            // Simulate a ReShade pass, then a late overlay. Values include
            // 10-bit low bits, a negative scRGB channel and a 320-nit highlight.
            if(!direct)layers::beginEffects(&e,nullptr,0,0);
            if(moving)clear->ClearView(target.Get(),pixel,glyphs,_countof(glyphs));
            if(!direct)layers::finishEffects(&e,nullptr,0,0);
            if(moving){
                D3D11_RECT hud{0,0,32,16};
                clear->ClearView(target.Get(),pixel,&hud,1);
                // The top of the glyphs is outside the clickable rectangle.
                PlateMotion::Box box{x-4,slow?103:96,48,slow?16:22,1};
                if(plateMotion(&e,&box,1)<0)return 32;
            }else{
                if(testPlates&&i==33&&plateMotion(&e,nullptr,-1)!=0)return 33;
                ctx->ClearRenderTargetView(target.Get(),pixel);
            }
            if(!direct){
                layers::afterOverlay(&e);
                // In the actual game the scoped source may already have flipped.
                ctx->ClearRenderTargetView(target.Get(),zero);
            }
            const auto expected=fp16?0x3c003400b8004400ull:ten?(0xc0000000u|(256u<<20)|(1u<<10)|513u):0xff4000ffu;
            if(e.enqueue(sc.Get(),plain)!=1)return 16;
            stageLayers(2);
            if(!checkPixel(e.input[0].image.Get(),expected))return 17;
            if(w>3840&&!moving&&!checkPixel(e.input[0].image.Get(),expected,w-1,h-1))return 58;
            if(!plain&&(!e.isolated||e.queuedPlain||!checkPixel(e.input[3].image.Get(),expected)))return 18;
            if(direct&&!plain&&!checkPixel(e.input[5].image.Get(),0))return 44;
            if(mixed&&!checkPixel(e.input[5].image.Get(),expected))return 30;
            if(moving){
                if(e.plates.failed||!checkPixel(e.input[0].image.Get(),expected,x,104))return 34;
                if(e.plates.moved)++consecutive;
                else if(i==16||e.reset)consecutive=0;
                else return 36;
                const UINT vx=UINT(x)*rw/w,vy=104*rh/h;
                const auto mv=PackedVector::XMConvertFloatToHalf(-float(shift)/w);
                if(!checkPixel(v.Get(),0,vx,vy,true))return 40;
                if(consecutive>=2){
                    if(i==16||!checkPixel(e.input[5].image.Get(),expected,x,104)||
                       !checkPixel(e.input[5].image.Get(),expected,x+21,104)||
                       !checkPixel(e.input[5].image.Get(),expected,x,100)||
                       !checkPixel(e.input[2].image.Get(),shift?mv:0,vx,vy,true)||
                       !checkPixel(e.input[3].image.Get(),consecutive==2?expected:0,x,104)||
                       !checkPixel(e.input[5].image.Get(),0,x-5,104))return 35;
                    if(consecutive>=3)++smoothed;
                }else if(!checkPixel(e.input[3].image.Get(),expected,x,104)||
                         !checkPixel(e.input[2].image.Get(),0,vx,vy,true))return 36;
            }
            if(int rc=e.generate()){printf("generate %d detail=%08x\n",rc,e.error.load());return 19;}
#ifdef SODIUM_DLSSG
            if(issue13){
                UINT n=i<11?2:i<21?3:4;
                auto mix=nvPresentMixV1(&e);
                if(nvPresentMixV1(&e)!=0||e.nvRetry.load()!=0||e.previousPresents>4||
                    (plain&&mix)||(!plain&&e.previousPresents&&mix!=(1ull<<(16*(e.previousPresents-1)))))return 72;
                if(i==15||i==25){
                    if(e.nvActual!=n||nvRetryMultiplierV1(&e,0)!=2)return 73;
                    printf("#13 re-enabled x%u at frame %d\n",n,i);
                }
                if(!controls&&((i>=7&&i<=10)||(i>=17&&i<=20)||(i>=28&&i<=36))){
                    if(e.previousPresents==n)++verifiedRates;
                    else printf("#13 actual %u vs %u frame %d\n",e.previousPresents,n,i);
                }
            }
#endif
            if(e.useIntel&&!plain&&w>3840){
                xefg_swapchain_present_status_t status{};
                if(e.intel.xefgSwapChainGetLastPresentStatus(e.intel.handle,&status)==0)
                    printf("XeFG %d dt=%.1f reset=%d result=%d presents=%u\n",i,e.dt,e.reset,int(status.frameGenResult),status.framesPresented);
            }
            e.rendering=false;
            CHECK(sc->Present(0,0));
            if(moving){elapsed+=e.dt;atTarget+=e.previousPresents==multiplier;}
            if(slow)std::this_thread::sleep_until(frameStart+milliseconds(low?48:28));
            else Sleep(issue13?33:10);
        }
        if(foreground){
            if(GetForegroundWindow()==d.OutputWindow&&IsWindow(previous))SetForegroundWindow(previous);
            ShowWindow(e.window,SW_HIDE);ShowWindow(d.OutputWindow,SW_HIDE);
        }
        printf("foreground=%u real=%u generated=%u presented=%u\n",active,e.realCount.load(),e.generatedCount.load(),e.displayCount.load());
        if(controls){
            if(!e.wait(e.submitted)||e.realCount!=frames||e.fault)return 20;
            puts("PASS #13 CUDA worker re-enable and counters only (actual multiplier untested)");
            return 0;
        }
        if(issue13){
            if(active<frames-1||verifiedRates<16)return 74;
            printf("PASS #13 CUDA XeFG x2, x3, x4 and direct re-enable, matched %u/17\n",verifiedRates);
        }
        if(testPlates){
            printf("CUDA XeFG: plates smoothed=%u/14 after handoff, %ux%u -> %ux%u, %.1f FPS, %ux=%u/17\n",
                   smoothed,rw,rh,w,h,17000.f/elapsed,multiplier,atTarget);
            if(smoothed<12||e.plates.enabled||e.plates.cur.image||(slow&&atTarget<12))return 37;
        }
        if(!e.wait(e.submitted)||e.realCount!=frames||!e.generatedCount||e.fault)return 20;
        if(e.useIntel&&!e.intel.canCompose()&&e.intel.composing)return 21;
        if(e.swap&&e.drainPresents())return 22;
        if(issue4)printf("PASS: #4 FSR FG active %ux%u, %ux%u output, padded=%d and history reset\n",rw,rh,w,h,padded);
        if(mode=="pq"){
            auto source=fgcolor::sdr;
            CHECK(sc->SetPrivateData(fgcolor::sourceSpaceId,sizeof(source),&source));
            e.color.nextSourceCheck=0;
            if(e.enqueue(sc.Get(),true)!=fgcolor::changed)return 58;
            puts("PASS: tagged HDR10 capture and same-format source change before enqueue");
        }
        // A same-size format change must never reach CopyResource.
        if(issue5){
            target.Reset();back.Reset();
            CHECK(sc->ResizeBuffers(2,w,h,DXGI_FORMAT_R8G8B8A8_UNORM,d.Flags));
        }else e.color.format=DXGI_FORMAT_UNKNOWN;
        if(e.enqueue(sc.Get(),true)!=fgcolor::changed)return 23;
        if(issue5){
            CHECK(fgcolor::probe(sc.Get(),original,e.color,output,&info));
            if(info.actual!=DXGI_FORMAT_R8G8B8A8_UNORM||e.color.wide())return 45;
            puts("PASS: #5 Lightwarden 1080p RGB10 SDR, direct and layered capture, resize back to RGBA8");
        }
        puts("PASS: real buffer probe, GPU color and UI readback, Flip, FG, hot toggle, format change");
        return 0;
    };
    int result=run();
    e.cleanup();
#ifdef SODIUM_DLSSG
    if(e.nv)e.nv->release();
#endif
    DestroyWindow(e.window);DestroyWindow(d.OutputWindow);
    return result;
}
