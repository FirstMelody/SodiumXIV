#include <windows.h>
#include <d3d11_1.h>
#include <d3d12.h>
#include <dxgi1_6.h>
#include <wrl/client.h>
#include <cstdio>
#include <atomic>
#include <string_view>
#include <cmath>
#include <stdexcept>
#include <vector>
#include <api/include/ffx_api_loader.h>
#include <api/include/dx12/ffx_api_dx12.h>
#include <framegeneration/include/ffx_framegeneration.h>
#include <framegeneration/include/dx12/ffx_api_framegeneration_dx12.h>
using Microsoft::WRL::ComPtr;
#define CHECK(x) do {auto s_=(x);if(s_!=0){printf("line %d failed %s = 0x%x\n",__LINE__,#x,(unsigned)s_);return 2;}}while(0)
constexpr unsigned W=1920,H=1080;
struct Surface {
    ComPtr<ID3D11Texture2D> image;
    ComPtr<ID3D11RenderTargetView> view;
    ComPtr<ID3D12Resource> shared;
};
struct Callback {
    ffxFunctions* f;
    ffxContext* model;
    std::atomic<unsigned> generated{},errors{};
    static ffxReturnCode_t run(ffxDispatchDescFrameGeneration* args,void* ptr){
        auto& self=*static_cast<Callback*>(ptr);
        const auto rc=self.f->Dispatch(self.model,&args->header);
        if(rc==FFX_API_RETURN_OK) self.generated+=args->numGeneratedFrames;
        else self.errors++;
        return rc;
    }
};
int main(int argc,char** argv){
    const bool present=argc==2 && std::string_view(argv[1])=="--present";
    setvbuf(stdout,nullptr,_IONBF,0);
    ComPtr<IDXGIFactory4> fac;
    CHECK(CreateDXGIFactory1(IID_PPV_ARGS(&fac)));
    ComPtr<IDXGIAdapter1> adapter;
    DXGI_ADAPTER_DESC1 gpu{};
    for(UINT i=0;fac->EnumAdapters1(i,&adapter)==S_OK;i++){
        adapter->GetDesc1(&gpu);if(gpu.VendorId==0x10de)break;adapter.Reset();
    }
    if(!adapter)return 1;
    printf("GPU %ls %ux%u\n",gpu.Description,W,H);
    ComPtr<ID3D11Device> a;ComPtr<ID3D11DeviceContext> ctx;ComPtr<ID3D11DeviceContext1> ctx1;
    CHECK(D3D11CreateDevice(adapter.Get(),D3D_DRIVER_TYPE_UNKNOWN,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&a,nullptr,&ctx));
    CHECK(ctx.As(&ctx1));
    ComPtr<ID3D12Device> b;
    CHECK(D3D12CreateDevice(adapter.Get(),D3D_FEATURE_LEVEL_12_0,IID_PPV_ARGS(&b)));
    ComPtr<ID3D12CommandQueue> queue;
    D3D12_COMMAND_QUEUE_DESC qd{};
    CHECK(b->CreateCommandQueue(&qd,IID_PPV_ARGS(&queue)));
    ComPtr<ID3D12Fence> fence;CHECK(b->CreateFence(0,D3D12_FENCE_FLAG_NONE,IID_PPV_ARGS(&fence)));
    HANDLE done=CreateEventW(nullptr,FALSE,FALSE,nullptr);
    ComPtr<ID3D12CommandAllocator> alloc;ComPtr<ID3D12GraphicsCommandList> cmd;
    CHECK(b->CreateCommandAllocator(qd.Type,IID_PPV_ARGS(&alloc)));
    CHECK(b->CreateCommandList(0,qd.Type,alloc.Get(),nullptr,IID_PPV_ARGS(&cmd)));
    CHECK(cmd->Close());
    DXGI_FORMAT formats[]={DXGI_FORMAT_R8G8B8A8_UNORM,DXGI_FORMAT_R32_FLOAT,DXGI_FORMAT_R16G16_FLOAT};
    Surface input[3];
    for(int i=0;i<3;i++){
        auto& v=input[i];
        D3D11_TEXTURE2D_DESC td{};td.Width=W;td.Height=H;td.MipLevels=td.ArraySize=td.SampleDesc.Count=1;
        td.Format=formats[i];td.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET;
        td.MiscFlags=D3D11_RESOURCE_MISC_SHARED_NTHANDLE|D3D11_RESOURCE_MISC_SHARED;
        CHECK(a->CreateTexture2D(&td,nullptr,&v.image));
        CHECK(a->CreateRenderTargetView(v.image.Get(),nullptr,&v.view));
        ComPtr<IDXGIResource1> dx;CHECK(v.image.As(&dx));HANDLE share{};
        CHECK(dx->CreateSharedHandle(nullptr,DXGI_SHARED_RESOURCE_READ|DXGI_SHARED_RESOURCE_WRITE,nullptr,&share));
        CHECK(b->OpenSharedHandle(share,IID_PPV_ARGS(&v.shared))); CloseHandle(share);
    }
    printf("D3D11 to D3D12 color/depth/motion shared\n");
    ComPtr<ID3D11Query> query;D3D11_QUERY_DESC queryDesc{D3D11_QUERY_EVENT,0};CHECK(a->CreateQuery(&queryDesc,&query));
    D3D12_HEAP_PROPERTIES heap{};heap.Type=D3D12_HEAP_TYPE_DEFAULT;heap.CreationNodeMask=heap.VisibleNodeMask=1;
    auto desc=input[0].shared->GetDesc();desc.Flags=D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
    ComPtr<ID3D12Resource> out,readback;
    CHECK(b->CreateCommittedResource(&heap,D3D12_HEAP_FLAG_NONE,&desc,D3D12_RESOURCE_STATE_UNORDERED_ACCESS,nullptr,IID_PPV_ARGS(&out)));
    D3D12_PLACED_SUBRESOURCE_FOOTPRINT layout{};UINT64 bytes;
    b->GetCopyableFootprints(&desc,0,1,0,&layout,nullptr,nullptr,&bytes);
    heap.Type=D3D12_HEAP_TYPE_READBACK;
    D3D12_RESOURCE_DESC bd{};bd.Dimension=D3D12_RESOURCE_DIMENSION_BUFFER;bd.Width=bytes;bd.Height=bd.DepthOrArraySize=bd.MipLevels=bd.SampleDesc.Count=1;bd.Layout=D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
    CHECK(b->CreateCommittedResource(&heap,D3D12_HEAP_FLAG_NONE,&bd,D3D12_RESOURCE_STATE_COPY_DEST,nullptr,IID_PPV_ARGS(&readback)));
    HMODULE lib=LoadLibraryExW(L"amd_fidelityfx_framegeneration_dx12.dll",nullptr,LOAD_LIBRARY_SEARCH_APPLICATION_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);
    if(!lib){printf("AMD runtime %lu\n",GetLastError());return 1;}
    ffxFunctions f{};ffxLoadFunctions(&f,lib);
    if(!f.CreateContext||!f.Configure||!f.Dispatch||!f.DestroyContext)return 1;
    HWND window=CreateWindowExW(WS_EX_NOACTIVATE,L"STATIC",L"FPCN DX12",WS_POPUP,0,0,W,H,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);
    if(!window)return 6;
    ffxContext swap{};
    ComPtr<IDXGISwapChain4> chain;
    DXGI_SWAP_CHAIN_DESC1 sc{};sc.Width=W;sc.Height=H;sc.Format=formats[0];sc.SampleDesc.Count=1;
    sc.BufferCount=3;sc.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;sc.SwapEffect=DXGI_SWAP_EFFECT_FLIP_DISCARD;sc.Flags=DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING;
    ffxCreateContextDescFrameGenerationSwapChainVersionDX12 sv{};
    sv.header.type=FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_VERSION_DX12;sv.version=FFX_FRAMEGENERATION_SWAPCHAIN_DX12_VERSION;
    ffxCreateContextDescFrameGenerationSwapChainForHwndDX12 sd{};
    sd.header={FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_FOR_HWND_DX12,&sv.header};
    sd.swapchain=chain.GetAddressOf();sd.hwnd=window;sd.desc=&sc;sd.dxgiFactory=fac.Get();sd.gameQueue=queue.Get();
    CHECK(f.CreateContext(&swap,&sd.header,nullptr));
    ffxContext model{};
    ffxCreateBackendDX12Desc device{};device.header.type=FFX_API_CREATE_CONTEXT_DESC_TYPE_BACKEND_DX12;device.device=b.Get();
    ffxCreateContextDescFrameGenerationVersion ver{};ver.header={FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATION_VERSION,&device.header};ver.version=FFX_FRAMEGENERATION_VERSION;
    ffxCreateContextDescFrameGeneration settings{};settings.header={FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATION,&ver.header};settings.displaySize=settings.maxRenderSize={W,H};settings.backBufferFormat=ffxApiGetSurfaceFormatDX12(formats[0]);
    CHECK(f.CreateContext(&model,&settings.header,nullptr));printf("FSR FG context ready\n");
    int passed=0;
    Callback cb{&f,&model};
    UINT before=0;CHECK(chain->GetLastPresentCount(&before));
    const unsigned count=present?48:12;
    for(unsigned frame=1;frame<=count;frame++){
        LONG left=300+16*frame;D3D11_RECT r{left,400,left+320,680};
        float bg[][4]={{.03f,.05f,.08f,1},{.95f},{0}},fg[][4]={{.95f,.4f,.1f,1},{.2f},{-16,0}};
        for(int i=0;i<3;i++){ctx->ClearRenderTargetView(input[i].view.Get(),bg[i]);ctx1->ClearView(input[i].view.Get(),fg[i],&r,1);}
        ctx->End(query.Get());ctx->Flush();
        auto t=GetTickCount64();HRESULT hr;
        while((hr=ctx->GetData(query.Get(),nullptr,0,0))==S_FALSE){if(GetTickCount64()-t>4000)return 3;Sleep(1);}
        CHECK(hr); CHECK(alloc->Reset());CHECK(cmd->Reset(alloc.Get(),nullptr));
        ffxConfigureDescFrameGeneration cfg{};cfg.header.type=FFX_API_CONFIGURE_DESC_TYPE_FRAMEGENERATION;cfg.frameGenerationEnabled=true;cfg.frameID=frame;cfg.generationRect={0,0,W,H};
        cfg.swapChain=chain.Get();
        if(present){cfg.frameGenerationCallback=Callback::run;cfg.frameGenerationCallbackUserContext=&cb;}
        CHECK(f.Configure(&model,&cfg.header));
        ffxDispatchDescFrameGenerationPrepareV2 pre{};pre.header.type=FFX_API_DISPATCH_DESC_TYPE_FRAMEGENERATION_PREPARE_V2;pre.commandList=cmd.Get();pre.frameID=frame;pre.renderSize={W,H};pre.motionVectorScale={1,1};pre.frameTimeDelta=16.67f;pre.cameraNear=.1f;pre.cameraFar=100;pre.cameraFovAngleVertical=1;pre.viewSpaceToMetersFactor=1;pre.reset=frame==1;
        pre.cameraUp[1]=pre.cameraRight[0]=pre.cameraForward[2]=1;
        pre.depth=ffxApiGetResourceDX12(input[1].shared.Get(),FFX_API_RESOURCE_STATE_COMMON);
        pre.motionVectors=ffxApiGetResourceDX12(input[2].shared.Get(),FFX_API_RESOURCE_STATE_COMMON);
        CHECK(f.Dispatch(&model,&pre.header));
        if(present){
            ComPtr<ID3D12Resource> back;
            CHECK(chain->GetBuffer(chain->GetCurrentBackBufferIndex(),IID_PPV_ARGS(&back)));
            D3D12_RESOURCE_BARRIER tr{};tr.Transition={back.Get(),0,D3D12_RESOURCE_STATE_PRESENT,D3D12_RESOURCE_STATE_COPY_DEST};
            cmd->ResourceBarrier(1,&tr);
            cmd->CopyResource(back.Get(),input[0].shared.Get());
            std::swap(tr.Transition.StateBefore,tr.Transition.StateAfter);cmd->ResourceBarrier(1,&tr);
            CHECK(cmd->Close());ID3D12CommandList* work[]={cmd.Get()};queue->ExecuteCommandLists(1,work);
            auto rc=chain->Present(0,DXGI_PRESENT_ALLOW_TEARING);
            if(FAILED(rc)){printf("Present HRESULT=%08x\n",rc);return 7;}
            CHECK(queue->Signal(fence.Get(),frame));CHECK(fence->SetEventOnCompletion(frame,done));
            if(WaitForSingleObject(done,10000)!=WAIT_OBJECT_0)return 8;
            ffxDispatchDescFrameGenerationSwapChainWaitForPresentsDX12 wait{};
            wait.header.type=FFX_API_DISPATCH_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_WAIT_FOR_PRESENTS_DX12;
            CHECK(f.Dispatch(&swap,&wait.header));CHECK(b->GetDeviceRemovedReason());
            continue;
        }
        ffxDispatchDescFrameGeneration gen{};gen.header.type=FFX_API_DISPATCH_DESC_TYPE_FRAMEGENERATION;gen.commandList=cmd.Get();gen.frameID=frame;gen.reset=frame==1;gen.generationRect=cfg.generationRect;
        gen.presentColor=ffxApiGetResourceDX12(input[0].shared.Get(),FFX_API_RESOURCE_STATE_COMMON);gen.outputs[0]=ffxApiGetResourceDX12(out.Get(),FFX_API_RESOURCE_STATE_UNORDERED_ACCESS);
        gen.numGeneratedFrames=1;gen.backbufferTransferFunction=FFX_API_BACKBUFFER_TRANSFER_FUNCTION_SRGB;gen.minMaxLuminance[1]=80;
        CHECK(f.Dispatch(&model,&gen.header));
        D3D12_RESOURCE_BARRIER barrier{};barrier.Transition={out.Get(),0,D3D12_RESOURCE_STATE_UNORDERED_ACCESS,D3D12_RESOURCE_STATE_COPY_SOURCE};
        cmd->ResourceBarrier(1,&barrier);
        D3D12_TEXTURE_COPY_LOCATION src{},dst{};src.pResource=out.Get();dst.pResource=readback.Get();dst.Type=D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;dst.PlacedFootprint=layout;
        cmd->CopyTextureRegion(&dst,0,0,0,&src,nullptr);
        std::swap(barrier.Transition.StateBefore,barrier.Transition.StateAfter);cmd->ResourceBarrier(1,&barrier);
        CHECK(cmd->Close()); ID3D12CommandList* lists[]={cmd.Get()};queue->ExecuteCommandLists(1,lists);
        CHECK(queue->Signal(fence.Get(),frame));CHECK(fence->SetEventOnCompletion(frame,done));if(WaitForSingleObject(done,10000)!=WAIT_OBJECT_0)return 4;
        CHECK(b->GetDeviceRemovedReason());
        unsigned char* pixels{};CHECK(readback->Map(0,nullptr,(void**)&pixels));
        auto row=pixels+540*layout.Footprint.RowPitch;int first=-1,last=-1;
        for(int x=0;x<W;x++)if(row[x*4]>120){if(first<0)first=x;last=x;}
        readback->Unmap(0,nullptr);
        printf("frame %u sourceX=%d expectedX=%d generatedX=%d width=%d\n",frame,left,left-8,first,last-first+1);
        if(frame>1 && abs(first-left+8)<=2 && abs(last-first-319)<=3)passed++;
    }
    UINT end=0;
    if(present){
        CHECK(chain->GetLastPresentCount(&end));
        printf("inputs=%u generated=%u errors=%u DXGI presents=%u (hidden)\n",count,cb.generated.load(),cb.errors.load(),end-before);
    }
    ffxConfigureDescFrameGeneration stop{};stop.header.type=FFX_API_CONFIGURE_DESC_TYPE_FRAMEGENERATION;stop.swapChain=chain.Get();stop.frameGenerationEnabled=false;
    CHECK(f.Configure(&model,&stop.header));
    CHECK(f.DestroyContext(&model,nullptr));chain.Reset();CHECK(f.DestroyContext(&swap,nullptr));DestroyWindow(window);CloseHandle(done);
    if(present)return cb.generated>=count-2 && !cb.errors && end-before>=2*count-2?0:9;
    printf("midpoints %d/11\n",passed);return passed>=9?0:5;
}

