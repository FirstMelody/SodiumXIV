#pragma once
#include <psapi.h>
#include <algorithm>
#include <string>
#include <vector>
#include <memory>
#define NVSDK_NGX_HEADER_ONLY
#include "../obj/ngx-headers/nvsdk_ngx_loader.h"
#undef NVSDK_NGX_HEADER_ONLY
#pragma comment(lib,"advapi32.lib")
#pragma comment(lib,"dxgi.lib")

namespace sodium::discovery {
using Module=std::unique_ptr<std::remove_pointer_t<HMODULE>,decltype(&FreeLibrary)>;
inline constexpr char project[]="48e01768-e44b-4194-978f-4ff90ab124ef";
inline constexpr char engine[]="SodiumXIV-dev";

// The .bin selected by NGX may have the same version as our DLL but be
// a separate image. Never give a different build to the pinned backend.
inline bool sameFileContents(const wchar_t* left,const wchar_t* right){
    auto open=[](const wchar_t* path){
        return std::unique_ptr<void,decltype(&CloseHandle)>(
            CreateFileW(path,GENERIC_READ,FILE_SHARE_READ,nullptr,OPEN_EXISTING,FILE_ATTRIBUTE_NORMAL,nullptr),CloseHandle);
    };
    auto a=open(left),b=open(right);
    if(a.get()==INVALID_HANDLE_VALUE||b.get()==INVALID_HANDLE_VALUE){
        if(a.get()==INVALID_HANDLE_VALUE)a.release();
        if(b.get()==INVALID_HANDLE_VALUE)b.release();
        return false;
    }
    std::vector<char> x(65536),y(x.size());
    for(;;){
        DWORD n{},m{};
        if(!ReadFile(a.get(),x.data(),DWORD(x.size()),&n,nullptr)||
           !ReadFile(b.get(),y.data(),DWORD(y.size()),&m,nullptr)||n!=m||memcmp(x.data(),y.data(),n))return false;
        if(!n)return true;
    }
}
inline bool modelPath(const wchar_t* path){
    auto n=wcslen(path);
    if(n<5||_wcsicmp(path+n-4,L".bin"))return false;
    std::wstring lower(path,n);
    for(auto& c:lower)if(c>=L'A'&&c<=L'Z')c+=L'a'-L'A';
    auto pos=lower.find(L"\\ngx\\models\\dlssg\\versions\\");
    return pos!=std::wstring::npos&&lower.find(L"\\files\\",pos)!=std::wstring::npos;
}
inline bool modules(std::vector<HMODULE>& list){
    DWORD bytes{};
    list.resize(1024);
    for(int i=0;i<3;i++){
        if(!K32EnumProcessModules(GetCurrentProcess(),list.data(),DWORD(list.size()*sizeof(HMODULE)),&bytes))return false;
        bool fits=bytes<=list.size()*sizeof(HMODULE);
        list.resize(bytes/sizeof(HMODULE));
        if(fits)return true;
    }
    return false;
}
// Select only a unique model loaded during discovery. Ignore overlays,
// unrelated SR models and stale copies from other components.
inline int selectModel(const std::vector<HMODULE>& before,const std::vector<HMODULE>& after,
                       const std::wstring& local,Module& selected){
    bool localNew=false,priorModel=false;
    std::vector<wchar_t> buf(32768);
    for(auto h:after){
        DWORD len=GetModuleFileNameW(h,buf.data(),DWORD(buf.size()));
        if(!len||len>=buf.size())continue;
        bool bundled=!_wcsicmp(buf.data(),local.c_str());
        if(!bundled&&!modelPath(buf.data()))continue;
        if(std::find(before.begin(),before.end(),h)!=before.end()){
            if(!bundled)priorModel=true;
            continue;
        }
        if(bundled){localNew=true;continue;}
        HMODULE pinned{};
        if(!GetModuleHandleExW(0,buf.data(),&pinned))return -3123;
        Module candidate(pinned,FreeLibrary);
        if(h!=pinned||selected||!sameFileContents(buf.data(),local.c_str()))return -3123;
        selected=std::move(candidate);
    }
    // Never install into another component's pre-existing image.
    if(!selected&&!localNew&&priorModel)return -3123;
    return selected&&localNew?-3123:0;
}
inline int resolve(const std::wstring& dir,LUID luid,Module& coreOwner,Module& selected){
    ComPtr<IDXGIFactory4> factory;
    ComPtr<IDXGIAdapter> adapter;
    if(FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory)))||
       FAILED(factory->EnumAdapterByLuid(luid,IID_PPV_ARGS(&adapter))))return 0;
    coreOwner.reset(NGXLoadCoreLibrary(luid));
    auto core=coreOwner.get();
    if(!core)return 0;
    NVSDK_NGX_FeatureCommonInfo common{};
    const wchar_t* folder=dir.c_str();
    common.PathListInfo.Path=&folder;
    common.PathListInfo.Length=1;
    NVSDK_NGX_FeatureDiscoveryInfo info{};
    info.FeatureID=NVSDK_NGX_Feature_FrameGeneration;
    info.SDKVersion=NVSDK_NGX_Version_API;
    info.ApplicationDataPath=folder;
    info.Identifier.IdentifierType=NVSDK_NGX_Application_Identifier_Type_Project_Id;
    info.Identifier.v.ProjectDesc.EngineType=NVSDK_NGX_ENGINE_TYPE_CUSTOM;
    info.Identifier.v.ProjectDesc.EngineVersion=engine;
    info.Identifier.v.ProjectDesc.ProjectId=project;
    info.FeatureInfo=&common;
    NVSDK_NGX_FeatureRequirement req{};
    using Query=NVSDK_NGX_Result(*)(IDXGIAdapter*,const NVSDK_NGX_FeatureDiscoveryInfo*,NVSDK_NGX_FeatureRequirement*);
    auto query=reinterpret_cast<Query>(GetProcAddress(core,"NVSDK_NGX_D3D12_GetFeatureRequirements"));
    std::vector<HMODULE> before,after;
    if(!query||!modules(before))return 0;
    auto rc=query(adapter.Get(),&info,&req);
    if(!modules(after))return -3123;
    int result=selectModel(before,after,dir+L"\\nvngx_dlssg.dll",selected);
    return selected&&rc!=NVSDK_NGX_Result_Success?-3123:result;
}
}
