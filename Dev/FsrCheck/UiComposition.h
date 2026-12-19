#pragma once
#include "UiHealth.h"
namespace layers {
// Straight-alpha FSR UI. Choose the least additional opacity needed to
// reproduce the final RGB without clipping even after colour grading.
// Quantize alpha *before* reconstructing RGB to match the RGBA8 texture.
inline constexpr char straightAlpha[]=R"(
    float4 encodeUi(float3 base,float3 finalRgb,float coverage){
        float3 delta=finalRgb-base;
        float3 room=lerp(base,1-base,step(0,delta));
        float3 bound=abs(delta)/max(room,1.0/255);
        float opacity=max(coverage,max(bound.r,max(bound.g,bound.b)));
        opacity=max(1.0,ceil(saturate(opacity)*255.0-0.00001))/255.0;
        return float4(saturate(base+delta/opacity),opacity);
    }
    float4 encodeUi(float3 base,float3 finalRgb,float coverage,bool premultiply){
        float4 value=encodeUi(base,finalRgb,coverage);
        return premultiply?float4(value.rgb*value.a,value.a):value;
    }
)";
struct Mask {
    ComPtr<ID3D11Texture2D> before,after,scene,gameEnd,uiBg;
    ComPtr<ID3D11CommandList> dispatch[3],replay[3];
    ComPtr<ID3D11ComputeShader> cs;
    struct Slot {
        ComPtr<ID3D11Texture2D> finalImage;
        ComPtr<ID3D11UnorderedAccessView> clean,ui;
    } slots[3];
    bool init(ID3D11Device* dev,Surface* first,Surface* second,ID3D11Buffer* params,ID3D11ShaderResourceView* transmittance,Surface* third=nullptr){
        // Compare only within each colour space. A full-screen effect is not UI.
        // k.x: offscreen HUD coverage stored in scene alpha, k.w: tolerance.
        // m.x: 0 colour difference, 1 native HUD with effects, 2 native HUD with overlays only.
        // m.y: binary UI layer (XeFG). m.z: pixels changed between
        // the end of the game frame (t5) and Present are overlays too (Dalamud ImGui text, icons).
        // m.w: t6 holds the target as the first HUD draw found it.
        const std::string shader=std::string(straightAlpha)+R"(
            cbuffer P:register(b0){float4 k;float4 m;};
            Texture2D<float4> scene:register(t0), pre:register(t1), post:register(t2), last:register(t3);
            Texture2D<float> trans:register(t4);
            Texture2D<float4> ended:register(t5), bg:register(t6);
            RWTexture2D<float4> clean:register(u0), ui:register(u1);
            [numthreads(8,8,1)] void main(uint3 p:SV_DispatchThreadID){
                float4 a=scene[p.xy], b,c, d=last[p.xy];
                // Without an effect pass the game-end image is both boundaries.
                // Never read stale pre/post textures or copy two full frames.
                [branch] if(m.x>1.5){b=c=ended[p.xy];}
                else {b=pre[p.xy];c=post[p.xy];}
                const float3 raw=a.rgb;
                bool gameHud=k.x>0&&a.a<.5; a.a=1;
                bool late=any(abs(c.rgb-d.rgb)>k.w);
                if(m.x>0.5){
                    float t=trans[p.xy], cover=1-t;
                    // Anything drawn after the game frame (the ReShade window, other overlays) covers the
                    // HUD as well: it is opaque UI wherever it changed the pixel, HUD underneath or not.
                    // b and c already contain that overlay, so the HUD-less image takes the pre-HUD scene
                    // there: an overlay left in it would be warped along with the scene (ghost text).
                    if(m.z>0.5&&any(abs(ended[p.xy].rgb-b.rgb)>k.w)){clean[p.xy]=a;ui[p.xy]=float4(d.rgb,1);return;}
                    if(late){clean[p.xy]=cover>=0.5/255.0?a:c;ui[p.xy]=float4(d.rgb,1);return;}
                    if(cover<0.5/255.0){clean[p.xy]=c;ui[p.xy]=0;return;}
                    clean[p.xy]=a;
                    // For Acrylic, retain measured coverage and let the bounded
                    // reconstruction account for the difference in backgrounds.
                    // Unknown replacement passes still require an opaque layer.
                    if(k.y<0.5&&m.w>0.5&&any(abs(bg[p.xy].rgb-raw)>3.0/255.0)){ui[p.xy]=float4(d.rgb,1);return;}
                    if(m.y>0.5||cover>254.5/255.0){ui[p.xy]=float4(d.rgb,1);return;}
                    ui[p.xy]=encodeUi(a.rgb,d.rgb,cover,k.z>0.5);
                    return;
                }
                bool early=gameHud||any(abs(a.rgb-b.rgb)>k.w);
                clean[p.xy]=early?a:c;
                ui[p.xy]=(early||late)?float4(d.rgb,1):0;
            })";
        ComPtr<ID3DBlob> code;
        if(FAILED(D3DCompile(shader.data(),shader.size(),nullptr,nullptr,nullptr,"main","cs_5_0",0,0,&code,nullptr))||
           FAILED(dev->CreateComputeShader(code->GetBufferPointer(),code->GetBufferSize(),nullptr,&cs)))return false;
        D3D11_TEXTURE2D_DESC d{};first[0].image->GetDesc(&d);
        d.MiscFlags=0;d.BindFlags=D3D11_BIND_SHADER_RESOURCE;
        for(auto t:{before.GetAddressOf(),after.GetAddressOf(),scene.GetAddressOf()})
            if(FAILED(dev->CreateTexture2D(&d,nullptr,t)))return false;
        slots[0]={first[0].image,first[5].uav,first[3].uav};
        if(third)slots[2]={third[0].image,third[5].uav,third[3].uav};
        slots[1]={second[0].image,second[5].uav,second[3].uav};
        return record(dev,params,nullptr,dispatch)&&(!transmittance||prepareReplay(dev,params,transmittance));
    }
    bool prepareReplay(ID3D11Device* dev,ID3D11Buffer* params,ID3D11ShaderResourceView* transmittance){
        D3D11_TEXTURE2D_DESC desc{};scene->GetDesc(&desc);
        if(SUCCEEDED(dev->CreateTexture2D(&desc,nullptr,&gameEnd))&&SUCCEEDED(dev->CreateTexture2D(&desc,nullptr,&uiBg))&&
           record(dev,params,transmittance,replay))return true;
        gameEnd.Reset();uiBg.Reset();for(auto& list:replay)list.Reset();return false;
    }
    bool record(ID3D11Device* dev,ID3D11Buffer* params,ID3D11ShaderResourceView* transmittance,ComPtr<ID3D11CommandList>* lists){
        ComPtr<ID3D11DeviceContext> deferred;
        if(FAILED(dev->CreateDeferredContext(0,&deferred)))return false;
        D3D11_TEXTURE2D_DESC d{};scene->GetDesc(&d);
        for(int i=0;i<3&&slots[i].finalImage;i++){
            const auto& slot=slots[i];
            ComPtr<ID3D11ShaderResourceView> views[7];
            ID3D11ShaderResourceView* raw[7]{};
            ID3D11Texture2D* src[]={scene.Get(),before.Get(),after.Get(),slot.finalImage.Get(),nullptr,gameEnd.Get(),uiBg.Get()};
            for(int j=0;j<7;j++){
                if(!src[j])continue;
                if(FAILED(dev->CreateShaderResourceView(src[j],nullptr,&views[j])))return false;
                raw[j]=views[j].Get();
            }
            raw[4]=transmittance;
            ID3D11UnorderedAccessView* dst[]={slot.clean.Get(),slot.ui.Get()};
            deferred->CSSetShader(cs.Get(),nullptr,0);
            deferred->CSSetConstantBuffers(0,1,&params);
            deferred->CSSetShaderResources(0,7,raw);
            deferred->CSSetUnorderedAccessViews(0,2,dst,nullptr);
            deferred->Dispatch((d.Width+7)/8,(d.Height+7)/8,1);
            if(FAILED(deferred->FinishCommandList(FALSE,&lists[i])))return false;
        }
        return true;
    }
};

