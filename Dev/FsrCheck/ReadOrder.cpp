// Read only the two /sodium traceframes bands. No pixels are saved.
#include <windows.h>
#include <dxgi1_2.h>
#include <d3d11.h>
#include <wrl/client.h>
#include <cstdio>
#include <cstdlib>
using Microsoft::WRL::ComPtr;
#define OK(x) do{HRESULT hr_=(x);if(FAILED(hr_)){fprintf(stderr,"line %d: %08lx\n",__LINE__,hr_);return 1;}}while(0)
static int decode(const D3D11_MAPPED_SUBRESOURCE& m,int left){
    int code=0;
    for(int b=0;b<16;b++){
        int delta=0;
        for(int y=1;y<5;y++)for(int x=2;x<6;x++){
            auto p=static_cast<unsigned char*>(m.pData)+y*m.RowPitch+4*(left+8*b+x)+1;
            delta+=p[0]-p[6*m.RowPitch];
        }
        if(abs(delta)<130*16)return -1;
        code=code*2+(delta>0);
    }
    return code;
}
int main(int argc,char** argv){
    if(argc!=3)return 2;
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    HWND game=(HWND)strtoull(argv[1],nullptr,10);
    DWORD pid=0;GetWindowThreadProcessId(game,&pid);
    if(!pid)return 3;
    auto monitor=MonitorFromWindow(game,MONITOR_DEFAULTTONULL);
    ComPtr<IDXGIFactory1> factory;OK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
    ComPtr<IDXGIAdapter1> gpu;ComPtr<IDXGIOutput1> out;
    for(UINT a=0;!out;a++){
        OK(factory->EnumAdapters1(a,gpu.ReleaseAndGetAddressOf()));
        ComPtr<IDXGIOutput> o;
        for(UINT i=0;SUCCEEDED(gpu->EnumOutputs(i,o.ReleaseAndGetAddressOf()));i++){
            DXGI_OUTPUT_DESC desc{};OK(o->GetDesc(&desc));
            if(desc.Monitor==monitor){OK(o.As(&out));break;}
        }
    }
    DXGI_OUTPUT_DESC desc{};OK(out->GetDesc(&desc));
    ComPtr<ID3D11Device> dev;ComPtr<ID3D11DeviceContext> ctx;
    OK(D3D11CreateDevice(gpu.Get(),D3D_DRIVER_TYPE_UNKNOWN,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&dev,nullptr,&ctx));
    ComPtr<IDXGIOutputDuplication> dup;OK(out->DuplicateOutput(dev.Get(),&dup));
    D3D11_TEXTURE2D_DESC d{};d.Width=264;d.Height=12;d.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
    d.MipLevels=d.ArraySize=d.SampleDesc.Count=1;d.Usage=D3D11_USAGE_STAGING;d.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
    ComPtr<ID3D11Texture2D> cpu;OK(dev->CreateTexture2D(&d,nullptr,&cpu));
    LARGE_INTEGER freq;QueryPerformanceFrequency(&freq);
    auto start=GetTickCount64();int last=-1,prev=-1,count=0;
    puts("time_ms,ui,source,submit,accumulated");fflush(stdout);
    while(IsWindow(game)&&GetTickCount64()-start<1000ull*atoi(argv[2])){
        DWORD fg=0;GetWindowThreadProcessId(GetForegroundWindow(),&fg);
        if(fg!=pid){Sleep(50);continue;}
        RECT rect{};POINT pt{};if(!GetClientRect(game,&rect)||!ClientToScreen(game,&pt))break;
        int x=pt.x-desc.DesktopCoordinates.left+rect.right/2-132,y=pt.y-desc.DesktopCoordinates.top+8;
        if(x<0||y<0||x+264>desc.DesktopCoordinates.right-desc.DesktopCoordinates.left||
           y+12>desc.DesktopCoordinates.bottom-desc.DesktopCoordinates.top){Sleep(25);continue;}
        DXGI_OUTDUPL_FRAME_INFO fi{};ComPtr<IDXGIResource> src;
        HRESULT h=dup->AcquireNextFrame(50,&fi,&src);
        if(h==DXGI_ERROR_WAIT_TIMEOUT)continue;
        OK(h);
        if(!fi.LastPresentTime.QuadPart){dup->ReleaseFrame();continue;}
        ComPtr<ID3D11Texture2D> tex;OK(src.As(&tex));
        D3D11_BOX box{UINT(x),UINT(y),0,UINT(x+264),UINT(y+12),1};
        ctx->CopySubresourceRegion(cpu.Get(),0,0,0,0,tex.Get(),0,&box);
        OK(dup->ReleaseFrame());
        D3D11_MAPPED_SUBRESOURCE m{};OK(ctx->Map(cpu.Get(),0,D3D11_MAP_READ,0,&m));
        int ui=decode(m,0),frame=decode(m,136);ctx->Unmap(cpu.Get(),0);
        if((frame>>12)!=10&&(frame>>12)!=11)continue;
        if((ui>>12)!=13)ui=-1;
        if(frame==last&&ui==prev)continue;
        printf("%.4f,%d,%c,%d,%u\n",1000.*fi.LastPresentTime.QuadPart/freq.QuadPart,ui<0?-1:ui&4095,
               (frame>>12)==10?'A':'B',frame&4095,fi.AccumulatedFrames);
        last=frame;prev=ui;if(++count%12==0)fflush(stdout);
    }
    return 0;
}
