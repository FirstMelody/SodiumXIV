#pragma once
#include <sl.h>
#include <sl_dlss_g.h>
#include <sl_reflex.h>
#include <sl_pcl.h>
#include "Backend.h"
#include "NgxRuntime.h"
#include "Retirement.h"
#include <intrin.h>
#include <cwchar>
#include <cstdlib>
#include <atomic>
#include <memory>
#include <type_traits>

namespace sodium {
using LibraryRef=std::unique_ptr<std::remove_pointer_t<HMODULE>,decltype(&FreeLibrary)>;
// 0 = NVIDIA DLSS FG, 1 = CUDA XeSS-FG. Set by the plugin before the output
// session is opened; the environment switch remains for standalone probes.
inline std::atomic<int> g_dlssgEngine{0};
inline std::atomic<bool> modernAdapter{};
inline std::atomic<unsigned> g_flow{0x408}, g_activeFlow{0x408};
// The SM86 backend installs process-wide NGX/Streamline hooks and cannot be
// installed (or configured for another engine) a second time in one process.
// Keep its modules loaded for the lifetime of the game process.
inline HMODULE g_sm86Runtime{};
inline HMODULE g_sm86Backend{};
inline std::atomic<int> g_sm86InstalledEngine{-1};
// Streamline 2.x checks NvAPI_GPU_GetArchInfo during slInit and drops sl.dlss_g
// on Ampere/Turing. dlssg_for_sm86's proxy spoofs that query through an nvapi64
// export hook; install the same redirection directly.
inline void* g_origNvQueryInterface = nullptr;
inline void* g_origNvGetArch = nullptr;

inline bool NvArchCallerExcluded(const wchar_t* leaf) {
    // NVIDIA's own NGX runtime must still see the physical architecture: it
    // selects the SM86/CUDA kernel path from that value. Streamline's plugin
    // gate (sl.dlss_g/sl.common) sees the spoofed arch.
    return !_wcsicmp(leaf, L"_nvngx.dll") ||
           !_wcsicmp(leaf, L"nvngx_dlssg.dll") ||
           !_wcsicmp(leaf, L"nvapi64.dll") ||
           !_wcsicmp(leaf, L"nvapi.dll") ||
           !_wcsicmp(leaf, L"SodiumDlssg.dll") ||
           !_wcsicmp(leaf, L"sm86_backend.dll");
}

inline int __cdecl HookNvGetArch(void* gpu, void* info) {
    auto fn = reinterpret_cast<int(__cdecl*)(void*, void*)>(g_origNvGetArch);
    int rc = fn(gpu, info);
    if (rc != 0 || !info) return rc;
    auto* arch = reinterpret_cast<uint32_t*>(reinterpret_cast<uint8_t*>(info) + 4);
    uint32_t real = *arch;
    uint32_t spoof = real == 0x160 ? 0x1b0 : (real == 0x170 ? 0x190 : 0);
    if (!spoof) return rc;
    HMODULE caller = nullptr;
    void* ret = _ReturnAddress();
    if (GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
                               GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                           reinterpret_cast<LPCWSTR>(ret), &caller) && caller) {
        wchar_t path[MAX_PATH]{};
        DWORD n = GetModuleFileNameW(caller, path, MAX_PATH);
        if (n > 0) {
            const wchar_t* leaf = wcsrchr(path, L'\\');
            leaf = leaf ? leaf + 1 : path;
            if (NvArchCallerExcluded(leaf)) return rc;
        }
    }
    *arch = spoof;
    return rc;
}

inline void* __cdecl HookNvQueryInterface(uint32_t id) {
    if (id == 0xD8265D24u && g_origNvGetArch) {
        return reinterpret_cast<void*>(&HookNvGetArch);
    }
    auto fn = reinterpret_cast<void* (__cdecl*)(uint32_t)>(g_origNvQueryInterface);
    return fn ? fn(id) : nullptr;
}

