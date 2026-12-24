#pragma once
// Pan a detailed procedural image with sub-pixel jitter and score the result
// against the analytic ground truth. XeSS gets the game's jitter and motion
// unchanged, so FSR must prefer exactly the same signs.
static float detail(float x,float y){
    float r=std::hypot(x-430,y-260);
    return .5f+.16f*std::sin(r*.55f)+.14f*std::sin(x*.9f+y*.35f)+.14f*std::sin(y*1.1f-x*.2f);
}
static float halton(int i,int b){float f=1,r=0;for(;i>0;i/=b){f/=b;r+=f*(i%b);}return r;}
static double motionError(ID3D11Device* dev,ID3D11DeviceContext* ctx,const wchar_t* path,int js,int ms,int& rc,char* version){
    const UINT w=640,h=360,W=1280,H=720;
    const float pan=1.75f; // display pixels per frame
    ComPtr<ID3D11Texture2D> c,z,v,o,read;
    D3D11_TEXTURE2D_DESC d{};d.Width=w;d.Height=h;d.MipLevels=d.ArraySize=d.SampleDesc.Count=1;
    d.BindFlags=D3D11_BIND_RENDER_TARGET|D3D11_BIND_SHADER_RESOURCE;
    d.Format=DXGI_FORMAT_R8G8B8A8_UNORM;rc=-1;
    if(FAILED(dev->CreateTexture2D(&d,nullptr,&c)))return 1;
    d.Format=DXGI_FORMAT_R16G16_FLOAT;if(FAILED(dev->CreateTexture2D(&d,nullptr,&v)))return 1;
    d.Format=DXGI_FORMAT_R24G8_TYPELESS;d.BindFlags=D3D11_BIND_DEPTH_STENCIL;if(FAILED(dev->CreateTexture2D(&d,nullptr,&z)))return 1;
    d.Width=W;d.Height=H;d.Format=DXGI_FORMAT_R8G8B8A8_UNORM;d.BindFlags=D3D11_BIND_RENDER_TARGET;if(FAILED(dev->CreateTexture2D(&d,nullptr,&o)))return 1;
    d.BindFlags=0;d.Usage=D3D11_USAGE_STAGING;d.CPUAccessFlags=D3D11_CPU_ACCESS_READ;if(FAILED(dev->CreateTexture2D(&d,nullptr,&read)))return 1;
    ComPtr<ID3D11DepthStencilView> dsv;D3D11_DEPTH_STENCIL_VIEW_DESC zd{};zd.Format=DXGI_FORMAT_D24_UNORM_S8_UINT;zd.ViewDimension=D3D11_DSV_DIMENSION_TEXTURE2D;
    if(FAILED(dev->CreateDepthStencilView(z.Get(),&zd,&dsv)))return 1;
    ctx->ClearDepthStencilView(dsv.Get(),D3D11_CLEAR_DEPTH|D3D11_CLEAR_STENCIL,.01f,0);
    ComPtr<ID3D11RenderTargetView> mv;if(FAILED(dev->CreateRenderTargetView(v.Get(),nullptr,&mv)))return 1;
    // Current to previous position as a fraction of the frame.
    float motion[]={-pan/W,0,0,0};ctx->ClearRenderTargetView(mv.Get(),motion);
    std::vector<UINT> image(w*h);
    Session* s=nullptr;
    const int frames=40;
    auto start=GetTickCount64();
    for(int n=0;n<frames;n++){
        float jx=halton(n%32+1,2)-.5f,jy=halton(n%32+1,3)-.5f;
        for(UINT y=0;y<h;y++)for(UINT x=0;x<w;x++){
            float value=detail((x+.5f+jx)*2-n*pan,(y+.5f+jy)*2);
            UINT q=UINT(std::clamp(value,0.f,1.f)*255+.5f);
            image[y*w+x]=0xff000000|q<<16|q<<8|q;
        }
        ctx->UpdateSubresource(c.Get(),0,nullptr,image.data(),w*4,0);
        while((rc=applyXe(&s,path,c.Get(),z.Get(),v.Get(),o.Get(),w,h,js*jx,js*jy,ms*float(w),ms*float(h),n==0))){
            if(rc<0||rc>2||GetTickCount64()-start>60000){closeXe(s);return 1;}
            Sleep(2);
        }
        Sleep(4);
    }
    upscalerVersion(s,version,32);
    ctx->CopyResource(read.Get(),o.Get());
    D3D11_MAPPED_SUBRESOURCE data{};if(FAILED(ctx->Map(read.Get(),0,D3D11_MAP_READ,0,&data))){rc=-1;closeXe(s);return 1;}
    double sum=0;int count=0;
    for(UINT y=80;y<H-80;y++)for(UINT x=160;x<W-160;x++,count++){
        double e=static_cast<BYTE*>(data.pData)[y*data.RowPitch+x*4]/255.-detail(x+.5f-(frames-1)*pan,y+.5f);
        sum+=e*e;
    }
    ctx->Unmap(read.Get(),0);
    closeXe(s);Sleep(100);
    return std::sqrt(sum/count);
}
static int testMotion(ID3D11Device* dev,ID3D11DeviceContext* ctx){
    const wchar_t* files[]={L"bin\\libxess.dll",L"..\\FSR\\signedbin\\amd_fidelityfx_upscaler_dx12.dll"};
    int best[2]{};
    for(int k=0;k<2;k++){
        wchar_t path[MAX_PATH];GetFullPathNameW(files[k],MAX_PATH,path,nullptr);
        double low=9;
        for(int i=0;i<4;i++){
            int rc=0;char version[32]{};
            double e=motionError(dev,ctx,path,i&1?-1:1,i&2?-1:1,rc,version);
            if(rc){printf("motion %d runtime %d error %d\n",i,k,rc);return 30;}
            if(k!=(version[0]!=0)){puts("unexpected provider version");return 31;}
            printf("%s %s jitter %+d motion %+d RMSE %.4f\n",k?"FSR":"XeSS",version,i&1?-1:1,i&2?-1:1,e);
            if(e<low){low=e;best[k]=i;}
        }
    }
    if(best[0]!=best[1]){puts("FSR and XeSS disagree on jitter or motion direction");return 32;}
    puts("PASS FSR and XeSS share jitter and motion conventions");
    return 0;
}
