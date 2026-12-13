#define XE_TEST
#include "Xe.cpp"
int main(int argc,char** argv){
    bool spatial=argc>1;
    ComPtr<IDXGIFactory1> fac;HR(CreateDXGIFactory1(IID_PPV_ARGS(&fac)));
    ComPtr<IDXGIAdapter1> adapter;
    if(argc>2){
        ComPtr<IDXGIFactory6> f6;HR(fac.As(&f6));
        for(UINT i=0;f6->EnumAdapterByGpuPreference(i,DXGI_GPU_PREFERENCE_MINIMUM_POWER,IID_PPV_ARGS(&adapter))==S_OK;i++){
            DXGI_ADAPTER_DESC1 desc{};adapter->GetDesc1(&desc);printf("adapter %x %x\n",desc.VendorId,desc.DeviceId);
            if(desc.VendorId==0x1002){printf("AMD %x\n",desc.DeviceId);break;}
            adapter.Reset();
        }
        if(!adapter)return 19;
    }
    ComPtr<ID3D11Device> dev;ComPtr<ID3D11DeviceContext> ctx;
    HR(D3D11CreateDevice(adapter.Get(),adapter?D3D_DRIVER_TYPE_UNKNOWN:D3D_DRIVER_TYPE_HARDWARE,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&dev,nullptr,&ctx));
    D3D11_TEXTURE2D_DESC d{};d.Width=1920;d.Height=1080;d.MipLevels=d.ArraySize=d.SampleDesc.Count=1;
    ComPtr<ID3D11Texture2D> c,z,v,o,read;
    d.Format=DXGI_FORMAT_R8G8B8A8_UNORM;d.BindFlags=D3D11_BIND_RENDER_TARGET|D3D11_BIND_SHADER_RESOURCE;
    HR(dev->CreateTexture2D(&d,nullptr,&o));
    if(spatial){d.Width=1280;d.Height=720;}
    HR(dev->CreateTexture2D(&d,nullptr,&c));
    d.Format=DXGI_FORMAT_R16G16_FLOAT;HR(dev->CreateTexture2D(&d,nullptr,&v));
    d.Format=DXGI_FORMAT_R24G8_TYPELESS;d.BindFlags=D3D11_BIND_DEPTH_STENCIL;
    HR(dev->CreateTexture2D(&d,nullptr,&z));
    ComPtr<ID3D11RenderTargetView> color,motion;
    HR(dev->CreateRenderTargetView(c.Get(),nullptr,&color));HR(dev->CreateRenderTargetView(v.Get(),nullptr,&motion));
    float red[]={.8f,.1f,.2f,1},zero[4]{};
    ctx->ClearRenderTargetView(color.Get(),red);ctx->ClearRenderTargetView(motion.Get(),zero);
    if(spatial){
        ComPtr<ID3D11RenderTargetView> dst;ComPtr<ID3D11ShaderResourceView> input;
        HR(dev->CreateRenderTargetView(o.Get(),nullptr,&dst));HR(dev->CreateShaderResourceView(c.Get(),nullptr,&input));
        ctx->OMSetRenderTargets(1,dst.GetAddressOf(),nullptr);ctx->PSSetShaderResources(0,1,input.GetAddressOf());
    }
    d.Width=1920;d.Height=1080;
    d.Format=DXGI_FORMAT_R8G8B8A8_UNORM;d.Usage=D3D11_USAGE_STAGING;d.BindFlags=0;d.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
    HR(dev->CreateTexture2D(&d,nullptr,&read));
    wchar_t path[MAX_PATH];GetFullPathNameW(L"bin\\libxess.dll",MAX_PATH,path,nullptr);
    Session* s=nullptr;
    auto start=GetTickCount64();
    int n=0;
    while(n<16&&GetTickCount64()-start<15000){
        int result=spatial?replaceSpatial(&s,path,z.Get(),v.Get(),o.Get(),1280,720,n==0):applyXe(&s,path,c.Get(),z.Get(),v.Get(),o.Get(),1280,720,0,0,1280,720,n==0);
        if(result<0){printf("XeSS error %d\n",result);return 3;}
        if(result!=0){Sleep(5);continue;}
        n++;
        ctx->CopyResource(read.Get(),o.Get());
        D3D11_MAPPED_SUBRESOURCE mapped{};HR(ctx->Map(read.Get(),0,D3D11_MAP_READ,0,&mapped));
        auto p=static_cast<unsigned char*>(mapped.pData)+mapped.RowPitch*900+1600*4;
        printf("frame %d pixel %u %u %u\n",n,p[0],p[1],p[2]);
        bool valid=p[0]>150&&p[1]<80&&p[2]<100;
        ctx->Unmap(read.Get(),0);if(!valid)return 4;
    }
    closeXe(s);Sleep(150);
    return n==16?0:5;
}