inline bool InstallNvArchSpoof() {
    if (g_origNvQueryInterface) return true;
    // Keep a process reference only once setup succeeds. A failed probe
    // must release its own LoadLibrary reference on every early return.
    LibraryRef pending(LoadLibraryW(L"nvapi64.dll"), &FreeLibrary);
    HMODULE nv = pending.get();
    if (!nv) return false;
    auto qif = reinterpret_cast<void* (__cdecl*)(uint32_t)>(
        GetProcAddress(nv, "nvapi_QueryInterface"));
    if (!qif) return false;
    void* getArch = qif(0xD8265D24u);
    if (!getArch) return false;
    auto base = reinterpret_cast<uintptr_t>(nv);
    auto qifRva = static_cast<uint32_t>(
        reinterpret_cast<uintptr_t>(qif) - base);
    auto dos = reinterpret_cast<IMAGE_DOS_HEADER*>(nv);
    auto nt = reinterpret_cast<IMAGE_NT_HEADERS64*>(
        base + static_cast<uintptr_t>(dos->e_lfanew));
    auto dirRva = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_EXPORT].VirtualAddress;
    auto exp = reinterpret_cast<IMAGE_EXPORT_DIRECTORY*>(base + dirRva);
    auto funcs = reinterpret_cast<uint32_t*>(base + exp->AddressOfFunctions);
    uint32_t* slot = nullptr;
    for (DWORD i = 0; i < exp->NumberOfFunctions; ++i) {
        if (funcs[i] == qifRva) {
            slot = &funcs[i];
            break;
        }
    }
    if (!slot) return false;
    uint8_t* stub = nullptr;
    for (uintptr_t off = 0x100000; off < 0xFFFF0000ull; off += 0x100000) {
        stub = reinterpret_cast<uint8_t*>(VirtualAlloc(
            reinterpret_cast<void*>(base + off), 0x1000,
            MEM_RESERVE | MEM_COMMIT, PAGE_EXECUTE_READWRITE));
        if (stub) break;
    }
    if (!stub) return false;
    stub[0] = 0xFF;
    stub[1] = 0x25;
    *reinterpret_cast<uint32_t*>(stub + 2) = 0;
    *reinterpret_cast<uint64_t*>(stub + 6) =
        reinterpret_cast<uint64_t>(&HookNvQueryInterface);
    FlushInstructionCache(GetCurrentProcess(), stub, 14);
    DWORD oldProtect = 0;
    if (!VirtualProtect(slot, sizeof(*slot), PAGE_READWRITE, &oldProtect)) {
        VirtualFree(stub, 0, MEM_RELEASE);
        return false;
    }
    *slot = static_cast<uint32_t>(
        reinterpret_cast<uint8_t*>(stub) - reinterpret_cast<uint8_t*>(nv));
    VirtualProtect(slot, sizeof(*slot), oldProtect, &oldProtect);
    FlushInstructionCache(GetCurrentProcess(), slot, sizeof(*slot));
    g_origNvQueryInterface = reinterpret_cast<void*>(qif);
    g_origNvGetArch = getArch;
    pending.release();
    return true;
}

struct alignas(8) XefgConfig {
    uint32_t size=sizeof(XefgConfig), version=1;
    uint32_t enabled, flow, useHudless;
    uint32_t reserved[3]{};
    explicit XefgConfig(bool active):enabled(active),flow(g_flow.load()),useHudless(active?1u:2u){}
};
static_assert(sizeof(XefgConfig)==0x20 && offsetof(XefgConfig,useHudless)==0x10);

// The backend latches its engine during DlssgMod_Install and refuses further
// ConfigureXefg calls. Its internal setup routine is only invoked by Install
// when XeFG was configured first, so a later in-process switch has to update
// the configuration and run that setup routine itself.
inline bool Sm86ConfigureXefg(HMODULE backend, bool enabled) {
    if (!backend) return false;
    auto fn = reinterpret_cast<int(__stdcall*)(void*)>(
        GetProcAddress(backend, "DlssgMod_ConfigureXefg"));
    if (!fn) return false;
    auto base = reinterpret_cast<uint8_t*>(backend);
    auto guard = base + 0x296568;
    DWORD old = 0;
    if (!VirtualProtect(guard, 1, PAGE_READWRITE, &old)) return false;
    uint8_t saved = *guard;
    *guard = 0;
    XefgConfig cfg(enabled);
    int rc = fn(&cfg);
    *guard = saved;
    DWORD ignored = 0;
    VirtualProtect(guard, 1, old, &ignored);
    FlushInstructionCache(GetCurrentProcess(), guard, 1);
    return rc == 0;
}