enum class UiEncoding { Straight,Premultiplied,Binary };
struct Protection {
    bool active{};
    unsigned remaining{};
    bool passthrough(bool reliable){
        if(!active){remaining=0;return false;}
        if(!reliable){remaining=8;return true;}
        return remaining&&--remaining!=0;
    }
};
struct UiFrame {
    UiEncoding encoding;
    bool pair,native,ended,background,offscreen,edges,dual,inMask;
};
struct UiCompositor {
    Mask maskFx;
    Coverage coverage;
    ComPtr<ID3D11Buffer> maskParams;
    ID3D11Texture2D *firstSlot{},*thirdSlot{};
    int slotIndex(const Surface* set)const{
        auto p=set[0].image.Get();
        return p==firstSlot?0:p==thirdSlot?2:1;
    }
    bool maskReady{};
    float tolerance=.5f/255;
    UINT lastFlags=~0u;
    int init(ID3D11Device* device,ID3D11DeviceContext* deferred,Surface* input,Surface* work,
             UINT W,UINT H,bool unified,bool hasLayers,std::atomic<unsigned>& error,Surface* third=nullptr){
        D3D11_TEXTURE2D_DESC image{};input[0].image->GetDesc(&image);
        tolerance=image.Format==DXGI_FORMAT_R10G10B10A2_UNORM?.5f/1023:
                  image.Format==DXGI_FORMAT_R16G16B16A16_FLOAT?0.f:.5f/255;
        {
            D3D11_BUFFER_DESC bd{};bd.ByteWidth=32;bd.Usage=D3D11_USAGE_DEFAULT;bd.BindFlags=D3D11_BIND_CONSTANT_BUFFER;
            const float k[8]{0,0,0,tolerance,0,0,0,0};
            D3D11_SUBRESOURCE_DATA sd{k};
            CHECK(device->CreateBuffer(&bd,&sd,&maskParams));
        }
        if(unified){
            // Extract changed pixels before interpolation, including translucent panels.
            // Preserve the final colour on real frames. Unchanged pixels stay transparent.
            const std::string mask=std::string(straightAlpha)+R"(
                cbuffer P:register(b0){float4 k;};
                Texture2D<float4> scene:register(t0);
                Texture2D<float4> finalColor:register(t1);
                RWTexture2D<float4> ui:register(u0);
                [numthreads(8,8,1)] void main(uint3 id:SV_DispatchThreadID){
                    float4 a=scene[id.xy];float3 b=finalColor[id.xy].rgb;
                    float3 delta=b-a.rgb;
                    float3 diff=abs(delta);
                    float peak=max(diff.r,max(diff.g,diff.b));
                    if(peak<=k.w){
                        ui[id.xy]=(k.x>0&&a.a<.5)?float4(b,1):0;
                        return;
                    }
                    // The final Acrylic composite no longer contains coverage.
                    // Soften only small residuals, keeping high-contrast text
                    // and the pixels next to it on the original opaque path.
                    [branch] if(k.y>0 && peak<20.0/255){
                        int2 p=id.xy;
                        float3 nearby=0;
                        [unroll] for(int j=0;j<4;j++){
                            int2 q=p+int2(j==0?-1:j==1?1:0,j==2?-1:j==3?1:0);
                            nearby=max(nearby,abs(scene[q].rgb-finalColor[q].rgb));
                        }
                        if(all(nearby<32.0/255)){
                            ui[id.xy]=encodeUi(a.rgb,b,smoothstep(0,20.0/255,peak),k.z>0.5);
                            return;
                        }
                    }
                    ui[id.xy]=float4(b,1);
                })";
            ComPtr<ID3DBlob> codeMask;ComPtr<ID3D11ComputeShader> extract;
            CHECK(D3DCompile(mask.data(),mask.size(),nullptr,nullptr,nullptr,"main","cs_5_0",0,0,&codeMask,nullptr));
            CHECK(device->CreateComputeShader(codeMask->GetBufferPointer(),codeMask->GetBufferSize(),nullptr,&extract));
            for(auto surfaces:{input,work,third}){
                if(!surfaces)continue;
                ComPtr<ID3D11ShaderResourceView> scene;
                // Retain the same final-colour view with its rotating input slot.
                auto& finalColor=surfaces[0].finalView;
                CHECK(device->CreateShaderResourceView(surfaces[5].image.Get(),nullptr,&scene));
                CHECK(device->CreateShaderResourceView(surfaces[0].image.Get(),nullptr,&finalColor));
                ID3D11ShaderResourceView* views[]={scene.Get(),finalColor.Get()};
                deferred->CSSetShader(extract.Get(),nullptr,0);
                deferred->CSSetConstantBuffers(0,1,maskParams.GetAddressOf());
                deferred->CSSetShaderResources(0,2,views);
                deferred->CSSetUnorderedAccessViews(0,1,surfaces[3].uav.GetAddressOf(),nullptr);
                deferred->Dispatch((W+7)/8,(H+7)/8,1);
                CHECK(deferred->FinishCommandList(FALSE,&surfaces[0].overlay));
            }
            firstSlot=input[0].image.Get();
            thirdSlot=third?third[0].image.Get():nullptr;
            if(hasLayers){
                maskReady=maskFx.init(device,input,work,maskParams.Get(),nullptr,third);
            }
            if(!coverage.init(device,input,work,maskParams.Get(),maskReady?maskFx.scene.Get():nullptr,
                              maskReady?maskFx.before.Get():nullptr,third))coverage={};
            return 0;
        }
        // Keep the interpolated scene wherever the game did not draw the HUD.
        // Preserve exact final RGB for all changed pixels, including font fringes.
        const char hudShader[]=R"(
            cbuffer P:register(b0){float4 k;};
            Texture2D<float4> scene : register(t0);
            Texture2D<float4> finalColor : register(t1);
            RWTexture2D<float4> midpoint : register(u0);
            [numthreads(8,8,1)] void main(uint3 p:SV_DispatchThreadID) {
                float4 color=finalColor.Load(int3(p.xy,0));
                float4 base=scene.Load(int3(p.xy,0));
                if((k.x>0&&base.a<.5)||any(abs(color.rgb-base.rgb)>k.w)) midpoint[p.xy]=color;
            })";
        ComPtr<ID3DBlob> hudCode;
        CHECK(D3DCompile(hudShader,sizeof(hudShader)-1,nullptr,nullptr,nullptr,"main","cs_5_0",0,0,&hudCode,nullptr));
        ComPtr<ID3D11ComputeShader> composite;
        CHECK(device->CreateComputeShader(hudCode->GetBufferPointer(),hudCode->GetBufferSize(),nullptr,&composite));
        ComPtr<ID3D11ShaderResourceView> scene;
        CHECK(device->CreateShaderResourceView(input[5].image.Get(),nullptr,&scene));
        for(int i:{0,4}){
            ComPtr<ID3D11ShaderResourceView> finalColor;
            CHECK(device->CreateShaderResourceView(input[i].image.Get(),nullptr,&finalColor));
            ID3D11ShaderResourceView* sources[]={scene.Get(),finalColor.Get()};
            deferred->CSSetShader(composite.Get(),nullptr,0);
            deferred->CSSetConstantBuffers(0,1,maskParams.GetAddressOf());
            deferred->CSSetShaderResources(0,2,sources);
            deferred->CSSetUnorderedAccessViews(0,1,input[3].uav.GetAddressOf(),nullptr);
            deferred->Dispatch((W+7)/8,(H+7)/8,1);
            CHECK(deferred->FinishCommandList(FALSE,&input[i].overlay));
        }
        firstSlot=input[0].image.Get();
        if(!coverage.init(device,input,nullptr,nullptr,nullptr,nullptr))coverage={};
        return 0;
    }
    void midpoint(ID3D11DeviceContext* context,Surface* input,bool coverageInAlpha){
        if(lastFlags!=UINT(coverageInAlpha)){
            lastFlags=UINT(coverageInAlpha);
            const float values[8]{float(coverageInAlpha),0,0,tolerance};
            context->UpdateSubresource(maskParams.Get(),0,nullptr,values,0,0);
        }
        context->ExecuteCommandList(input[0].overlay.Get(),TRUE);
    }
    void compose(ID3D11DeviceContext* context,Surface* input,const UiFrame& frame){
        const bool layered=frame.pair||frame.native;
        if(!layered&&frame.inMask)context->CopyResource(input[5].image.Get(),maskFx.scene.Get());
        if(!layered&&frame.dual)return;
        const UINT flags=UINT(frame.native)|(frame.ended<<1)|(frame.background<<2)|(frame.offscreen<<3)|
                         (frame.edges<<4)|(UINT(frame.encoding)<<5)|(frame.pair<<7);
        if(flags!=lastFlags){
            lastFlags=flags;
            const float values[8]{float(frame.offscreen),float(frame.edges),float(frame.encoding==UiEncoding::Premultiplied),tolerance,
                frame.native?(frame.pair?1.f:2.f):0.f,float(frame.encoding==UiEncoding::Binary),float(frame.ended),float(frame.background)};
            context->UpdateSubresource(maskParams.Get(),0,nullptr,values,0,0);
        }
        if(layered){
            if(!frame.inMask)context->CopyResource(maskFx.scene.Get(),input[5].image.Get());
            auto& lists=frame.native?maskFx.replay:maskFx.dispatch;
            context->ExecuteCommandList(lists[slotIndex(input)].Get(),TRUE);
        }else context->ExecuteCommandList(input[0].overlay.Get(),TRUE);
    }
};
}
