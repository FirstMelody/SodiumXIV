#include <windows.h>
#include <thread>
#include <d3d12.h>
#include <dxgi1_6.h>
#include <DirectXMath.h>
#include <cstdio>
#include <cwchar>
#include <filesystem>
#include <wrl/client.h>
#include <sl.h>
#include <sl_helpers.h>
#include <sl_dlss_g.h>
#include <sl_reflex.h>
#include <sl_pcl.h>
using Microsoft::WRL::ComPtr;
#include "Runtime.h"

static ComPtr<ID3D12Resource> MakeTexture(ID3D12Device* device, DXGI_FORMAT format,
                                          UINT width, UINT height) {
    D3D12_HEAP_PROPERTIES heap{};
    heap.Type = D3D12_HEAP_TYPE_DEFAULT;
    D3D12_RESOURCE_DESC desc{};
    desc.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
    desc.Width = width;
    desc.Height = height;
    desc.DepthOrArraySize = 1;
    desc.MipLevels = 1;
    desc.Format = format;
    desc.SampleDesc.Count = 1;
    desc.Layout = D3D12_TEXTURE_LAYOUT_UNKNOWN;
    ComPtr<ID3D12Resource> resource;
    HRESULT hr = device->CreateCommittedResource(&heap, D3D12_HEAP_FLAG_NONE, &desc,
                                                  D3D12_RESOURCE_STATE_COMMON, nullptr,
                                                  IID_PPV_ARGS(&resource));
    return SUCCEEDED(hr) ? resource : nullptr;
}

static LRESULT CALLBACK WindowProc(HWND window, UINT message, WPARAM wp, LPARAM lp) {
    return DefWindowProcW(window, message, wp, lp);
}

static LONG CALLBACK VectoredHandler(PEXCEPTION_POINTERS info) {
    auto rec = info->ExceptionRecord;
    HMODULE mod = nullptr;
    wchar_t name[MAX_PATH]{};
    if (GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
                               GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                           reinterpret_cast<LPCWSTR>(rec->ExceptionAddress), &mod) &&
        mod)
        GetModuleFileNameW(mod, name, MAX_PATH);
    fwprintf(stderr, L"[veh] code=0x%08x addr=%p module=%ls+0x%llx\n",
             (unsigned)rec->ExceptionCode, rec->ExceptionAddress, name,
             (unsigned long long)(reinterpret_cast<uintptr_t>(rec->ExceptionAddress) -
                                  reinterpret_cast<uintptr_t>(mod)));
    return EXCEPTION_CONTINUE_SEARCH;
}

static void ForceForeground(HWND window) {
    HWND foreground = GetForegroundWindow();
    DWORD foregroundThread = foreground ? GetWindowThreadProcessId(foreground, nullptr) : 0;
    DWORD currentThread = GetCurrentThreadId();
    if (foregroundThread && foregroundThread != currentThread)
        AttachThreadInput(currentThread, foregroundThread, TRUE);
    ShowWindow(window, SW_RESTORE);
    BringWindowToTop(window);
    SetForegroundWindow(window);
    SetFocus(window);
    if (foregroundThread && foregroundThread != currentThread)
        AttachThreadInput(currentThread, foregroundThread, FALSE);
}