inline bool Sm86SetupXefg(HMODULE backend) {
    if (!backend) return false;
    auto base = reinterpret_cast<uint8_t*>(backend);
    auto setup = reinterpret_cast<int(__fastcall*)(void*, void*, uint32_t, uint32_t)>(
        base + 0x11e2f0);
    void* ctx = *reinterpret_cast<void**>(base + 0x296550);
    uint32_t r8d = *reinterpret_cast<uint32_t*>(base + 0x296570);
    uint32_t r9d = *reinterpret_cast<uint32_t*>(base + 0x291320);
    return setup(ctx, base + 0x43ab0, r8d, r9d) != 0;
}

inline bool Sm86CurrentXefg(HMODULE backend) {
    if (!backend) return false;
    auto base = reinterpret_cast<uint8_t*>(backend);
    return (*(volatile uint8_t*)(base + 0x29c3e8) != 0) &&
           (*(volatile uint8_t*)(base + 0x292300) != 0);
}

struct Runtime {
    HMODULE module{};
    bool modelBound{};
    HMODULE sm86Runtime{};
    HMODULE sm86Backend{};
    PFun_slShutdown* shutdown{};
    Backend fg;
    std::wstring dir;
    bool initialized{};
    LUID adapterId{};
    int failure{};
    ComPtr<ID3D12Device> deviceOwner;
    ComPtr<ID3D12Device> boundDevice;
    ComPtr<IDXGIFactory2> proxy;
    unsigned sdkResult{};
    // A failed bind is terminal for this process. Publish the immutable
    // snapshot separately from worker-owned state for UI and hot reload.
    std::atomic<bool> bindFailed{};
    sl::DLSSGState stats{};
    // The proxy release joins DLSS-G background work. Keep the retained
    // viewport alive through that callback, including the last Present.
    std::atomic<unsigned> retirement{},retireResult{};
    int releaseOutput(ComPtr<IDXGISwapChain4>& chain,ID3D12CommandQueue* queue){
        auto fail=[&](unsigned code){retireResult=code;return failure=-3120;};
        retirement=1;
        ComPtr<ID3D12Fence> idle;
        if(!queue||!boundDevice)return fail(1);
        HRESULT hr=boundDevice->CreateFence(0,D3D12_FENCE_FLAG_NONE,IID_PPV_ARGS(&idle));
        if(FAILED(hr))return fail(hr);
        auto now=[](){return GetTickCount64();};
        auto deadline=now()+12000;
        const auto recoveryDeadline=now()+240000;
        auto delay=[](unsigned ms){Sleep(ms);};
        auto healthy=[&]{hr=boundDevice->GetDeviceRemovedReason();return SUCCEEDED(hr);};
        auto retireStep=[&](auto operation){
            auto result=retireUntil(operation,healthy,now,delay,deadline);
            if(result!=sl::Result::eWarnOutOfVRAM||!healthy())return result;
            retireResult=unsigned(result);
            ComPtr<IDXGIFactory4> factory;
            ComPtr<IDXGIAdapter3> adapter;
            if(proxy&&SUCCEEDED(proxy.As(&factory)))
                factory->EnumAdapterByLuid(adapterId,IID_PPV_ARGS(&adapter));
            auto tight=[&]{
                DXGI_QUERY_VIDEO_MEMORY_INFO info{};
                if(!adapter||FAILED(adapter->QueryVideoMemoryInfo(0,DXGI_MEMORY_SEGMENT_GROUP_LOCAL,&info))||!info.Budget)
                    return false;
                return info.CurrentUsage+(320ull<<20)>info.Budget;
            };
            result=recoverBudget(operation,tight,healthy,now,delay,recoveryDeadline);
            if(result==sl::Result::eOk){
                retireResult=0;
                deadline=now()+12000;
            }
            return result;
        };
        auto drain=[&](UINT64 value){
            hr=queue->Signal(idle.Get(),value);
            if(FAILED(hr))return false;
            auto complete=[&]{return idle->GetCompletedValue()>=value;};
            if(waitForRetirement(complete,healthy,now,delay,deadline))return true;
            if(SUCCEEDED(hr))hr=HRESULT_FROM_WIN32(ERROR_TIMEOUT);
            return false;
        };
        if(!drain(1))return fail(hr);
        retirement=2;
        auto result=retireStep([&]{return fg.stop();});
        if(result!=sl::Result::eOk)return fail(unsigned(result));
        if(!drain(2))return fail(hr);
        retirement=3;
        chain.Reset();
        if(!drain(3))return fail(hr);
        retirement=4;
        if(fg.hasResources()){
            auto release=(PFun_slFreeResources*)GetProcAddress(module,"slFreeResources");
            if(!release)return fail(ERROR_PROC_NOT_FOUND);
            result=retireStep([&]{return release(sl::kFeatureDLSS_G,sl::ViewportHandle{0});});
            if(result!=sl::Result::eOk)return fail(unsigned(result));
            if(!drain(4))return fail(hr);
            fg.released();
        }
        stats=sl::DLSSGState{};
        retirement=5;
        return 0;
    }
    ~Runtime(){
        proxy.Reset();
        boundDevice.Reset();
        if(initialized) shutdown();
        if(module) FreeLibrary(module);
        // sm86Runtime/sm86Backend are intentionally process-global and are
        // never unloaded: their hooks remain active in the NGX runtime.
    }
    int open(const wchar_t* path, LUID luid){
        if(failure)return failure;
        if(initialized && (memcmp(&adapterId,&luid,sizeof(luid)) ||
            _wcsicmp((dir+L"\\sl.interposer.dll").c_str(),path)))return -3118;
        dir=path;
        auto pos=dir.find_last_of(L"\\/");
        if(pos==dir.npos)return -3102;
        dir.resize(pos);
        auto ownLoaded=[&](const wchar_t* name){
            HMODULE loaded=GetModuleHandleW(name);
            if(!loaded)return true;
            wchar_t loadedPath[MAX_PATH]{};
            if(!GetModuleFileNameW(loaded,loadedPath,MAX_PATH))return false;
            std::wstring expected=dir+L"\\"+name;
            return _wcsicmp(loadedPath,expected.c_str())==0;
        };
        if(!ownLoaded(L"sl.interposer.dll") || !ownLoaded(L"sl.common.dll"))return -3101;
        const wchar_t* xefgEnv=_wgetenv(L"SODIUM_XEFG");
        bool xefgRequested=g_dlssgEngine.load(std::memory_order_relaxed)!=0 ||
            (xefgEnv && xefgEnv[0]==L'1');
        const auto backendDir=dir+L"\\sm86\\dlssg_sm86\\backend";
        const auto backendPath=backendDir+L"\\sm86_backend.dll";
        const bool sharedBackend=GetFileAttributesW(backendPath.c_str())!=INVALID_FILE_ATTRIBUTES;
        // Streamline retains the first backend's frame limit across output sessions.
        bool nativeBackend=false;
        if(!sharedBackend&&!modernAdapter.load()&&!xefgRequested&&GetFileAttributesW((dir+L"\\sm86\\dlssg_sm86\\kernels\\fg_kernels.dll").c_str())!=INVALID_FILE_ATTRIBUTES){
            auto nativePath=dir+L"\\SodiumDlssg.dll";
            if(GetFileAttributesW(nativePath.c_str())!=INVALID_FILE_ATTRIBUTES){
                HMODULE mod=GetModuleHandleW(L"SodiumDlssg.dll");
                LibraryRef pending(nullptr,&FreeLibrary);
                if(!mod){
                    pending.reset(LoadLibraryExW(nativePath.c_str(),nullptr,LOAD_WITH_ALTERED_SEARCH_PATH));
                    mod=pending.get();
                }
                auto install=mod?reinterpret_cast<int(__cdecl*)(const wchar_t*)>(
                    GetProcAddress(mod,"SodiumDlssg_Install")):nullptr;
                if(!install)return -3112;
                if(!modernAdapter.load()&&!InstallNvArchSpoof())return -3115;
                auto pack=dir+L"\\sm86\\dlssg_sm86\\kernels\\fg_kernels.dll";
                // Once called, even a partially initialized provider can
                // own callbacks. Never free a borrowed or published module.
                pending.release();
                if(install(pack.c_str())!=0)return -3112;
                // Streamline's sl.dlss_g plugin resolves the NGX runtime from
                // the directory we preloaded here, exactly like the upstream
                // backend path below.
                if(!g_sm86Runtime)g_sm86Runtime=LoadLibraryExW(
                    (dir+L"\\nvngx_dlssg.dll").c_str(),nullptr,LOAD_WITH_ALTERED_SEARCH_PATH);
                if(!g_sm86Runtime)return -3112;
                // A previous XeFG session in this process installed the upstream
                // backend. Clear its XeFG state so evaluation returns to NGX and
                // our native DLSS-G kernel substitution is used again.
                if(HMODULE loadedBackend=GetModuleHandleW(L"sm86_backend.dll");
                   loadedBackend && Sm86CurrentXefg(loadedBackend)){
                    if(!Sm86ConfigureXefg(loadedBackend,false))return -3116;
                    g_sm86InstalledEngine.store(0,std::memory_order_release);
                }
                nativeBackend=true;
            }
        }
        if(nativeBackend)goto sm86Ready;
        // Install the SM86 DLSS-G backend directly (without the LoadLibrary
        // proxy). The caller places the SM86 runtime at nvngx_dlssg.dll in the
        // DLSSG directory, so Streamline's normal lookup loads that runtime.
        {
            auto runtimePath=dir+L"\\nvngx_dlssg.dll";
            if(sharedBackend){
                int installedEngine=g_sm86InstalledEngine.load(std::memory_order_acquire);
                if(installedEngine<0){
                    // The plugin assembly/native bridge can be hot-reloaded while
                    // the process-wide backend hooks stay alive. Recover that
                    // state instead of trying to install a second time.
                    HMODULE loadedBackend=GetModuleHandleW(L"sm86_backend.dll");
                    HMODULE loadedRuntime=GetModuleHandleW(L"nvngx_dlssg.dll");
                    wchar_t loadedBackendPath[MAX_PATH]{};
                    wchar_t loadedRuntimePath[MAX_PATH]{};
                    if(loadedBackend&&!loadedRuntime)return -3118;
                    if(loadedBackend && loadedRuntime &&
                       GetModuleFileNameW(loadedBackend,loadedBackendPath,MAX_PATH) &&
                       GetModuleFileNameW(loadedRuntime,loadedRuntimePath,MAX_PATH) &&
                       _wcsicmp(loadedBackendPath,backendPath.c_str())==0 &&
                       _wcsicmp(loadedRuntimePath,runtimePath.c_str())==0){
                        // DlssgMod_ConfigureXefg sets this byte after accepting
                        // the XeFG configuration (backend version is hash-pinned).
                        int detected=Sm86CurrentXefg(loadedBackend)?1:0;
                        g_sm86Runtime=loadedRuntime;
                        g_sm86Backend=loadedBackend;
                        g_sm86InstalledEngine.store(detected,std::memory_order_release);
                        installedEngine=detected;
                    }
                }
                if(installedEngine>=0){
                    if((installedEngine==1)!=xefgRequested || (xefgRequested&&g_activeFlow.load()!=g_flow.load())){
                        if(xefgRequested){
                            auto kernelPath=dir+L"\\sm86\\dlssg_sm86\\xefg\\xefg_kernels.dll";
                            if(GetFileAttributesW(kernelPath.c_str())==INVALID_FILE_ATTRIBUTES)return -3116;
                            if(!Sm86ConfigureXefg(g_sm86Backend,true))return -3116;
                            if(!Sm86SetupXefg(g_sm86Backend))return -3116;
                            g_sm86InstalledEngine.store(1,std::memory_order_release);
                        }else{
                            if(!Sm86ConfigureXefg(g_sm86Backend,false))return -3116;
                            g_sm86InstalledEngine.store(0,std::memory_order_release);
                        }
                        installedEngine=xefgRequested?1:0;
                    }
                    sm86Runtime=g_sm86Runtime;
                    sm86Backend=g_sm86Backend;
                    goto sm86Ready;
                }
                if(!modernAdapter.load()&&!InstallNvArchSpoof())return -3115;
                // NGX can prefer the NVIDIA model store over the plugin DLL.
                // Resolve it before installing the process-wide XeFG backend.
                LibraryRef core(nullptr,FreeLibrary),selected(nullptr,FreeLibrary);
                if(modernAdapter.load()&&xefgRequested){
                    if(int r=discovery::resolve(dir,luid,core,selected))return r;
                }
                modelBound=bool(selected);
                g_sm86Runtime=selected?selected.release():LoadLibraryExW(runtimePath.c_str(),nullptr,LOAD_WITH_ALTERED_SEARCH_PATH);
                if(!g_sm86Runtime)return -3112;
                SetDllDirectoryW(backendDir.c_str());
                g_sm86Backend=LoadLibraryExW(backendPath.c_str(),nullptr,LOAD_WITH_ALTERED_SEARCH_PATH);
                SetDllDirectoryW(nullptr);
                if(!g_sm86Backend)return -3112;
                auto getInfo=(int(__stdcall*)(void*))GetProcAddress(g_sm86Backend,"DlssgMod_GetInfo");
                auto install=(int(__stdcall*)(void*))GetProcAddress(g_sm86Backend,"DlssgMod_Install");
                auto configureXefg=(int(__stdcall*)(void*))GetProcAddress(g_sm86Backend,"DlssgMod_ConfigureXefg");
                if(!getInfo||!install)return -3112;
                if(xefgRequested){
                    if(!configureXefg)return -3116;
                    XefgConfig cfg(true);
                    if(configureXefg(&cfg)!=0)return -3116;
                }
                alignas(8) unsigned char info[0x48]{};
                *(uint32_t*)(info+0)=0x48;
                *(uint32_t*)(info+4)=1;
                if(getInfo(info)!=0)return -3113;
                alignas(8) unsigned char inst[0x50]{};
                *(uint32_t*)(inst+0)=0x50;
                *(uint32_t*)(inst+4)=1;
                *(HMODULE*)(inst+8)=g_sm86Runtime;
                *(uint32_t*)(inst+0x10)=0xD;
                // ModOptions defaults from the release proxy.
                *(uint32_t*)(inst+0x20)=0x2c;
                *(uint32_t*)(inst+0x24)=1;
                *(uint32_t*)(inst+0x28)=3;
                *(uint32_t*)(inst+0x2c)=2;
                *(uint64_t*)(inst+0x30)=1;
                *(uint64_t*)(inst+0x38)=0x78;
                *(uint32_t*)(inst+0x40)=8;
                *(uint32_t*)(inst+0x44)=8;
                *(uint32_t*)(inst+0x48)=3;
                // Backend callbacks and their NGX target share process lifetime.
                core.release();
                if(install(inst)!=0)return -3113;
                memset(info,0,sizeof(info));
                *(uint32_t*)(info+0)=0x48;
                *(uint32_t*)(info+4)=1;
                if(getInfo(info)!=0 || *(uint32_t*)(info+0x28)==0)return -3114;
                g_sm86InstalledEngine.store(xefgRequested?1:0,std::memory_order_release);
                sm86Runtime=g_sm86Runtime;
                sm86Backend=g_sm86Backend;
            }else if(xefgRequested){
                return -3116;
            }
        }
    sm86Ready:
        if(xefgRequested)g_activeFlow.store(g_flow.load());
        if(initialized)return 0;
        adapterId=luid;
        failure=-3102;
        module=LoadLibraryExW(path,nullptr,LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);
        if(!module)return -3102;
        auto init=(PFun_slInit*)GetProcAddress(module,"slInit");
        shutdown=(PFun_slShutdown*)GetProcAddress(module,"slShutdown");
        auto supported=(PFun_slIsFeatureSupported*)GetProcAddress(module,"slIsFeatureSupported");
        if(!init||!shutdown||!supported)return -3102;
        sl::Preferences prefs{};
        const wchar_t* paths[]{dir.c_str()};
        const sl::Feature features[]{sl::kFeatureDLSS_G,sl::kFeatureReflex,sl::kFeaturePCL};
        prefs.pathsToPlugins = paths;
        prefs.numPathsToPlugins = 1;
        prefs.featuresToLoad = features;
        prefs.numFeaturesToLoad = std::size(features);
        using F = sl::PreferenceFlags;
        prefs.flags = F::eUseManualHooking | F::eUseDXGIFactoryProxy |
            F::eUseFrameBasedResourceTagging | F::eDisableCLStateTracking;
        prefs.engine = sl::EngineType::eCustom;
        prefs.engineVersion = discovery::engine;
        prefs.projectId = discovery::project;
        prefs.renderAPI = sl::RenderAPI::eD3D12;
        auto result=init(prefs,sl::kSDKVersion);
        if(result!=sl::Result::eOk){sdkResult=unsigned(result);return failure=-3103;}
        initialized=true;
        sl::AdapterInfo info{};
        info.deviceLUID=(uint8_t*)&luid;
        info.deviceLUIDSizeInBytes=sizeof(luid);
        auto fgSupport=supported(sl::kFeatureDLSS_G,info);
        if(fgSupport!=sl::Result::eOk){sdkResult=unsigned(fgSupport);return failure=-3104;}
        auto reflexSupport=supported(sl::kFeatureReflex,info);
        if(reflexSupport!=sl::Result::eOk){sdkResult=unsigned(reflexSupport);return failure=-3105;}
        failure=0;
        return 0;
    }
    int bind(ID3D12Device* device,IDXGIFactory4* factory){
        if(failure)return failure;
        if(boundDevice&&boundDevice.Get()!=device)return -3118;
        if(!boundDevice){
            failure=-3106;
            HRESULT hr=factory->QueryInterface(IID_PPV_ARGS(&proxy));
            if(FAILED(hr)){
                fg.binding.begin();
                fg.binding.fail(BindFailure::Factory,UINT(hr));
                sdkResult=UINT(hr);
            }else sdkResult=UINT(fg.bind(module,device,proxy));
            if(sdkResult){
                bindFailed.store(true,std::memory_order_release);
                return failure;
            }
            boundDevice=device;
            failure=0;
        }
        return 0;
    }
    int create(ID3D12Device* device, ID3D12CommandQueue* queue, IDXGIFactory4* factory,
               HWND hwnd, UINT w, UINT h, ComPtr<IDXGISwapChain4>& chain, LONG* admission=nullptr,
               DXGI_FORMAT format=DXGI_FORMAT_R8G8B8A8_UNORM){
        if(int rc=bind(device,factory))return rc;
        // Once committed, the window and chain must retire together.
        if(admission&&InterlockedCompareExchange(admission,1,0)!=0)return -3119;
        retirement=0;retireResult=0;
        stats=sl::DLSSGState{};
        DXGI_SWAP_CHAIN_DESC1 desc{};
        desc.Width=w;desc.Height=h;desc.Format=format;
        desc.BufferCount=3;desc.SampleDesc.Count=1;
        desc.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;
        desc.SwapEffect=DXGI_SWAP_EFFECT_FLIP_DISCARD;
        desc.Flags=DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING;
        ComPtr<IDXGISwapChain1> sc;
        if(FAILED(proxy->CreateSwapChainForHwnd(queue,hwnd,&desc,nullptr,nullptr,&sc)) ||
           FAILED(sc.As(&chain)))return -3107;
        return 0;
    }
};
}
