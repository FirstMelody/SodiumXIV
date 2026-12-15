#pragma once
// ReShade add-on ABI. Learn runtime and command list inside the scoped game Present.
// The DX12 output, other threads and Present calls outside this scope are ignored.
namespace layers {
struct Frame {
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<ID3D11Texture2D> back,finalImage,before,after;
    void* runtime{};
    void* commands{};
    bool pair{},captured{},overlay{},partial{};
    void copy(){
        if(back){context->CopyResource(finalImage.Get(),back.Get());captured=true;}
    }
};
inline thread_local Frame current;
inline void beginEffects(void* runtime,void* cmd,UINT64,UINT64){
    auto& s=current;
    if(!s.before||s.runtime)return;
    s.runtime=runtime;s.commands=cmd;
    s.context->CopyResource(s.before.Get(),s.back.Get());
}
// Effects rendered mid-frame (Shader Toggler "before UI" groups) arrive outside
// the Present scope. The bridge refreshes its pre-HUD snapshot from that target.
inline void (*lateEffects)(void* runtime,UINT64 rtv)=nullptr;
inline void finishEffects(void* runtime,void*,UINT64 rtv,UINT64){
    auto& s=current;
    if(!s.back){if(lateEffects)lateEffects(runtime,rtv);return;}
    if(!s.after||s.runtime!=runtime)return;
    s.context->CopyResource(s.after.Get(),s.back.Get());
    s.pair=true;
}
// Every draw on the game's context, for the native UI mask. cmd is reshade::api::command_list*.
inline bool (*drawHook)(void* cmd,int indexed,UINT count,UINT instances,UINT first,INT offset,UINT firstInstance)=nullptr;
inline bool onDrawEvent(void* cmd,UINT count,UINT instances,UINT first,UINT firstInstance){
    return drawHook?drawHook(cmd,0,count,instances,first,0,firstInstance):false;
}
inline bool onDrawIndexedEvent(void* cmd,UINT count,UINT instances,UINT first,INT offset,UINT firstInstance){
    return drawHook?drawHook(cmd,1,count,instances,first,offset,firstInstance):false;
}
inline void afterOverlay(void* runtime){
    auto& s=current;
    if(!s.back||(s.runtime&&s.runtime!=runtime))return;
    s.copy();
    s.runtime=runtime;
    s.overlay=true;
}
// The ReShade module this bridge is registered with, and whether the pin below is already held.
inline HMODULE host{};
inline bool pinned{},tried{};
inline std::atomic<bool> attached{};
inline bool attach(HMODULE mod){
    if(!mod)return false;
    auto reg=reinterpret_cast<bool(*)(HMODULE,UINT)>(GetProcAddress(mod,"ReShadeRegisterAddon"));
    auto event=reinterpret_cast<void(*)(UINT,void*)>(GetProcAddress(mod,"ReShadeRegisterEvent"));
    if(!reg||!event)return false;
    HMODULE self{};
    auto addr=reinterpret_cast<LPCWSTR>(&afterOverlay);
    // Keep native event targets valid across developer reloads: the module is pinned once and
    // never unmapped, so a callback still running while detach() unregisters stays valid. No
    // managed delegate or engine pointer is retained, and all frame references are scoped.
    if(!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS|(pinned?GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT:0),addr,&self))return false;
    const bool hadPin=pinned;pinned=true;
    NAME="SodiumXIV";
    // A rejected registration can reflect a user-disabled add-on.
    bool registered=reg(self,1);
    if(!registered){if(!hadPin){FreeLibrary(self);pinned=false;}return false;}
    host=mod;
    event(76,reinterpret_cast<void*>(&beginEffects));
    event(77,reinterpret_cast<void*>(&finishEffects));
    event(75,reinterpret_cast<void*>(&afterOverlay));
    event(52,reinterpret_cast<void*>(&onDrawEvent));       // draw
    event(53,reinterpret_cast<void*>(&onDrawIndexedEvent)); // draw_indexed
    return true;
}
// On plugin unload: leave ReShade's add-on list and event tables, so a reload registers under the
// same name again instead of piling up "SodiumXIV #n" entries. The module itself stays mapped.
inline void detach(){
    tried=false;
    if(!attached.exchange(false))return;
    auto removeEvent=reinterpret_cast<void(*)(UINT,void*)>(GetProcAddress(host,"ReShadeUnregisterEvent"));
    auto removeAddon=reinterpret_cast<void(*)(HMODULE)>(GetProcAddress(host,"ReShadeUnregisterAddon"));
    HMODULE self{};
    if(!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS|GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
        reinterpret_cast<LPCWSTR>(&afterOverlay),&self))return;
    if(removeEvent){
        removeEvent(76,reinterpret_cast<void*>(&beginEffects));
        removeEvent(77,reinterpret_cast<void*>(&finishEffects));
        removeEvent(75,reinterpret_cast<void*>(&afterOverlay));
        removeEvent(52,reinterpret_cast<void*>(&onDrawEvent));
        removeEvent(53,reinterpret_cast<void*>(&onDrawIndexedEvent));
    }
    if(removeAddon)removeAddon(self);
}
inline bool connect(IDXGISwapChain* source){
    if(attached)return true;
    if(tried)return false;
    tried=true;
    const bool active=[source]{
        HMODULE owner{};
        if(source)GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS|GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            reinterpret_cast<LPCWSTR>((*reinterpret_cast<void***>(source))[0]),&owner);
        if(attach(owner))return true;
        for(auto name:{L"dxgi.dll",L"ReShade64.dll",L"d3d11.dll"}){
            auto mod=GetModuleHandleW(name);
            if(mod!=owner&&attach(mod))return true;
        }
        return false;
    }();
    attached=active;
    return active;
}
// One 256-thread group at most once per second. Read a single counter
// asynchronously, never full-size staging textures on the render thread.
struct Coverage {
    ComPtr<ID3D11CommandList> list;
    ComPtr<ID3D11Buffer> read;
    UINT64 next{},due{};
    bool init(ID3D11Device* dev,ID3D11Texture2D* scene,ID3D11Texture2D* before,ID3D11Buffer* params){
        const char shader[]=R"(
            cbuffer P:register(b0){float4 k;};
            Texture2D<float4> scene:register(t0),pre:register(t1);
            RWBuffer<uint> count:register(u0);
            groupshared uint hits;
            [numthreads(256,1,1)] void main(uint i:SV_GroupIndex){
                if(i==0)hits=0;
                GroupMemoryBarrierWithGroupSync();
                uint w,h;scene.GetDimensions(w,h);
                uint n=0;
                for(uint j=i;j<2304;j+=256){
                    uint2 p=(uint2(j%64,j/64)*2+1)*uint2(w,h)/uint2(128,72);
                    float4 a=scene[p];
                    if((k.x>0&&a.a<.5)||any(abs(a.rgb-pre[p].rgb)>k.w))n++;
                }
                InterlockedAdd(hits,n);
                GroupMemoryBarrierWithGroupSync();
                if(i==0)count[0]=hits;
            })";
        ComPtr<ID3DBlob> code;
        ComPtr<ID3D11ComputeShader> cs;
        ComPtr<ID3D11DeviceContext> dc;
        ComPtr<ID3D11Buffer> result;
        D3D11_BUFFER_DESC d{};d.ByteWidth=4;d.BindFlags=D3D11_BIND_UNORDERED_ACCESS;
        D3D11_UNORDERED_ACCESS_VIEW_DESC u{};u.ViewDimension=D3D11_UAV_DIMENSION_BUFFER;
        u.Format=DXGI_FORMAT_R32_UINT;u.Buffer.NumElements=1;
        ComPtr<ID3D11UnorderedAccessView> out;
        ComPtr<ID3D11ShaderResourceView> a,b;
        if(FAILED(D3DCompile(shader,sizeof(shader)-1,nullptr,nullptr,nullptr,"main","cs_5_0",0,0,&code,nullptr))||
           FAILED(dev->CreateComputeShader(code->GetBufferPointer(),code->GetBufferSize(),nullptr,&cs))||
           FAILED(dev->CreateDeferredContext(0,&dc))||FAILED(dev->CreateBuffer(&d,nullptr,&result))||
           FAILED(dev->CreateUnorderedAccessView(result.Get(),&u,&out))||
           FAILED(dev->CreateShaderResourceView(scene,nullptr,&a))||
           FAILED(dev->CreateShaderResourceView(before,nullptr,&b)))return false;
        d.BindFlags=0;d.Usage=D3D11_USAGE_STAGING;d.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
        if(FAILED(dev->CreateBuffer(&d,nullptr,&read)))return false;
        ID3D11ShaderResourceView* views[]={a.Get(),b.Get()};
        dc->CSSetShader(cs.Get(),nullptr,0);
        dc->CSSetConstantBuffers(0,1,&params);
        dc->CSSetShaderResources(0,2,views);
        dc->CSSetUnorderedAccessViews(0,1,out.GetAddressOf(),nullptr);
        dc->Dispatch(1,1,1);
        dc->CopyResource(read.Get(),result.Get());
        return SUCCEEDED(dc->FinishCommandList(FALSE,&list));
    }
};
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
    ComPtr<ID3D11CommandList> dispatch[2],replay[2];
    ComPtr<ID3D11ComputeShader> cs;
    struct Slot {
        ComPtr<ID3D11Texture2D> finalImage;
        ComPtr<ID3D11UnorderedAccessView> clean,ui;
    } slots[2];
    bool init(ID3D11Device* dev,Surface* first,Surface* second,ID3D11Buffer* params,ID3D11ShaderResourceView* transmittance){
        // Compare only within each colour space. A full-screen effect is not UI.
        // k.x: offscreen HUD coverage stored in scene alpha, k.w: tolerance.
        // m.x: take the early layer from the native UI mask (t4, transmittance of the HUD draws)
        // instead of colour differences. m.y: binary UI layer (XeFG). m.z: pixels changed between
        // the end of the game frame (t5) and Present are overlays too (Dalamud ImGui text, icons).
        // m.w: t6 holds the target as the first HUD draw found it.
        const std::string shader=std::string(straightAlpha)+R"(
            cbuffer P:register(b0){float4 k;float4 m;};
            Texture2D<float4> scene:register(t0), pre:register(t1), post:register(t2), last:register(t3);
            Texture2D<float> trans:register(t4);
            Texture2D<float4> ended:register(t5), bg:register(t6);
            RWTexture2D<unorm float4> clean:register(u0), ui:register(u1);
            [numthreads(8,8,1)] void main(uint3 p:SV_DispatchThreadID){
                float4 a=scene[p.xy], b=pre[p.xy], c=post[p.xy], d=last[p.xy];
                const float3 raw=a.rgb;
                bool gameHud=k.x>0&&a.a<.5; a.a=1;
                bool late=any(abs(c.rgb-d.rgb)>0.5/255.0);
                if(m.x>0.5){
                    float t=trans[p.xy], cover=1-t;
                    // Anything drawn after the game frame (the ReShade window, other overlays) covers the
                    // HUD as well: it is opaque UI wherever it changed the pixel, HUD underneath or not.
                    // b and c already contain that overlay, so the HUD-less image takes the pre-HUD scene
                    // there: an overlay left in it would be warped along with the scene (ghost text).
                    if(m.z>0.5&&any(abs(ended[p.xy].rgb-b.rgb)>0.5/255.0)){clean[p.xy]=a;ui[p.xy]=float4(d.rgb,1);return;}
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
        slots[1]={second[0].image,second[5].uav,second[3].uav};
        return record(dev,params,nullptr,dispatch)&&(!transmittance||prepareReplay(dev,params,transmittance));
    }
    bool prepareReplay(ID3D11Device* dev,ID3D11Buffer* params,ID3D11ShaderResourceView* transmittance){
        D3D11_TEXTURE2D_DESC desc{};scene->GetDesc(&desc);
        if(SUCCEEDED(dev->CreateTexture2D(&desc,nullptr,&gameEnd))&&SUCCEEDED(dev->CreateTexture2D(&desc,nullptr,&uiBg))&&
           record(dev,params,transmittance,replay))return true;
        gameEnd.Reset();uiBg.Reset();replay[0].Reset();replay[1].Reset();return false;
    }
    bool record(ID3D11Device* dev,ID3D11Buffer* params,ID3D11ShaderResourceView* transmittance,ComPtr<ID3D11CommandList>* lists){
        ComPtr<ID3D11DeviceContext> deferred;
        if(FAILED(dev->CreateDeferredContext(0,&deferred)))return false;
        D3D11_TEXTURE2D_DESC d{};scene->GetDesc(&d);
        for(int i=0;i<2;i++){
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
}
