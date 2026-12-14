#include <windows.h>
#include <d3d12.h>
#include <dxgi1_6.h>
#include <cstdio>
#include <filesystem>
#include <wrl/client.h>
#include <sl.h>
using Microsoft::WRL::ComPtr;
#include "Runtime.h"

int wmain(int argc, wchar_t** argv) {
    if (argc < 2) {
        fwprintf(stderr, L"usage: ProbeSm86 <Streamline DLL directory> [--preload-system]\n");
        return 2;
    }
    if (argc > 2 && !wcscmp(argv[2], L"--preload-system")) {
        HMODULE systemVersion = LoadLibraryW(L"version.dll");
        wchar_t systemPath[MAX_PATH]{};
        if (systemVersion && GetModuleFileNameW(systemVersion, systemPath, MAX_PATH))
            fwprintf(stdout, L"Preloaded system module: %ls\n", systemPath);
    }
    ComPtr<IDXGIFactory1> factory;
    if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory)))) return 4;
    ComPtr<IDXGIAdapter1> adapter;
    for (UINT i = 0; SUCCEEDED(factory->EnumAdapters1(i, adapter.ReleaseAndGetAddressOf())); ++i) {
        DXGI_ADAPTER_DESC1 desc{};
        if (FAILED(adapter->GetDesc1(&desc)) || desc.VendorId != 0x10de) continue;
        std::filesystem::path path = std::filesystem::path(argv[1]) / L"sl.interposer.dll";
        sodium::Runtime host;
        int rc = host.open(path.c_str(), desc.AdapterLuid);
        fwprintf(stdout, L"Adapter %ls LUID=%08x:%08x, Sodium host admission %d\n",
                 desc.Description, desc.AdapterLuid.HighPart, desc.AdapterLuid.LowPart, rc);
        HMODULE nv = GetModuleHandleW(L"nvapi64.dll");
        auto qif = nv ? (void*(__cdecl*)(uint32_t))GetProcAddress(nv, "nvapi_QueryInterface") : nullptr;
        fwprintf(stdout, L"NVAPI hook: installed=%d qif=%p orig=%p getArch=%p hook=%p\n",
                 sodium::g_origNvQueryInterface ? 1 : 0, (void*)qif,
                 sodium::g_origNvQueryInterface, sodium::g_origNvGetArch,
                 (void*)&sodium::HookNvGetArch);
        if (qif) fwprintf(stdout, L"NVAPI qif(0xD8265D24)=%p\n", qif(0xD8265D24));
        wchar_t sm86Path[MAX_PATH]{};
        if (host.sm86Runtime && GetModuleFileNameW(host.sm86Runtime, sm86Path, MAX_PATH))
            fwprintf(stdout, L"sm86Runtime handle path: %ls\n", sm86Path);
        else
            fwprintf(stdout, L"sm86Runtime handle: null or no path\n");
        for (auto moduleName : {L"_nvngx.dll", L"nvngx_dlssg.dll", L"sm86_backend.dll", L"fg_kernels.dll", L"sl.dlss_g.dll", L"sl.common.dll", L"nvapi64.dll"}) {
            HMODULE loaded = GetModuleHandleW(moduleName);
            wchar_t loadedPath[MAX_PATH]{};
            if (loaded && GetModuleFileNameW(loaded, loadedPath, MAX_PATH))
                fwprintf(stdout, L"Module %ls: %ls\n", moduleName, loadedPath);
            else
                fwprintf(stdout, L"Module %ls: not loaded\n", moduleName);
        }
        return rc == 0 ? 0 : 8;
    }
    fputs("No NVIDIA adapter found\n", stderr);
    return 5;
}
