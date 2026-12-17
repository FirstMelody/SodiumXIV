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
inline void (*earlyEffects)(void* runtime)=nullptr;
inline void beginEffects(void* runtime,void* cmd,UINT64,UINT64){
    auto& s=current;
    if(!s.back){if(earlyEffects)earlyEffects(runtime);return;}
    if(s.runtime)return;
    s.runtime=runtime;s.commands=cmd;
    if(s.before)s.context->CopyResource(s.before.Get(),s.back.Get());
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
