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
}
