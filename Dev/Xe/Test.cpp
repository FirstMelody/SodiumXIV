#define XE_TEST
#include "Xe.cpp"
#include "TestSpatial.h"
#include <vector>
#include "TestMotion.h"
int main(int argc,char** argv){
    bool spatial=argc>1;
    bool presets=spatial&&!strcmp(argv[1],"presets");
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
    if(spatial&&!strcmp(argv[1],"motion"))return testMotion(dev.Get(),ctx.Get());
    if(spatial&&!strcmp(argv[1],"issue8"))return testOffscreenFormats(dev.Get(),ctx.Get());
    if(spatial&&!strcmp(argv[1],"issue4")){
        if(int rc=testOffscreen(dev.Get(),ctx.Get()))return rc;
        for(auto size:{std::pair{960u,505u},std::pair{1130u,594u}})
            if(int rc=testSpatialInputs(dev.Get(),ctx.Get(),1920,1009,size.first,size.second,true,true))return rc;
        for(auto size:{std::pair{1973u,1110u},std::pair{2560u,1440u},std::pair{2259u,1271u},std::pair{2954u,1662u}})
            if(int rc=testSpatialInputs(dev.Get(),ctx.Get(),3840,2160,size.first,size.second,true,true))return rc;
        if(int rc=testSpatialInputs(dev.Get(),ctx.Get(),3840,2160,1920,1080,true,true))return rc;
        if(int rc=testSpatialInputs(dev.Get(),ctx.Get(),2560,1440,1706,960,true,true))return rc;
        for(auto size:{std::pair{1706u,960u},std::pair{1969u,1108u},std::pair{2304u,1296u}})
            if(int rc=testSpatialInputs(dev.Get(),ctx.Get(),2560,1440,size.first,size.second,true))return rc;
        if(int rc=testSpatialInputs(dev.Get(),ctx.Get(),1080,1920,972,1728))return rc;
        if(int rc=testSpatialInputs(dev.Get(),ctx.Get(),3840,2160,1920,1080))return rc;
        return testSpatialInputs(dev.Get(),ctx.Get(),2560,1440,1969,1108);
    }
    D3D11_TEXTURE2D_DESC d{};d.Width=1920;d.Height=1080;d.MipLevels=d.ArraySize=d.SampleDesc.Count=1;
    ComPtr<ID3D11Texture2D> c,z,v,o,read;
    d.Format=DXGI_FORMAT_R8G8B8A8_UNORM;d.BindFlags=D3D11_BIND_RENDER_TARGET|D3D11_BIND_SHADER_RESOURCE;
    HR(dev->CreateTexture2D(&d,nullptr,&o));
    if(spatial&&!presets){d.Width=1280;d.Height=720;}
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
    wchar_t path[MAX_PATH];runtimePath(path);
    Session* s=nullptr;
    if(presets){
        // Exercise the actual linked SDK on a D3D11 device, including the
        // backbuffer-only AA path and CAS without recreating the session.
        UINT sizes[][2]={{640,360},{835,470},{960,540},{1130,636},{1280,720},{1477,831},{1920,1080},{1536,864}};
        for(int k=0;k<8;k++){
            UINT w=sizes[k][0],h=sizes[k][1];
            int quality=k==7?0:100+k;
            c.Reset();color.Reset();d.Width=w;d.Height=h;d.Usage=D3D11_USAGE_DEFAULT;
            d.BindFlags=D3D11_BIND_RENDER_TARGET|D3D11_BIND_SHADER_RESOURCE;d.CPUAccessFlags=0;
            HR(dev->CreateTexture2D(&d,nullptr,&c));
            HR(dev->CreateRenderTargetView(c.Get(),nullptr,&color));
            ComPtr<ID3D11ShaderResourceView> view;
            HR(dev->CreateShaderResourceView(c.Get(),nullptr,&view));
            ctx->PSSetShaderResources(0,1,view.GetAddressOf());
            ctx->ClearRenderTargetView(color.Get(),red);
            ComPtr<ID3D11RenderTargetView> aa;
            HR(dev->CreateRenderTargetView(o.Get(),nullptr,&aa));
            auto start=GetTickCount64();
            for(int n=0;n<4;){
                if(GetTickCount64()-start>20000)return 8;
                if(w==1920)ctx->ClearRenderTargetView(aa.Get(),red);
                auto previous=s;
                float strength=n==1?.5f:n==2?1.f:0.f;
                int rc=replaceSpatialV2(&s,path,z.Get(),v.Get(),o.Get(),w,h,n==0,quality,strength);
                if(rc<0||rc==3){printf("preset %d error %d\n",quality,rc);return 9;}
                if(rc){Sleep(5);continue;}
                if((quality&&s->size.quality!=quality)||(n&&previous!=s)||(strength&&s->uploaded!=strength))return 10;
                ctx->CopyResource(read.Get(),o.Get());
                D3D11_MAPPED_SUBRESOURCE data{};HR(ctx->Map(read.Get(),0,D3D11_MAP_READ,0,&data));
                auto pixel=static_cast<BYTE*>(data.pData)+data.RowPitch*900+1600*4;
                bool ok=pixel[0]>150&&pixel[1]<80&&pixel[2]<100;
                ctx->Unmap(read.Get(),0);
                if(!ok)return 11;
                n++;
            }
            printf("PASS %ux%u quality %d, CAS 0/50/100/0\n",w,h,int(s->size.quality));
            closeXe(s);s=nullptr;Sleep(150);
        }
        return 0;
    }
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