int wmain(int argc, wchar_t** argv) {
    if (argc < 2) {
        fwprintf(stderr, L"usage: ProbeSm86Frame <Streamline DLL directory> [frames] [--repeat|--stress|--resume|--mfg-switch|--cuda-first]\n");
        return 2;
    }
    setvbuf(stdout,nullptr,_IONBF,0);
    AddVectoredExceptionHandler(1, VectoredHandler);
    int frames = argc > 2 ? _wtoi(argv[2]) : 30;
    if (frames < 1) frames = 30;

    ComPtr<IDXGIFactory4> factory;
    if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory)))) return 4;
    ComPtr<IDXGIAdapter1> adapter;
    for (UINT i = 0; SUCCEEDED(factory->EnumAdapters1(i, adapter.ReleaseAndGetAddressOf())); ++i) {
        DXGI_ADAPTER_DESC1 desc{};
        if (FAILED(adapter->GetDesc1(&desc)) || desc.VendorId != 0x10de) continue;
        std::filesystem::path path = std::filesystem::path(argv[1]) / L"sl.interposer.dll";
        sodium::Runtime host;
        bool stress=argc>3 && !wcscmp(argv[3],L"--stress");
        bool resume=argc>3 && !wcscmp(argv[3],L"--resume");
        const bool cudaFirst=argc>3 && !wcscmp(argv[3],L"--cuda-first");
        const bool switching=cudaFirst||(argc>3 && !wcscmp(argv[3],L"--mfg-switch"));
        if(switching&&(frames<24||_wgetenv(L"SODIUM_XEFG")))return 2;
        bool repeat=switching||resume||stress||(argc>3 && !wcscmp(argv[3],L"--repeat"));
        for(int pass=0;pass<(stress?12:repeat?6:1);++pass){
        auto session=[&]()->int{
        if(repeat)sodium::g_dlssgEngine=resume?0:(pass+int(cudaFirst))%2;
        auto began=GetTickCount64();
        int rc = host.open(path.c_str(), desc.AdapterLuid);
        fwprintf(stdout, L"Adapter %ls LUID=%08x:%08x, Sodium host admission %d\n",
                 desc.Description, desc.AdapterLuid.HighPart, desc.AdapterLuid.LowPart, rc);
        if (rc != 0) return 8;

        ComPtr<ID3D12Device> device=host.boundDevice;
        if (!device&&FAILED(D3D12CreateDevice(adapter.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&device)))) return 9;
        D3D12_COMMAND_QUEUE_DESC queueDesc{};
        queueDesc.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
        ComPtr<ID3D12CommandQueue> queue;
        if (FAILED(device->CreateCommandQueue(&queueDesc, IID_PPV_ARGS(&queue)))) return 10;

        WNDCLASSW windowClass{};
        windowClass.lpfnWndProc = WindowProc;
        windowClass.hInstance = GetModuleHandleW(nullptr);
        windowClass.lpszClassName = L"SodiumSm86Probe";
        RegisterClassW(&windowClass);
        const bool large=resume||(stress&&(pass%4>=2));
        const UINT width=large?3840:1280,height=resume?2160:large?2036:720;
        HWND window = CreateWindowExW(0, windowClass.lpszClassName, L"Sodium SM86 DLSSG probe",
                                      WS_OVERLAPPEDWINDOW, 100, 100, resume?480:width, resume?270:height,
                                      nullptr, nullptr, windowClass.hInstance, nullptr);
        if (!window) return 11;
        if(!repeat||switching)ShowWindow(window, SW_SHOW);
        UpdateWindow(window);
        if(!repeat)ForceForeground(window);

        ComPtr<IDXGISwapChain4> chain;
        if (int createRc = host.create(device.Get(), queue.Get(), factory.Get(), window,
                                       width, height, chain)) {
            fwprintf(stderr, L"host.create failed: %d (sdkResult=%u %hs)\n", createRc,
                     host.sdkResult,
                     sl::getResultAsStr(static_cast<sl::Result>(host.sdkResult)));
            return 12;
        }
        fwprintf(stdout,L"pass %d created\n",pass);
        if (host.fg.enable() != sl::Result::eOk) { fputs("fg.enable failed\n", stderr); return 13; }

        auto ready=GetTickCount64();
        auto depth = MakeTexture(device.Get(), DXGI_FORMAT_R32_FLOAT, width, height);
        auto motion = MakeTexture(device.Get(), DXGI_FORMAT_R16G16_FLOAT, width, height);
        auto scene = MakeTexture(device.Get(), DXGI_FORMAT_R8G8B8A8_UNORM, width, height);
        auto ui = MakeTexture(device.Get(), DXGI_FORMAT_R8G8B8A8_UNORM, width, height);
        if (!depth || !motion || !scene || !ui) return 14;
        if(!sodium::validHudPair(scene.Get(),ui.Get(),width,height)||
            sodium::validHudPair(nullptr,ui.Get(),width,height)||
            sodium::validHudPair(scene.Get(),nullptr,width,height)||
            sodium::validHudPair(scene.Get(),scene.Get(),width,height)||
            sodium::validHudPair(scene.Get(),ui.Get(),width-1,height)||
            sodium::validHudPair(scene.Get(),ui.Get(),width,height-1)||
            sodium::validHudPair(depth.Get(),ui.Get(),width,height)||
            sodium::validHudPair(scene.Get(),motion.Get(),width,height))return 50;

        ComPtr<ID3D12CommandAllocator> allocator;
        if (FAILED(device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&allocator)))) return 15;
        ComPtr<ID3D12GraphicsCommandList> list;
        if (FAILED(device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT,
                                             allocator.Get(), nullptr, IID_PPV_ARGS(&list)))) return 16;
        list->Close();

        using namespace DirectX;
        XMFLOAT4X4 matrices[2];
        XMStoreFloat4x4(matrices, XMMatrixIdentity());
        XMStoreFloat4x4(matrices + 1, XMMatrixPerspectiveFovRH(1.f, 16.f / 9.f, 1000.f, .1f));
        sodium::Frame frame{};
        frame.depth = depth.Get();
        frame.motion = motion.Get();
        frame.scene = scene.Get();
        frame.ui = ui.Get();
        frame.width = width;
        frame.height = height;
        frame.rw = width;
        frame.rh = height;
        frame.mx = 1;
        frame.my = -1;
        frame.camera = reinterpret_cast<const float*>(matrices);

        if(!repeat||resume||switching)ForceForeground(window);
        ComPtr<ID3D12Fence> fence;
        if(FAILED(device->CreateFence(0,D3D12_FENCE_FLAG_NONE,IID_PPV_ARGS(&fence))))return 40;
        int foregroundFrames=0,generatedFrames=0;
        unsigned triple=0,quad=0;
        int result = 0;
        for (int i = 0; i < frames; ++i) {
            MSG msg{};
            while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) {
                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }
            ComPtr<ID3D12Resource> back;
            HRESULT hr = chain->GetBuffer(chain->GetCurrentBackBufferIndex(), IID_PPV_ARGS(&back));
            frame.back=back.Get();
            if (FAILED(hr)) { result = 17; break; }
            if(switching&&(i==frames/3||i==2*frames/3)){
                const unsigned requested=i==frames/3?3u:4u;
                if(host.stats.numFramesToGenerateMax<requested-1){result=51;break;}
                if(host.fg.update(requested)!=sl::Result::eOk){result=52;break;}
            }
            if(resume&&i==3&&host.stats.numFramesToGenerateMax>=3&&host.fg.update(4)!=sl::Result::eOk)return 46;
            if(stress&&i==frames/2){
                if(host.fg.stop()!=sl::Result::eOk||host.fg.enable()!=sl::Result::eOk)return 44;
            }
            if(stress&&i>frames/2&&i<=frames/2+3&&host.stats.numFramesToGenerateMax>=3){
                unsigned requested=5-(i-frames/2);
                if(host.fg.update(requested)!=sl::Result::eOk||host.fg.multiplier()!=requested)return 45;
                fwprintf(stdout,L"hot multiplier %u\n",requested);
            }
            if (host.fg.begin() != sl::Result::eOk) { result = 18; break; }
            allocator->Reset();
            list->Reset(allocator.Get(), nullptr);
            if (host.fg.record(frame, list.Get()) != sl::Result::eOk) { result = 19; break; }
            if(FAILED(list->Close()))return 41;
            ID3D12CommandList* lists[]{list.Get()};
            queue->ExecuteCommandLists(1, lists);
            auto present = host.fg.present(chain.Get(), host.stats);
            if(FAILED(queue->Signal(fence.Get(),i+1))||FAILED(fence->SetEventOnCompletion(i+1,nullptr)))return 42;
            if (present != sl::Result::eOk) {
                fwprintf(stderr, L"present failed at frame %d: %hs, status %d\n", i,
                         sl::getResultAsStr(present), static_cast<int>(host.stats.status));
                result = 20;
                break;
            }
            fwprintf(stdout, L"frame %d status=%d presented=%u maxGenerated=%u vram=%llu\n", i,
                     static_cast<int>(host.stats.status),
                     host.stats.numFramesActuallyPresented,
                     host.stats.numFramesToGenerateMax,
                     static_cast<unsigned long long>(host.stats.estimatedVRAMUsageInBytes));
            foregroundFrames+=GetForegroundWindow()==window;
            generatedFrames+=host.stats.numFramesActuallyPresented>1;
            if(switching){
                if(host.fg.multiplier()==3&&host.stats.numFramesActuallyPresented==3)++triple;
                if(host.fg.multiplier()==4&&host.stats.numFramesActuallyPresented==4)++quad;
                Sleep(20);
            }
            if (host.stats.status != sl::DLSSGStatus::eOk) { result = 21; break; }
        }
        if(switching){
            fwprintf(stdout,L"switch pass=%d cuda=%d foreground=%d triple=%u quad=%u\n",
                pass,sodium::g_dlssgEngine.load(),foregroundFrames,triple,quad);
            if(!result&&(triple<3||quad<3))result=53;
        }
        if(stress)fwprintf(stdout,L"stress %ux%u inputFence=%d value=%llu multiplier=%u\n",
            width,height,host.stats.inputsProcessingCompletionFence!=nullptr,
            host.stats.lastPresentInputsProcessingCompletionFenceValue,host.fg.multiplier());
        if(resume){
            fwprintf(stdout,L"resume foreground=%d generated=%d/%d\n",foregroundFrames,generatedFrames,frames);
            if(!generatedFrames)result=49;
            if(host.fg.stop()!=sl::Result::eOk)return 47;
            for(int j=0;j<8;++j)
                if(FAILED(chain->Present(0,DXGI_PRESENT_ALLOW_TEARING)))return 48;
        }
        if(host.releaseOutput(chain,queue.Get())||chain||host.retirement!=5||host.fg.hasResources())return 43;
        for (auto moduleName : {L"nvngx_dlssg.dll", L"sm86_backend.dll", L"fg_kernels.dll", L"xefg_kernels.dll"}) {
            HMODULE loaded = GetModuleHandleW(moduleName);
            wchar_t loadedPath[MAX_PATH]{};
            if (loaded && GetModuleFileNameW(loaded, loadedPath, MAX_PATH))
                fwprintf(stdout, L"Module %ls: %ls\n", moduleName, loadedPath);
            else
                fwprintf(stdout, L"Module %ls: not loaded\n", moduleName);
        }
        fwprintf(stdout,L"pass %d setup %llu ms total %llu ms result %d\n",pass,ready-began,GetTickCount64()-began,result);
        chain.Reset();
        DestroyWindow(window);
        return result;
        };
        int rc=0;
        if(repeat){
            std::thread worker([&]{rc=session();});
            worker.join();
        }else rc=session();
        if(rc)return rc;
        }
        return 0;
    }
    fputs("No NVIDIA adapter found\n", stderr);
    return 5;
}
