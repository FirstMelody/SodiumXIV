#include <windows.h>
#include <dxgi1_6.h>
#include <wrl/client.h>
#include <filesystem>
#include <cstdio>
using Microsoft::WRL::ComPtr;
#include "NgxRuntime.h"

// Use copies of our host DLL, no NVIDIA GPU or driver required.
int wmain(int argc,wchar_t** argv){
    if(argc!=2)return 1;
    namespace fs=std::filesystem;
    using namespace sodium::discovery;
    auto source=fs::absolute(argv[1]);
    auto fixture=fs::temp_directory_path()/(L"sodium-ngx-"+std::to_wstring(GetCurrentProcessId()));
    if(!fs::create_directory(fixture))return 2;
    struct Cleanup { fs::path root; ~Cleanup(){std::error_code ec;fs::remove_all(root,ec);} } cleanup{fixture};
    auto load=[&](const wchar_t* feature,int id){
        auto path=fixture/L"NGX"/L"models"/feature/L"versions"/std::to_wstring(id)/L"files"/L"160_E658700.bin";
        fs::create_directories(path.parent_path());
        fs::copy_file(source,path);
        return Module(LoadLibraryW(path.c_str()),FreeLibrary);
    };
    std::vector<HMODULE> before,after;
    Module selected(nullptr,FreeLibrary);
    if(!modules(before))return 3;
    auto sr=load(L"dlss",1);
    if(!sr||!modules(after)||selectModel(before,after,source.wstring(),selected)||selected)return 4;
    auto fg=load(L"dlssg",1);
    if(!fg||fg==sr||!modules(after)||selectModel(before,after,source.wstring(),selected)||selected!=fg)return 5;
    auto original=fg.release();
    FreeLibrary(original);
    wchar_t check[MAX_PATH]{};
    if(!GetModuleFileNameW(selected.get(),check,MAX_PATH)||!modelPath(check))return 6;
    Module rejected(nullptr,FreeLibrary);
    if(selectModel(before,after,L"not-the-verified-runtime",rejected)!=-3123)return 7;
    if(selectModel(after,after,source.wstring(),rejected)!=-3123)return 8;
    auto another=load(L"dlssg",2);
    if(!another||!modules(after)||selectModel(before,after,source.wstring(),rejected)!=-3123)return 9;
    puts("PASS NGX DLSS-G model binding, SR exclusion, retained module, mismatch, stale and ambiguous images");
    return 0;
}
