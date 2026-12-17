// Compile twice, as a fixture DLL (/DRELAY_FIXTURE) and as the fake ReShade
// host. Run with the fixture path. Tests only private DLLs in this process.
#include <windows.h>
#include <cassert>
#include <cstdio>
#include <atomic>
#include <thread>

#ifdef RELAY_FIXTURE
#include <d3d11.h>
#include <wrl/client.h>
using Microsoft::WRL::ComPtr;
const char* NAME="SodiumXIV";
#include "ReShadeLayers.h"
extern "C" __declspec(dllexport) auto bindRelay(HMODULE host,const layers::RelayV1* relay) {
    if(relay)layers::relay=relay;
    layers::drawHook=[](void* ctx,int,UINT,UINT,UINT,INT,UINT){
        if(ctx)reinterpret_cast<void(*)()>(ctx)();
        return true;
    };
    layers::attached=layers::attach(host);
    assert(layers::attached);
    return layers::relay;
}
extern "C" __declspec(dllexport) void unbindRelay(){layers::detach();}
#else
static HMODULE owner{};
static void* events[80]{};
static std::atomic<bool> entered{},resume{};
static void hold(){entered=true;while(!resume)Sleep(1);}
#define EXPORT extern "C" __declspec(dllexport)
EXPORT bool ReShadeRegisterAddon(HMODULE m,UINT){
    if(!owner)owner=m;
    return m==owner;
}
EXPORT void ReShadeUnregisterAddon(HMODULE m){assert(m==owner);}
EXPORT void ReShadeRegisterEvent(UINT i,void* f){assert(!events[i]);events[i]=f;}
EXPORT void ReShadeUnregisterEvent(UINT i,void* f){assert(events[i]==f);events[i]=nullptr;}
int wmain(int argc,wchar_t** argv){
    assert(argc==2);
    const void* relay=nullptr;
    for(int i=0;i<18;i++){
        wchar_t file[64];swprintf_s(file,L"relay-test-%u-%d.dll",GetCurrentProcessId(),i);
        if(i)assert(CopyFileW(argv[1],file,TRUE));
        auto m=LoadLibraryW(i?file:argv[1]);assert(m);
        auto bind=reinterpret_cast<const void*(*)(HMODULE,const void*)>(GetProcAddress(m,"bindRelay"));
        auto unbind=reinterpret_cast<void(*)()>(GetProcAddress(m,"unbindRelay"));
        assert(bind&&unbind);
        relay=bind(GetModuleHandleW(nullptr),relay);
        assert(relay);
        auto draw=reinterpret_cast<bool(*)(void*,UINT,UINT,UINT,UINT)>(events[52]);
        assert(draw && draw(nullptr,0,0,0,0));
        std::thread inFlight;
        if(i==1){
            inFlight=std::thread([draw]{assert(draw(reinterpret_cast<void*>(hold),0,0,0,0));});
            while(!entered)Sleep(1);
        }
        unbind();
        for(void* event:events)assert(!event);
        assert(FreeLibrary(m));
        assert(!draw(nullptr,0,0,0,0));
        if(i==1){
            assert(GetModuleHandleW(file));
            resume=true;inFlight.join();
        }else if(i>1)assert(!GetModuleHandleW(file)&&DeleteFileW(file));
        if(i==2){
            wchar_t old[64];swprintf_s(old,L"relay-test-%u-1.dll",GetCurrentProcessId());
            assert(!GetModuleHandleW(old)&&DeleteFileW(old));
        }
    }
    puts("PASS one resident callback relay across 18 modules, including concurrent detach");
}
#endif
