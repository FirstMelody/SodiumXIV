// SodiumXIV's optional, process-local ReShade add-on. Only access FX on the
// runtime thread. Never retain ReShade variable/technique handles across frames.
#include <windows.h>
#include <reshade.hpp>
#include <algorithm>
#include <cmath>
#include <mutex>
#include <string>
#include <d3d11.h>
#include <wrl/client.h>
#include <vector>

using Runtime = reshade::api::effect_runtime;
struct Setting { const char *file, *name; char kind; float low, high; };
#include "Controls.inc"
static_assert(std::size(settings) <= 64);

struct Channel {
    DWORD magic, version;
    volatile LONG seq;
    DWORD count;
    ULONGLONG tick;
    LONG ack;
    DWORD matched;
    UINT64 window;
    UINT64 mask;
    DWORD applied;
    DWORD masterVersion;
    volatile LONG master;
    DWORD reserved;
    float values[64];
    volatile LONG mix; // 1 LW, 2 user, 3 both, bit 3 = visible
    DWORD overlap;
    float lwMs, userMs;
    UINT64 measured, heartbeat;
    DWORD overlayVersion;
    volatile LONG openOverlay;
    DWORD depthVersion;
    volatile LONG depthSeq;
    UINT64 depthWindow,depthSource,depthTick;
    UINT w,h,W,H;
    LONG depthStatus;
    DWORD motionVersion;
    UINT64 motionSource;
    LONG motionStatus;
};
static_assert(offsetof(Channel,depthVersion)==360&&offsetof(Channel,depthStatus)==408);
static_assert(offsetof(Channel,motionVersion)==412&&offsetof(Channel,motionSource)==416&&
              offsetof(Channel,motionStatus)==424&&sizeof(Channel)==432);
static_assert(offsetof(Channel, values) == 64);
static_assert(offsetof(Channel, mix)==320 && offsetof(Channel, heartbeat)==344);
static_assert(offsetof(Channel, openOverlay)==356);
static HANDLE file;
static Channel *channel;
static std::mutex guard;
static Runtime *owner;
static float initial[64], last[64];
static UINT64 saved;
static LONG generation;
static ULONGLONG retry;
static bool privateHost;
static Runtime *masterOwner;
static bool previousEffects;
#include "EffectGroups.hpp"
#include "SceneDepth.hpp"

static void beginDepth(Runtime *rt,Command *cmd,View target,View){
    std::lock_guard lock(guard);
    if(channel)sceneDepth.begin(rt,cmd,target,*channel);
}
static void finishDepth(Runtime *rt,Command *cmd,View,View){
    std::lock_guard lock(guard);
    sceneDepth.finish(rt,cmd,channel);
}

// Only SodiumLight has an exclusive LW-only shader list. Do not toggle a
// shared ReShade runtime, even if an old command is left in the channel.
static void applyMaster(Runtime *rt,Channel &c){
    if(!privateHost || (masterOwner && masterOwner!=rt))return;
    LONG state=InterlockedCompareExchange(&c.master,0,0);
    if(state!=1 && state!=2){
        if(masterOwner)rt->set_effects_state(previousEffects);
        masterOwner=nullptr;
        return;
    }
    if(!masterOwner){
        if(rt->get_device()->get_api()!=reshade::api::device_api::d3d11 ||
           (c.window!=reinterpret_cast<UINT64>(rt->get_hwnd()) && !(state==2 && !c.window)))return;
        masterOwner=rt;
        previousEffects=rt->get_effects_state();
    }
    if(rt->get_effects_state()!=(state==1))rt->set_effects_state(state==1);
}

// The dedicated runtime is created before Dalamud, sometimes without it.
// Mute before the first effect pass, without changing preset techniques.
static void initialize(Runtime *rt){
    std::lock_guard lock(guard);
    if(channel)applyMaster(rt,*channel);
}

static bool update(Runtime *rt, unsigned i, float value, bool restore) {
    const auto &s = settings[i];
    const UINT64 bit = 1ull<<i;
    if (restore && !(saved & bit)) return false;
    auto technique = reshade::api::effect_technique{};
    auto uniform = reshade::api::effect_uniform_variable{};
    float current;
    if(s.kind=='T'){
        technique=rt->find_technique(s.file,s.name);
        if (!technique.handle) return false;
        current=rt->get_technique_state(technique)?1.f:0.f;
    }else{
        uniform=rt->find_uniform_variable(s.file,s.name);
        if (!uniform.handle) return false;
        if(s.kind=='I'){
            int v=0;
            rt->get_uniform_value_int(uniform,&v,1);
            current=static_cast<float>(v);
        }else rt->get_uniform_value_float(uniform,&current,1);
    }
    if(restore){
        if(current!=last[i])return false; // Preserve edits made by another owner.
        value=initial[i];
    }else{
        if(!std::isfinite(value))return false;
        value=std::clamp(value,s.low,s.high);
        if(s.kind!='F')value=std::round(value);
        if(!(saved & bit))initial[i]=current;
        saved|=bit;
        last[i]=value;
    }
    if(current!=value){
        if(s.kind=='T')rt->set_technique_state(technique,value!=0);
        else if(s.kind=='I'){
            const int v=static_cast<int>(value);
            rt->set_uniform_value_int(uniform,&v,1);
        }else rt->set_uniform_value_float(uniform,&value,1);
    }
    return true;
}

