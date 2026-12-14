#pragma once
// ReShade add-on ABI. Only observe the game thread's scoped D3D11 Present.
// The DX12 output, other threads and Present calls outside this scope are ignored.
namespace layers {
struct Frame {
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<ID3D11Texture2D> back,finalImage,before,after;
    void* runtime{};
    bool pair{},captured{},overlay{},partial{};
    void copy(){
        if(back){context->CopyResource(finalImage.Get(),back.Get());captured=true;}
    }
};
inline thread_local Frame current;
inline void beginEffects(void* runtime,void*,UINT64,UINT64){
    auto& s=current;
    if(!s.before||s.runtime)return;
    s.runtime=runtime;
    s.context->CopyResource(s.before.Get(),s.back.Get());
}
// Effects rendered mid-frame (Shader Toggler "before UI" groups) arrive outside
// the Present scope. The bridge refreshes its pre-HUD snapshot from that target.
inline void (*lateEffects)(UINT64 rtv)=nullptr;
inline void finishEffects(void* runtime,void*,UINT64 rtv,UINT64){
    auto& s=current;
    if(!s.back){if(lateEffects)lateEffects(rtv);return;}
    if(!s.after||s.runtime!=runtime)return;
    s.context->CopyResource(s.after.Get(),s.back.Get());
    s.pair=true;
}
inline void afterOverlay(void* runtime){
    auto& s=current;
    if(!s.back||(s.runtime&&s.runtime!=runtime))return;
    s.copy();
    s.overlay=true;
}
inline bool attach(HMODULE mod){
    if(!mod)return false;
    auto reg=reinterpret_cast<bool(*)(HMODULE,UINT)>(GetProcAddress(mod,"ReShadeRegisterAddon"));
    auto event=reinterpret_cast<void(*)(UINT,void*)>(GetProcAddress(mod,"ReShadeRegisterEvent"));
    if(!reg||!event)return false;
    HMODULE self{};
    auto addr=reinterpret_cast<LPCWSTR>(&afterOverlay);
    if(!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,addr,&self))return false;
    // Keep native event targets valid across developer reloads. No managed
    // delegate or engine pointer is retained, and all frame references are scoped.
    // ReShade reads the exported NAME at registration and rejects duplicates. An earlier
    // copy of this bridge (plugin reload without a game restart) still holds "SodiumXIV".
    bool registered=reg(self,1);
    static char retryName[32];
    for(int i=2;!registered&&i<=9;i++){
        snprintf(retryName,sizeof retryName,"SodiumXIV #%d",i);
        NAME=retryName;
        registered=reg(self,1);
    }
    if(!registered){FreeLibrary(self);return false;}
    event(76,reinterpret_cast<void*>(&beginEffects));
    event(77,reinterpret_cast<void*>(&finishEffects));
    event(75,reinterpret_cast<void*>(&afterOverlay));
    return true;
}
inline bool connect(IDXGISwapChain* source){
    static const bool active=[source]{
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
    return active;
}
struct Mask {
    ComPtr<ID3D11Texture2D> before,after,scene;
    ComPtr<ID3D11CommandList> dispatch[2];
    bool init(ID3D11Device* dev,Surface* first,Surface* second,ID3D11Buffer* params){
        // Compare only within each colour space. A full-screen effect is not UI.
        // k.rgb: the game's final brightness curve (out=in^k), k.w: tolerance.
        const char shader[]=R"(
            cbuffer P:register(b0){float4 k;};
            Texture2D<float4> scene:register(t0), pre:register(t1), post:register(t2), last:register(t3);
            RWTexture2D<unorm float4> clean:register(u0), ui:register(u1);
            [numthreads(8,8,1)] void main(uint3 p:SV_DispatchThreadID){
                float4 a=scene[p.xy], b=pre[p.xy], c=post[p.xy], d=last[p.xy];
                a.rgb=pow(saturate(a.rgb),k.rgb);
                bool early=any(abs(a.rgb-b.rgb)>k.w);
                bool late=any(abs(c.rgb-d.rgb)>0.5/255.0);
                clean[p.xy]=early?a:c;
                ui[p.xy]=(early||late)?float4(d.rgb,1):0;
            })";
        ComPtr<ID3DBlob> code;
        ComPtr<ID3D11ComputeShader> cs;
        ComPtr<ID3D11DeviceContext> deferred;
        if(FAILED(D3DCompile(shader,sizeof(shader)-1,nullptr,nullptr,nullptr,"main","cs_5_0",0,0,&code,nullptr))||
           FAILED(dev->CreateComputeShader(code->GetBufferPointer(),code->GetBufferSize(),nullptr,&cs))||
           FAILED(dev->CreateDeferredContext(0,&deferred)))return false;
        D3D11_TEXTURE2D_DESC d{};first[0].image->GetDesc(&d);
        d.MiscFlags=0;d.BindFlags=D3D11_BIND_SHADER_RESOURCE;
        for(auto t:{before.GetAddressOf(),after.GetAddressOf(),scene.GetAddressOf()})
            if(FAILED(dev->CreateTexture2D(&d,nullptr,t)))return false;
        for(int i=0;i<2;i++){
            auto slot=i?second:first;
            ComPtr<ID3D11ShaderResourceView> views[4];
            ID3D11ShaderResourceView* raw[4]{};
            ID3D11Texture2D* src[]={scene.Get(),before.Get(),after.Get(),slot[0].image.Get()};
            for(int j=0;j<4;j++){
                if(FAILED(dev->CreateShaderResourceView(src[j],nullptr,&views[j])))return false;
                raw[j]=views[j].Get();
            }
            ID3D11UnorderedAccessView* dst[]={slot[5].uav.Get(),slot[3].uav.Get()};
            deferred->CSSetShader(cs.Get(),nullptr,0);
            deferred->CSSetConstantBuffers(0,1,&params);
            deferred->CSSetShaderResources(0,4,raw);
            deferred->CSSetUnorderedAccessViews(0,2,dst,nullptr);
            deferred->Dispatch((d.Width+7)/8,(d.Height+7)/8,1);
            if(FAILED(deferred->FinishCommandList(FALSE,&dispatch[i])))return false;
        }
        return true;
    }
};
}
