#include <windows.h>
#include <wrl/client.h>
#include <cstdio>
#include <xess_fg/xefg_swapchain_d3d12.h>
#include <xell/xell_d3d12.h>
using Microsoft::WRL::ComPtr;
#define GET(m,f) auto f=(decltype(&::f))GetProcAddress(m,#f);if(!f)return 3
#define TRY(x) do{int code=x;printf("%s -> %d\n",#x,code);if(code<0)return 4;}while(0)
int main(){
    setvbuf(stdout,nullptr,_IONBF,0);
    auto ll=LoadLibraryW(L"bin\\libxell.dll"),fg=LoadLibraryW(L"bin\\libxess_fg.dll");
    GET(ll,xellD3D12CreateContext);GET(ll,xellDestroyContext);GET(ll,xellSetSleepMode);
    GET(fg,xefgSwapChainD3D12CreateContext);GET(fg,xefgSwapChainGetVersion);
    GET(fg,xefgSwapChainGetProperties);GET(fg,xefgSwapChainSetLatencyReduction);
    GET(fg,xefgSwapChainD3D12InitFromSwapChainDesc);GET(fg,xefgSwapChainSetEnabled);
    GET(fg,xefgSwapChainDestroy);GET(fg,xefgSwapChainD3D12GetSwapChainPtr);
    ComPtr<IDXGIFactory4> fac;ComPtr<IDXGIAdapter1> a;ComPtr<ID3D12Device> dev;
    TRY(CreateDXGIFactory1(IID_PPV_ARGS(&fac)));TRY(fac->EnumAdapters1(0,&a));
    DXGI_ADAPTER_DESC1 desc{};a->GetDesc1(&desc);printf("GPU %x:%x\n",desc.VendorId,desc.DeviceId);
    TRY(D3D12CreateDevice(a.Get(),D3D_FEATURE_LEVEL_12_0,IID_PPV_ARGS(&dev)));
    xefg_swapchain_version_t ver{};TRY(xefgSwapChainGetVersion(&ver));printf("XeFG %u.%u.%u\n",ver.major,ver.minor,ver.patch);
    xefg_swapchain_handle_t h{};xell_context_handle_t l{};
    TRY(xefgSwapChainD3D12CreateContext(dev.Get(),&h));
    xefg_swapchain_properties_t props{};TRY(xefgSwapChainGetProperties(h,&props));printf("max interpolations %u\n",props.maxSupportedInterpolations);
    TRY(xellD3D12CreateContext(dev.Get(),&l));TRY(xefgSwapChainSetLatencyReduction(h,l));
    ComPtr<ID3D12CommandQueue> q;D3D12_COMMAND_QUEUE_DESC qd{};TRY(dev->CreateCommandQueue(&qd,IID_PPV_ARGS(&q)));
    HWND win=CreateWindowExW(WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW|WS_EX_TRANSPARENT|WS_EX_LAYERED,L"STATIC",L"",WS_POPUP,0,0,1920,1080,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);
    SetLayeredWindowAttributes(win,0,255,LWA_ALPHA);
    DXGI_SWAP_CHAIN_DESC1 d{};d.Width=1920;d.Height=1080;d.Format=DXGI_FORMAT_R8G8B8A8_UNORM;d.SampleDesc.Count=1;d.BufferCount=3;d.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;d.SwapEffect=DXGI_SWAP_EFFECT_FLIP_DISCARD;d.Flags=DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING;
    xefg_swapchain_d3d12_init_params_t p{};p.maxInterpolatedFrames=1;p.initFlags=XEFG_SWAPCHAIN_INIT_FLAG_INVERTED_DEPTH;p.uiMode=XEFG_SWAPCHAIN_UI_MODE_BACKBUFFER_HUDLESS;
    TRY(xefgSwapChainD3D12InitFromSwapChainDesc(h,win,&d,nullptr,q.Get(),fac.Get(),&p));
    ComPtr<IDXGISwapChain4> chain;TRY(xefgSwapChainD3D12GetSwapChainPtr(h,IID_PPV_ARGS(&chain)));
    xell_sleep_params_t params{};params.bLowLatencyMode=1;TRY(xellSetSleepMode(l,&params));TRY(xefgSwapChainSetEnabled(h,1));TRY(xefgSwapChainSetEnabled(h,0));
    chain.Reset();TRY(xefgSwapChainDestroy(h));TRY(xellDestroyContext(l));DestroyWindow(win);
}