static void reset(){
    owner=nullptr; saved=0; generation=0; retry=0;
    channel->matched=channel->applied=0;
    channel->mask=0;
    InterlockedExchange(&channel->ack,0);
}
static void invalidate(Runtime *rt){
    std::lock_guard lock(guard);
    sceneDepth.reset(rt);
    groups.reset(rt);
    if(rt==owner)reset();
}
static void destroyed(Runtime *rt){
    std::lock_guard lock(guard);
    sceneDepth.reset(rt);
    groups.reset(rt);
    if(rt==masterOwner)masterOwner=nullptr;
    if(rt==owner)reset();
}
static void presetChanged(Runtime *rt,const char *){invalidate(rt);}
static void present(Runtime *rt){
    std::unique_lock lock(guard);
    auto &c=*channel;
    if(!privateHost)sceneDepth.present(rt,c);
    if(!privateHost && c.openOverlay==1 && c.window && c.window==reinterpret_cast<UINT64>(rt->get_hwnd()) &&
       rt->get_device()->get_api()==reshade::api::device_api::d3d11 && InterlockedCompareExchange(&c.openOverlay,0,1)==1){
        // open_overlay can invoke other add-ons. Don't hold our FX lock across it.
        const bool fresh=GetTickCount64()-c.heartbeat<1500;
        lock.unlock();
        const bool opened=fresh && rt->open_overlay(true,reshade::api::input_source::mouse);
        lock.lock();
        if(channel!=&c)return;
        InterlockedCompareExchange(&c.openOverlay,opened?2:-1,0);
    }
    applyMaster(rt,c);
    if(owner && owner!=rt)return;
    const LONG seq=InterlockedCompareExchange(&c.seq,0,0);
    if(seq & 1)return;
    const auto now=GetTickCount64();
    const bool enabled=seq && c.tick && now-c.tick<1500 && c.count==std::size(settings);
    if(!enabled){
        if(owner){
            for(unsigned i=0;i<std::size(settings);++i)update(rt,i,0,true);
            reset();
        }
        return;
    }
    if(seq==generation && (retry==0 || now<retry))return;
    if(rt->get_device()->get_api()!=reshade::api::device_api::d3d11 ||
        (c.window && c.window!=reinterpret_cast<UINT64>(rt->get_hwnd())))return;
    float values[64];
    std::copy_n(c.values,std::size(settings),values);
    if(seq!=InterlockedCompareExchange(&c.seq,0,0))return;
    owner=rt;
    generation=seq;
    UINT64 mask=0;
    unsigned count=0;
    for(unsigned i=0;i<std::size(settings);++i){
        if(update(rt,i,values[i],false)){mask|=1ull<<i; ++count;}
    }
    c.mask=mask;
    c.matched=count;
    c.applied++;
    retry=count==std::size(settings)?0:now+1500;
    InterlockedExchange(&c.ack,seq);
}

extern "C" {
__declspec(dllexport) const char *NAME = "SodiumXIV Light Controls";
__declspec(dllexport) bool AddonInit(HMODULE self, HMODULE){
    if(!reshade::register_addon(self))return false;
    wchar_t name[80];
    swprintf_s(name,L"Local\\SodiumXIV.Light.%lu",GetCurrentProcessId());
    file=CreateFileMappingW(INVALID_HANDLE_VALUE,nullptr,PAGE_READWRITE,0,sizeof(Channel),name);
    if(file)channel=static_cast<Channel*>(MapViewOfFile(file,FILE_MAP_ALL_ACCESS,0,0,sizeof(Channel)));
    if(!channel){
        if(file)CloseHandle(file);
        reshade::unregister_addon(self);
        return false;
    }
    channel->version=layout;
    auto route=reinterpret_cast<const volatile LONG*>(GetProcAddress(GetModuleHandleW(L"dxgi.dll"),"SodiumLightRoute"));
    privateHost=route && *route==1 && GetModuleHandleW(L"SodiumLightApi.dll");
    channel->masterVersion=privateHost?1:0;
    channel->overlayVersion=privateHost?0:1;
    channel->openOverlay=0;
    channel->depthVersion=privateHost?0:1;
    channel->depthSeq=channel->depthStatus=0;
    channel->motionVersion=privateHost?0:1;
    channel->motionSource=0;
    channel->motionStatus=0;
    channel->reserved=0x31475846; // FXG1
    if(privateHost){
        InterlockedCompareExchange(&channel->master,2,0);
        reshade::register_event<reshade::addon_event::init_effect_runtime>(initialize);
    }
    channel->magic=0x584C5753;
    if(!privateHost){
        // Filter the active group before deciding whether it needs scene depth.
        reshade::register_event<reshade::addon_event::reshade_begin_effects>(beginGroup);
        reshade::register_event<reshade::addon_event::reshade_begin_effects>(beginDepth);
        reshade::register_event<reshade::addon_event::reshade_finish_effects>(finishDepth);
        reshade::register_event<reshade::addon_event::reshade_render_technique>(endTechnique);
        reshade::register_event<reshade::addon_event::reshade_finish_effects>(endGroup);
    }
    reshade::register_event<reshade::addon_event::reshade_present>(present);
    reshade::register_event<reshade::addon_event::destroy_effect_runtime>(destroyed);
    reshade::register_event<reshade::addon_event::reshade_reloaded_effects>(invalidate);
    reshade::register_event<reshade::addon_event::reshade_set_current_preset_path>(presetChanged);
    return true;
}
__declspec(dllexport) void AddonUninit(HMODULE self, HMODULE){
    reshade::unregister_addon(self);
    std::lock_guard lock(guard);
    sceneDepth=SceneDepth{};
    if(channel){reset();UnmapViewOfFile(channel);channel=nullptr;}
    if(file){CloseHandle(file);file=nullptr;}
}
}
