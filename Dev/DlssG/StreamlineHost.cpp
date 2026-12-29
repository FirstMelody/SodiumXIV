#include "HostApi.h"
#include <wrl/client.h>
#include <algorithm>
#include <string>
#include <atomic>
using Microsoft::WRL::ComPtr;
#include "Runtime.h"
#include "../FsrCheck/OutputDevice.h"
#pragma comment(lib,"d3d12.lib")
#pragma comment(lib,"dxguid.lib")

namespace {
using namespace sodium;
static_assert(int(sl::Result::eWarnOutOfVRAM)==outOfVram);
std::atomic<bool> occupied{};

Runtime& host(){
    static auto* instance=new Runtime();
    return *instance;
}

int acquire(){
    if(occupied.exchange(true))return -3119;
    return 0;
}

int openRuntime(const wchar_t* path,LUID adapter,UINT flags,UINT flow,ID3D12Device** device,UINT* detail){
    if(!path||!device||!detail||!occupied)return -3102;
    modernAdapter=(flags&2)!=0;
    g_dlssgEngine=flags&1;
    g_flow=flow;
    auto& runtime=host();
    try{
        int result=runtime.open(path,adapter);
        *detail=result?runtime.sdkResult:(runtime.modelBound?1u:0u);
        if(!result)runtime.boundDevice.CopyTo(device);
        return result;
    }catch(...){return runtime.failure=-3102;}
}

int createOutput(ID3D12Device* device,ID3D12CommandQueue* queue,IDXGIFactory4* factory,HWND window,
                 UINT width,UINT height,DXGI_FORMAT format,IDXGISwapChain4** output,LONG* admission,UINT* detail){
    if(!device||!factory||!queue||!output||!detail||!occupied)return -3107;
    ComPtr<IDXGISwapChain4> chain;
    auto& runtime=host();
    int result=runtime.create(device,queue,factory,window,width,height,chain,admission,format);
    *detail=runtime.sdkResult;
    *output=chain.Detach();
    return result;
}

int retireOutput(IDXGISwapChain4** output,ID3D12CommandQueue* queue){
    if(!output||!*output||!occupied)return -3120;
    ComPtr<IDXGISwapChain4> chain;
    chain.Attach(*output);
    int result=host().releaseOutput(chain,queue);
    *output=chain.Detach();
    return result;
}

int recordFrame(const Frame* frame,ID3D12GraphicsCommandList* commands,UINT* detail){
    auto& backend=host().fg;
    auto result=backend.record(*frame,commands);
    *detail=backend.lastFailure;
    return int(result);
}

int presentFrame(IDXGISwapChain* chain,PresentStats* output){
    auto& runtime=host();
    auto& stats=runtime.stats;
    auto result=runtime.fg.present(chain,stats);
    if(result==sl::Result::eOk){
        *output={static_cast<ID3D12Fence*>(stats.inputsProcessingCompletionFence),
            stats.lastPresentInputsProcessingCompletionFenceValue,UINT(stats.status),
            stats.numFramesToGenerateMax,stats.numFramesActuallyPresented};
    }
    return int(result);
}

constexpr HostApi api{
    acquire, []{occupied=false;}, []{return int(occupied.load());},
    openRuntime, createOutput, retireOutput,
    [](UINT64* data){data[0]=host().retirement.load();data[1]=host().retireResult.load();},
    []{return int(host().fg.active());}, []{return int(host().fg.pending());},
    []{return host().fg.multiplier();}, []{return int(host().fg.enable());},
    []{return int(host().fg.stop());}, [](UINT count){return int(host().fg.update(count));},
    []{return int(host().fg.begin());}, recordFrame, presentFrame
};
}

extern "C" __declspec(dllexport) const sodium::HostApi* sodiumStreamlineHost(UINT version,UINT apiSize,UINT frameSize,UINT statsSize){
    if(version!=sodium::HostVersion||apiSize!=sizeof(api)||frameSize!=sizeof(sodium::Frame)||statsSize!=sizeof(sodium::PresentStats))return nullptr;
    try{host();return &api;}catch(...){return nullptr;}
}

// Optional for resident v2 hosts. Never read a half-written worker result.
extern "C" __declspec(dllexport) int sodiumStreamlineBindFailureV1(UINT* data,UINT count){
    if(!data||count<3||!host().bindFailed.load(std::memory_order_acquire))return 0;
    const auto& failure=host().fg.binding;
    data[0]=failure.step;
    data[1]=failure.raw;
    data[2]=failure.flags;
    return 1;
}

// A DX11 NR bridge can initialize D3D12 NGX on the first DLSS evaluation.
// Bind the requested backend before switching output, without a second
// window or a foreign NGX shutdown. Only this resident DLL runs on the
// preparation thread, so renderer reloads cannot invalidate its code.
extern "C" __declspec(dllexport) int sodiumStreamlinePrepareV1(
    const wchar_t* path,LUID luid,UINT flags,UINT width,UINT height,UINT* detail){
    if(!path||!detail||!width||!height)return -3102;
    if(int rc=acquire())return rc;
    struct Lease { ~Lease(){api.release();} } lease;
    *detail=0;
    try{
        auto& runtime=host();
        if(runtime.boundDevice)return 0; // Engine changes stay on the normal output worker.
        ComPtr<IDXGIFactory4> factory;
        ComPtr<IDXGIAdapter> adapter;
        DXGI_ADAPTER_DESC desc{};
        if(FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory)))||
           FAILED(factory->EnumAdapterByLuid(luid,IID_PPV_ARGS(&adapter)))||
           FAILED(adapter->GetDesc(&desc))||desc.VendorId!=0x10de)return -3118;
        ComPtr<ID3D12Device> device,owner;
        if(int rc=openRuntime(path,luid,flags,sodium::flowForOutput(flags,width,height),&device,detail))return rc;
        if(int rc=prepareOutputDevice(adapter.Get(),device,owner,*detail))return rc;
        int rc=runtime.bind(device.Get(),factory.Get());
        if(!rc&&owner)runtime.deviceOwner=owner;
        *detail=runtime.sdkResult;
        return rc;
    }catch(...){return -3102;}
}

// Optional extension. Only the output worker may call this, after an Off
// and a successful capability check on the same viewport. Keep HostApi v2.
extern "C" __declspec(dllexport) int sodiumStreamlineEnableAtV1(UINT n){
    if(!occupied||n<3||n>4||!(sodium::g_dlssgEngine.load()&1))return -3109;
    return int(host().fg.enable(n));
}

// The renderer can unload between sessions while Streamline retains its
// device. Keep the corresponding ReShade owner for exactly that binding.
// Separate export so resident v2 hosts retain their original ABI.
extern "C" __declspec(dllexport) void sodiumStreamlineKeepOwnerV1(ID3D12Device* device,ID3D12Device* owner){
    if(occupied&&device&&owner&&host().boundDevice.Get()==device)
        host().deviceOwner=owner;
}
