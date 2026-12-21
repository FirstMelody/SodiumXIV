#include "HostApi.h"
#include <wrl/client.h>
#include <algorithm>
#include <string>
#include <atomic>
using Microsoft::WRL::ComPtr;
#include "Runtime.h"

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
