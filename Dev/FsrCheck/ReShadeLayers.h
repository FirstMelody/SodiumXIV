#pragma once
#include <mutex>
// ReShade add-on ABI. Learn runtime and command list inside the scoped game Present.
// The DX12 output, other threads and Present calls outside this scope are ignored.
namespace layers {
// Kernel::SwapChain::Present can call ResizeBuffers inside our layer scope.
// Keep the chain, never a buffer or view. A texture-local tag also catches
// same-size replacements even if the allocator reuses the old COM address.
inline constexpr GUID bufferTag={0x5c77239d,0xe378,0x4cd1,{0x8c,0xa3,0x42,0x99,0xb6,0xfa,0xb1,0xd1}};
inline UINT64 bufferId(ID3D11Texture2D* image,bool create=false){
    UINT64 id=0;
    UINT size=sizeof(id);
    if(SUCCEEDED(image->GetPrivateData(bufferTag,&size,&id))&&size==sizeof(id)&&id)return id;
    if(!create)return 0;
    static std::atomic<UINT64> next{1};
    id=next.fetch_add(1,std::memory_order_relaxed);
    return SUCCEEDED(image->SetPrivateData(bufferTag,sizeof(id),&id))?id:0;
}
// ReShade 6.5 and older cannot unwrap its device context. Private data set through
// the proxy is stored on the real context, which is the one draw events expose.
inline constexpr GUID contextGuid={0x1d0c7f52,0x6a4b,0x4f0e,{0x9b,0x53,0x27,0xe1,0x84,0xc6,0x3d,0x70}};
inline UINT64 contextId(ID3D11DeviceContext* context){
    UINT64 id=0;
    UINT size=sizeof(id);
    return SUCCEEDED(context->GetPrivateData(contextGuid,&size,&id))&&size==sizeof(id)?id:0;
}
inline UINT64 tagContext(ID3D11DeviceContext* context){
    static std::atomic<UINT64> next{1};
    const UINT64 id=next.fetch_add(1,std::memory_order_relaxed);
    return SUCCEEDED(context->SetPrivateData(contextGuid,sizeof(id),&id))?id:0;
}
struct Frame {
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<IDXGISwapChain> source;
    UINT64 id{};
    ComPtr<ID3D11Texture2D> finalImage,before,after;
    void* runtime{};
    void* commands{};
    bool began{},pair{},captured{},overlay{},partial{};
    // Runs with the state that was bound before ReShade's own rendering.
    void (*resolve)(void* owner){};
    void* owner{};
    bool overlayOnly()const{return overlay&&!began&&!pair&&!partial&&runtime;}
    bool acquire(ComPtr<ID3D11Texture2D>& back){
        if(id&&SUCCEEDED(source->GetBuffer(0,IID_PPV_ARGS(&back)))&&bufferId(back.Get())==id)return true;
        id=0;
        captured=pair=overlay=false;
        return false;
    }
    bool copyTo(ID3D11Texture2D* target){
        ComPtr<ID3D11Texture2D> back;
        if(!acquire(back))return false;
        context->CopyResource(target,back.Get());
        return true;
    }
    bool copy(){
        captured=copyTo(finalImage.Get());
        return captured;
    }
};
inline thread_local Frame current;
inline void (*earlyEffects)(void* runtime)=nullptr;
inline void beginEffects(void* runtime,void* cmd,UINT64,UINT64){
    auto& s=current;
    if(!s.source){if(earlyEffects)earlyEffects(runtime);return;}
    if(s.runtime)return;
    s.began=true;s.runtime=runtime;s.commands=cmd;
    if(s.before)s.copyTo(s.before.Get());
}
// Effects rendered mid-frame (Shader Toggler "before UI" groups) arrive outside
// the Present scope. The bridge refreshes its pre-HUD snapshot from that target.
inline void (*lateEffects)(void* runtime,void* cmd,UINT64 rtv)=nullptr;
inline void finishEffects(void* runtime,void* cmd,UINT64 rtv,UINT64){
    auto& s=current;
    if(!s.source){if(lateEffects)lateEffects(runtime,cmd,rtv);return;}
    if(!s.began||!s.after||s.runtime!=runtime)return;
    s.pair=s.copyTo(s.after.Get());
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
    if(!s.source||(s.runtime&&s.runtime!=runtime))return;
    if(!s.copy())return;
    if(s.resolve)s.resolve(s.owner);
    s.runtime=runtime;
    s.overlay=true;
}
// ReShade can dispatch a callback already fetched before unregister. Keep
// one set of entry points resident, not a new bridge DLL for every build.
// Only these five function signatures cross the versioned relay boundary.
struct Targets {
    decltype(&beginEffects) begin;
    decltype(&finishEffects) end;
    decltype(&afterOverlay) overlay;
    decltype(&onDrawEvent) draw;
    decltype(&onDrawIndexedEvent) indexed;
};
inline const Targets local{beginEffects,finishEffects,afterOverlay,onDrawEvent,onDrawIndexedEvent};
inline std::atomic<const Targets*> target{};
inline std::atomic<unsigned> readers{};
struct Dispatch {
    const Targets* f;
    Dispatch(){++readers;f=target.load();}
    ~Dispatch(){--readers;}
};
inline void relayBegin(void* r,void* c,UINT64 a,UINT64 b){Dispatch d;if(d.f)d.f->begin(r,c,a,b);}
inline void relayEnd(void* r,void* c,UINT64 a,UINT64 b){Dispatch d;if(d.f)d.f->end(r,c,a,b);}
inline void relayOverlay(void* r){Dispatch d;if(d.f)d.f->overlay(r);}
inline bool relayDraw(void* c,UINT n,UINT i,UINT v,UINT j){Dispatch d;return d.f&&d.f->draw(c,n,i,v,j);}
inline bool relayIndexed(void* c,UINT n,UINT i,UINT v,INT o,UINT j){Dispatch d;return d.f&&d.f->indexed(c,n,i,v,o,j);}
inline HMODULE host{};
inline HMODULE anchor{},draining{};
inline bool pinned{},tried{};
inline std::atomic<bool> attached{};
inline std::mutex registration;
inline bool registerTargets(HMODULE mod,const Targets* next){
    std::lock_guard lock(registration);
    if(!mod || target.load())return false;
    // A callback overlapped detach. Release that one extra reference only
    // from a subsequent bind, never from inside another draw callback.
    if(draining){
        if(readers.load())return false;
        FreeLibrary(draining);
        draining=nullptr;
    }
    auto reg=reinterpret_cast<bool(*)(HMODULE,UINT)>(GetProcAddress(mod,"ReShadeRegisterAddon"));
    auto event=reinterpret_cast<void(*)(UINT,void*)>(GetProcAddress(mod,"ReShadeRegisterEvent"));
    if(!reg||!event||!GetProcAddress(mod,"ReShadeUnregisterEvent")||
       !GetProcAddress(mod,"ReShadeUnregisterAddon"))return false;
    HMODULE self{};
    auto addr=reinterpret_cast<LPCWSTR>(&relayOverlay);
    // Keep native event targets valid across developer reloads: the module is pinned once and
    // never unmapped, so a callback still running while detach() unregisters stays valid. No
    // managed delegate or engine pointer is retained, and all frame references are scoped.
    if(!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS|(pinned?GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT:0),addr,&self))return false;
    const bool hadPin=pinned;pinned=true;
    NAME="SodiumXIV";
    // A rejected registration can reflect a user-disabled add-on.
    bool registered=reg(self,1);
    if(!registered){if(!hadPin){FreeLibrary(self);pinned=false;}return false;}
    host=mod;anchor=self;
    target.store(next);
    event(76,reinterpret_cast<void*>(&relayBegin));
    event(77,reinterpret_cast<void*>(&relayEnd));
    event(75,reinterpret_cast<void*>(&relayOverlay));
    event(52,reinterpret_cast<void*>(&relayDraw));
    event(53,reinterpret_cast<void*>(&relayIndexed));
    return true;
}
// On plugin unload: leave ReShade's add-on list and event tables, so a reload registers under the
// same name again instead of piling up "SodiumXIV #n" entries. The module itself stays mapped.
inline void unregisterTargets(const Targets* previous){
    std::lock_guard lock(registration);
    if(!target.compare_exchange_strong(previous,nullptr))return;
    if(previous!=&local && readers.load())
        GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,reinterpret_cast<LPCWSTR>(previous),&draining);
    auto removeEvent=reinterpret_cast<void(*)(UINT,void*)>(GetProcAddress(host,"ReShadeUnregisterEvent"));
    auto removeAddon=reinterpret_cast<void(*)(HMODULE)>(GetProcAddress(host,"ReShadeUnregisterAddon"));
    if(removeEvent){
        removeEvent(76,reinterpret_cast<void*>(&relayBegin));
        removeEvent(77,reinterpret_cast<void*>(&relayEnd));
        removeEvent(75,reinterpret_cast<void*>(&relayOverlay));
        removeEvent(52,reinterpret_cast<void*>(&relayDraw));
        removeEvent(53,reinterpret_cast<void*>(&relayIndexed));
    }
    if(removeAddon)removeAddon(anchor);
    host=nullptr;
}
struct RelayV1 {
    decltype(&registerTargets) add;
    decltype(&unregisterTargets) remove;
};
inline const RelayV1 resident{registerTargets,unregisterTargets};
inline const RelayV1* relay=&resident;
inline bool attach(HMODULE mod){return relay->add(mod,&local);}
inline void detach(){
    tried=false;
    if(attached.exchange(false))relay->remove(&local);
    relay=&resident;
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
        for(auto name:{L"SodiumLightApi.dll",L"dxgi.dll",L"ReShade64.dll",L"d3d11.dll"}){
            auto mod=GetModuleHandleW(name);
            if(mod!=owner&&attach(mod))return true;
        }
        return false;
    }();
    attached=active;
    return active;
}
}
