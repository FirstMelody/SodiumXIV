#pragma once
// Tests only. Shipped code uses STEP with a fixed number.
#define HR(call) do{auto code=(call);if(FAILED(code))return -__LINE__;}while(0)
// Run any mode against another runtime, e.g. the AMD FSR upscaler.
static void runtimePath(wchar_t (&path)[MAX_PATH]){
    const wchar_t* file=_wgetenv(L"SR_RUNTIME");
    GetFullPathNameW(file?file:L"bin\\libxess.dll",MAX_PATH,path,nullptr);
}
// Reproduce a colour-only offscreen scene followed by a UI-depth command.
// The visible back buffer stays green until the game performs its final blit.
static int testOffscreen(ID3D11Device* device,ID3D11DeviceContext* ctx,DXGI_FORMAT texture=DXGI_FORMAT_R8G8B8A8_TYPELESS,
    DXGI_FORMAT view=DXGI_FORMAT_R8G8B8A8_UNORM,float strength=0){
    wchar_t path[MAX_PATH];runtimePath(path);
    constexpr UINT W=1920,H=1080;
    D3D11_TEXTURE2D_DESC d{};d.Width=W;d.Height=H;d.MipLevels=d.ArraySize=d.SampleDesc.Count=1;
    d.Format=DXGI_FORMAT_R8G8B8A8_UNORM;d.BindFlags=D3D11_BIND_RENDER_TARGET;
    ComPtr<ID3D11Texture2D> back,color,source,z,motion,ui,swapRead;
    ComPtr<ID3D11RenderTargetView> bv,cv,sv,mv;
    HR(device->CreateTexture2D(&d,nullptr,&back));HR(device->CreateRenderTargetView(back.Get(),nullptr,&bv));
    HR(device->CreateTexture2D(&d,nullptr,&source));HR(device->CreateRenderTargetView(source.Get(),nullptr,&sv));
    const bool bgr=texture!=DXGI_FORMAT_R8G8B8A8_TYPELESS;
    auto stage=d;stage.Width=stage.Height=1;stage.BindFlags=0;stage.Usage=D3D11_USAGE_STAGING;stage.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
    HR(device->CreateTexture2D(&stage,nullptr,&swapRead));
    ComPtr<ID3D11Texture2D> readColor;stage.Format=easuFormat(view);HR(device->CreateTexture2D(&stage,nullptr,&readColor));
    d.Format=texture;
    D3D11_RENDER_TARGET_VIEW_DESC r{};r.Format=view;r.ViewDimension=D3D11_RTV_DIMENSION_TEXTURE2D;
    HR(device->CreateTexture2D(&d,nullptr,&color));HR(device->CreateRenderTargetView(color.Get(),&r,&cv));
    d.Format=DXGI_FORMAT_R16G16_FLOAT;
    HR(device->CreateTexture2D(&d,nullptr,&motion));HR(device->CreateRenderTargetView(motion.Get(),nullptr,&mv));
    d.Format=DXGI_FORMAT_R24G8_TYPELESS;d.BindFlags=D3D11_BIND_DEPTH_STENCIL;
    HR(device->CreateTexture2D(&d,nullptr,&z));HR(device->CreateTexture2D(&d,nullptr,&ui));
    D3D11_DEPTH_STENCIL_VIEW_DESC dd{};dd.Format=DXGI_FORMAT_D24_UNORM_S8_UINT;dd.ViewDimension=D3D11_DSV_DIMENSION_TEXTURE2D;
    ComPtr<ID3D11DepthStencilView> dv;HR(device->CreateDepthStencilView(ui.Get(),&dd,&dv));
    auto pixel=[&](ID3D11Texture2D* texture){
        auto& read=texture==color.Get()?readColor:swapRead;
        D3D11_BOX box{W/2,H/2,0,W/2+1,H/2+1,1};
        ctx->CopySubresourceRegion(read.Get(),0,0,0,0,texture,0,&box);
        D3D11_MAPPED_SUBRESOURCE map{};
        if(FAILED(ctx->Map(read.Get(),0,D3D11_MAP_READ,0,&map)))return UINT(0);
        UINT value=*static_cast<UINT*>(map.pData);ctx->Unmap(read.Get(),0);return value;
    };
    ctx->ClearState();
    const float red[]={.85f,.1f,.2f,1},green[]={0,1,0,1},zero[4]{};
    ctx->ClearRenderTargetView(bv.Get(),green);ctx->ClearRenderTargetView(sv.Get(),red);ctx->ClearRenderTargetView(mv.Get(),zero);
    D3D11_VIEWPORT vp{0,0,float(W),float(H),0,1};ctx->RSSetViewports(1,&vp);
    Session* s=nullptr;SpatialProbe probe{};EasuFrame f;f.image=source;
    for(bool aa:{false,true}){
        UINT w=aa?W:1476,h=aa?H:830;
        auto apply=[&](ID3D11Texture2D* depth){
            return applyOffscreenV1(aa?nullptr:&f,&s,path,z.Get(),motion.Get(),back.Get(),color.Get(),depth,w,h,1,aa?106:105,strength,&probe);
        };
        ctx->ClearRenderTargetView(cv.Get(),aa?red:green);
        f.output=back.Get();f.depth=z.Get();f.motion=motion.Get();f.w=w;f.h=h;
        ctx->OMSetRenderTargets(1,bv.GetAddressOf(),nullptr);
        if(apply(ui.Get())!=3)return 151;
        ID3D11RenderTargetView* multi[]={cv.Get(),nullptr,bv.Get()};
        ctx->OMSetRenderTargets(3,multi,nullptr);
        if(apply(ui.Get())!=3)return 152;
        ctx->OMSetRenderTargets(1,cv.GetAddressOf(),dv.Get());
        if(apply(ui.Get())!=3)return 153;
        ctx->OMSetRenderTargets(1,cv.GetAddressOf(),nullptr);
        if(apply(source.Get())!=3)return 154;
        vp.Width=960;ctx->RSSetViewports(1,&vp);
        if(apply(ui.Get())!=3||s)return 155;
        vp.Width=W;ctx->RSSetViewports(1,&vp);
        if(!aa){
            f.output=source.Get();if(apply(ui.Get())!=3)return 156;
            f.output=back.Get();
        }
        auto start=GetTickCount64();
        for(;;){
            if(!aa){f.output=back.Get();f.depth=z.Get();f.motion=motion.Get();}
            // At 100% the game binds the scene depth for its UI.
            int rc=apply(aa?z.Get():ui.Get());if(!rc)break;
            if(rc<0||rc>2||GetTickCount64()-start>20000){printf("#8 rc=%d %s\n",rc,probe.reason?probe.reason:"");return 157;}
            Sleep(5);
        }
        if(!aa&&apply(ui.Get())!=5)return 158;
        auto value=pixel(color.Get());
        if(bgr)value=(value&0xff00ff00)|(value&255)<<16|((value>>16)&255);
        if((value&255)<150||((value>>16)&255)>90||((value>>8)&255)>80||pixel(back.Get())!=0xff00ff00||s->prevW!=w||s->prevH!=h)return 159;
        printf("PASS #8 offscreen %ux%u format %u/%u CAS %.1f UI bind guards, XeSS pixel=%08x, swap unchanged\n",w,h,texture,view,strength,value);
        closeXe(s);s=nullptr;Sleep(150);
    }
    ctx->ClearState();return 0;
}
// The game's offscreen UI target is BGRA8, unlike its RGBA8 swap chain.
static int testOffscreenFormats(ID3D11Device* device,ID3D11DeviceContext* ctx){
    struct {DXGI_FORMAT texture,view;} formats[]={
        {DXGI_FORMAT_R8G8B8A8_TYPELESS,DXGI_FORMAT_R8G8B8A8_UNORM},
        {DXGI_FORMAT_B8G8R8A8_TYPELESS,DXGI_FORMAT_B8G8R8A8_UNORM},
        {DXGI_FORMAT_B8G8R8A8_UNORM,DXGI_FORMAT_B8G8R8A8_UNORM},
        {DXGI_FORMAT_B8G8R8X8_UNORM,DXGI_FORMAT_B8G8R8X8_UNORM}};
    for(auto [texture,view]:formats)for(float strength:{0.f,.5f})
        if(int rc=testOffscreen(device,ctx,texture,view,strength))return rc;
    return 0;
}

// #4: replay the initial portrait report and both scaled landscape reports.
// Feed deliberately different colours through the scene, upscale and final
// passes. Only the red, low-resolution source may reach the XeSS history.
static int testSpatialInputs(ID3D11Device* device,ID3D11DeviceContext* ctx,UINT W,UINT H,UINT w,UINT h,bool padded=false,bool trail=false){
    wchar_t path[MAX_PATH];runtimePath(path);
    D3D11_TEXTURE2D_DESC d{};d.Width=W;d.Height=H;d.MipLevels=d.ArraySize=d.SampleDesc.Count=1;
    d.Format=DXGI_FORMAT_R8G8B8A8_UNORM;
    d.BindFlags=D3D11_BIND_RENDER_TARGET|D3D11_BIND_SHADER_RESOURCE;
    ComPtr<ID3D11Texture2D> output,mid,other,scene,z,v,read;
    ComPtr<ID3D11RenderTargetView> outRtv,midRtv,sceneRtv,mv;
    ComPtr<ID3D11ShaderResourceView> first,second,unrelated;
    for(auto t:{&output,&mid,&other})HR(device->CreateTexture2D(&d,nullptr,t));
    HR(device->CreateRenderTargetView(output.Get(),nullptr,&outRtv));
    HR(device->CreateRenderTargetView(mid.Get(),nullptr,&midRtv));
    HR(device->CreateShaderResourceView(mid.Get(),nullptr,&second));
    HR(device->CreateShaderResourceView(other.Get(),nullptr,&unrelated));
    auto sample=d;sample.Width=sample.Height=1;sample.Usage=D3D11_USAGE_STAGING;
    sample.BindFlags=0;sample.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
    HR(device->CreateTexture2D(&sample,nullptr,&read));
    if(!padded){d.Width=w;d.Height=h;}d.Format=DXGI_FORMAT_R8G8B8A8_TYPELESS;
    HR(device->CreateTexture2D(&d,nullptr,&scene));
    D3D11_RENDER_TARGET_VIEW_DESC rd{};rd.Format=sample.Format;rd.ViewDimension=D3D11_RTV_DIMENSION_TEXTURE2D;
    HR(device->CreateRenderTargetView(scene.Get(),&rd,&sceneRtv));
    D3D11_SHADER_RESOURCE_VIEW_DESC sd{};sd.Format=sample.Format;sd.ViewDimension=D3D11_SRV_DIMENSION_TEXTURE2D;
    sd.Texture2D.MipLevels=1;HR(device->CreateShaderResourceView(scene.Get(),&sd,&first));
    d.Format=DXGI_FORMAT_R16G16_FLOAT;HR(device->CreateTexture2D(&d,nullptr,&v));
    HR(device->CreateRenderTargetView(v.Get(),nullptr,&mv));
    d.Format=DXGI_FORMAT_R24G8_TYPELESS;d.BindFlags=D3D11_BIND_DEPTH_STENCIL;
    HR(device->CreateTexture2D(&d,nullptr,&z));
    const float red[]={.85f,.1f,.2f,1},green[]={0,1,0,1},zero[4]{};
    ctx->ClearRenderTargetView(sceneRtv.Get(),red);ctx->ClearRenderTargetView(mv.Get(),zero);
    ctx->ClearRenderTargetView(midRtv.Get(),green);ctx->ClearRenderTargetView(outRtv.Get(),green);
    D3D11_VIEWPORT vp{0,0,float(W),float(H),0,1};ctx->RSSetViewports(1,&vp);
    auto pixel=[&]()->UINT{
        D3D11_BOX rect{W/2,H/2,0,W/2+1,H/2+1,1};
        ctx->CopySubresourceRegion(read.Get(),0,0,0,0,output.Get(),0,&rect);
        D3D11_MAPPED_SUBRESOURCE data{};
        if(FAILED(ctx->Map(read.Get(),0,D3D11_MAP_READ,0,&data)))return 0;
        auto value=*static_cast<UINT*>(data.pData);ctx->Unmap(read.Get(),0);return value;
    };
    auto bind=[&](ID3D11RenderTargetView* target,ID3D11ShaderResourceView* view,UINT slot=0){
        ID3D11ShaderResourceView* empty[8]{};ctx->PSSetShaderResources(0,8,empty);
        ctx->OMSetRenderTargets(1,&target,nullptr);ctx->PSSetShaderResources(slot,1,&view);
    };
    Session* s=nullptr;SpatialPassV2 pass{};
    SpatialProbe probe{};
    // RX 9070 XT and RX 6750 XT reports: the last RTV is a quarter-size allocation, not
    // the scene. Distinguish the red scene, blue auxiliary and green output.
    if(trail){
        auto a=d;a.Width=W/4;a.Height=H/4;a.Format=DXGI_FORMAT_R16G16B16A16_FLOAT;
        a.BindFlags=D3D11_BIND_RENDER_TARGET|D3D11_BIND_SHADER_RESOURCE;
        ComPtr<ID3D11Texture2D> fx[2];
        ComPtr<ID3D11RenderTargetView> rtv[2];
        const float blue[]={0,0,1,1};
        for(int i=0;i<2;++i){
            HR(device->CreateTexture2D(&a,nullptr,&fx[i]));
            HR(device->CreateRenderTargetView(fx[i].Get(),nullptr,&rtv[i]));
            ctx->ClearRenderTargetView(rtv[i].Get(),blue);
        }
        SpatialTrail t{};
        auto clear=[&](){observeSpatialV3(&t,nullptr,nullptr,0,0);};
        auto begin=[&](float origin=0){
            clear();
            ctx->ClearRenderTargetView(outRtv.Get(),green);
            D3D11_VIEWPORT active{origin,origin,float(w),float(h),0,1};
            bind(sceneRtv.Get(),nullptr);ctx->RSSetViewports(1,&active);
        };
        auto intermediate=[&](int i=0,bool mismatch=false,ID3D11Texture2D* sceneDepth=nullptr){
            if(sceneDepth)observeSpatialV4(&t,output.Get(),fx[i].Get(),w,h,sceneDepth,0);
            else observeSpatialV3(&t,output.Get(),fx[i].Get(),w,h);
            D3D11_VIEWPORT sub{.5f,.5f,float(w/4),float(h/4),0,1};
            bind(rtv[mismatch?1-i:i].Get(),nullptr);ctx->RSSetViewports(1,&sub);
        };
        auto finish=[&](D3D11_VIEWPORT current,UINT activeWidth){
            observeSpatialV3(&t,output.Get(),nullptr,activeWidth,h);
            bind(outRtv.Get(),nullptr);ctx->RSSetViewports(1,&current);
        };
        auto replace=[&](int paired=1){
            return replaceSpatialV6(&s,path,z.Get(),v.Get(),output.Get(),w,h,1,102,0,&t,&probe,paired);
        };
        auto half=vp;half.TopLeftX=half.TopLeftY=.5f;
        D3D11_VIEWPORT render{0,0,float(w),float(h),0,1};
        begin();intermediate(0,true);finish(half,w);
        if(replace()!=5||t.scene.target||pixel()!=0xff00ff00)return 70;
        begin();intermediate();clear();finish(render,w);
        if(replace()!=3||t.scene.target||t.count!=1||t.current.Width!=w)return 71;
        begin();intermediate();finish(vp,w-1);
        if(replace()!=5||t.scene.target)return 72;
        begin();intermediate();finish(half,w);
        if(replace(0)!=3||s)return 73;
        begin();intermediate();observeSpatialV3(&t,other.Get(),nullptr,w,h);
        bind(outRtv.Get(),nullptr);ctx->RSSetViewports(1,&vp);
        if(t.scene.target||replace()!=3||strcmp(probe.reason,"output changed"))return 82;
        auto shifted=vp;shifted.TopLeftX=shifted.TopLeftY=1;
        begin();intermediate();finish(shifted,w);
        if(replace()!=3||!probe.reason||strcmp(probe.reason,"viewport")||s)return 74;
        begin();intermediate();finish(vp,w);bind(outRtv.Get(),unrelated.Get());
        if(replace()!=5||s)return 75;
        begin();for(int i=0;i<7;i++)intermediate(i%2);finish(vp,w);
        if(t.scene.target||replace()!=5||s||pixel()!=0xff00ff00)return 76;
        begin(1);intermediate();finish(vp,w);
        if(replace()!=5||s)return 77;
        puts("PASS #4 identity, reset, size, unpaired, offset, unrelated SRV and hop limits");
        // #8: a scene may still have the matching DSV attached when the
        // quarter-size effect is announced, followed by an explicit OM unbind.
        D3D11_DEPTH_STENCIL_VIEW_DESC dd{};
        dd.Format=DXGI_FORMAT_D24_UNORM_S8_UINT;dd.ViewDimension=D3D11_DSV_DIMENSION_TEXTURE2D;
        ComPtr<ID3D11DepthStencilView> dsv;
        HR(device->CreateDepthStencilView(z.Get(),&dd,&dsv));
        auto depthScene=[&](bool multi=false){
            begin(.5f);
            ID3D11RenderTargetView* targets[]={sceneRtv.Get(),nullptr,midRtv.Get()};
            ctx->OMSetRenderTargets(multi?3:1,targets,dsv.Get());
        };
        auto unbind=[&](){
            observeSpatialV4(&t,output.Get(),nullptr,w,h,z.Get(),0);
            ctx->OMSetRenderTargets(0,nullptr,nullptr);
        };
        auto resume=[&](UINT activeWidth){
            observeSpatialV4(&t,output.Get(),nullptr,activeWidth,h,z.Get(),1);
            bind(outRtv.Get(),nullptr);ctx->RSSetViewports(1,&half);
        };
        auto fallback=[&](){
            return !t.scene.target&&!t.pending&&replace()==5&&!s&&pixel()==0xff00ff00;
        };
        // #4, 0.17.5. Three different breaks give identical final probes.
        // Replay a second small bind after losing the first, just before output.
        for(int mode=0;mode<3;mode++){
            begin(.5f);intermediate();
            if(!t.scene.target||t.pending!=fx[0].Get())return 91;
            if(mode==0)ctx->OMSetRenderTargets(0,nullptr,nullptr);
            if(mode==1)bind(outRtv.Get(),nullptr);
            if(mode==2){
                ID3D11RenderTargetView* two[]={rtv[0].Get(),rtv[1].Get()};
                ctx->OMSetRenderTargets(2,two,nullptr);
            }
            SpatialStep step{};
            observeSpatialV5(&t,output.Get(),fx[1].Get(),w,h,z.Get(),0,&step);
            const char* reasons[]={"empty OM","backbuffer","multiple RTVs"};
            if(!step.reason||strcmp(step.reason,reasons[mode])||t.current.Width||t.current.Height||
               t.scene.target||t.pending||t.hops)return 92;
            D3D11_VIEWPORT sub{.5f,.5f,float(w/4),float(h/4),0,1};
            bind(rtv[1].Get(),nullptr);ctx->RSSetViewports(1,&sub);
            SpatialStep last{};
            observeSpatialV5(&t,output.Get(),nullptr,w,h,z.Get(),0,&last);
            bind(outRtv.Get(),nullptr);ctx->RSSetViewports(1,&half);
            if(!fallback()||probe.slot!=-1||!probe.reason||strcmp(probe.reason,"verified game frame")||
               t.prior.target!=fx[1].Get()||t.prior.viewport.Width!=sub.Width||t.prior.viewport.Height!=sub.Height||
               last.width!=W/4||last.height!=H/4||last.format!=10||!last.reason||strcmp(last.reason,"direct"))return 93;
            printf("PASS #4 %ux%u: %s -> 0x0 -> %ux%u fmt=%u vp=%.0fx%.0f PS=-1 rc=5\n",
                   w,h,step.reason,last.width,last.height,last.format,sub.Width,sub.Height);
        }
        depthScene();intermediate();finish(half,w);
        if(!fallback())return 83; // legacy observer cannot verify the DSV
        depthScene();intermediate(0,false,other.Get());finish(half,w);
        if(!fallback())return 84;
        depthScene(true);intermediate(0,false,z.Get());finish(half,w);
        if(!fallback())return 85;
        depthScene();intermediate(0,false,z.Get());unbind();resume(w-1);
        if(!fallback())return 86;
        depthScene();intermediate(0,false,z.Get());unbind();bind(rtv[1].Get(),nullptr);resume(w);
        if(!fallback())return 87;
        depthScene();intermediate(0,false,z.Get());unbind();clear();resume(w);
        if(!fallback())return 88;
        puts("PASS #8 legacy, foreign depth, MRT, stale dimensions, interrupted unbind and reset");
        for(int mode=0;mode<10;mode++){
            if(mode>=7){
                if(mode==8)begin(.5f);else depthScene();
                intermediate(0,false,z.Get());
                if(!t.scene.target||t.pending!=fx[0].Get())return 89;
            }else{
                begin(mode==5?.5f:0);
                if(mode!=3&&mode!=4)intermediate();
                if(mode==5)intermediate(1);
            }
            auto current=mode==1?render:(mode==2||mode==4)?vp:half;
            if(mode>=8){unbind();resume(w);}
            else if(mode==5){
                SpatialStep step{};
                observeSpatialV5(&t,output.Get(),nullptr,w,h,z.Get(),0,&step);
                if(!step.reason||strcmp(step.reason,"linked")||step.width!=W/4||step.height!=H/4)return 94;
                bind(outRtv.Get(),nullptr);ctx->RSSetViewports(1,&current);
            }else finish(current,w);
            if(mode==6)bind(outRtv.Get(),first.Get(),5);
            if(t.hops!=(mode==5?2:mode==3||mode==4?0:1))return 78;
            auto start=GetTickCount64();
            for(;;){
                int rc=replace();if(!rc)break;
                if(rc<0||rc>2||GetTickCount64()-start>20000){printf("mode=%d rc=%d\n",mode,rc);return 79;}
                Sleep(5);
            }
            auto color=pixel();
            if((color&255)<150||((color>>8)&255)>80||s->prevW!=w||s->prevH!=h||t.count!=1||
                t.current.TopLeftX!=current.TopLeftX||t.current.Width!=current.Width||probe.slot!=(mode==6?5:-1))return 80;
            if(mode>=7&&(!probe.reason||strcmp(probe.reason,"tracked scene")))return 90;
            printf("PASS #%d %ux%u mode=%d hops=%u origin=%.1f current=%.0fx%.0f PS=%d %s pixel=%08x\n",
                mode>=7?8:4,w,h,mode,t.hops,current.TopLeftX,current.Width,current.Height,probe.slot,probe.reason,color);
        }
        clear();
        if(t.scene.target||t.pending||t.prior.target||t.hops||t.output)return 81;
        // Simulate late installation. The scene is a typeless display-sized
        // allocation with a typed render subrect. No pre-UI PS input survives.
        {
            const char sourceText[]="RWTexture2D<float4> o:register(u0); [numthreads(64,1,1)] "
                "void main(uint3 p:SV_DispatchThreadID){o[p.xy]=float4(0,1,0,1);}";
            ComPtr<ID3DBlob> blob;
            HR(D3DCompile(sourceText,sizeof(sourceText)-1,nullptr,nullptr,nullptr,"main","cs_5_0",0,0,&blob,nullptr));
            ComPtr<ID3D11ComputeShader> shader;
            HR(device->CreateComputeShader(blob->GetBufferPointer(),blob->GetBufferSize(),nullptr,&shader));
            auto uDesc=d;uDesc.Format=sample.Format;uDesc.Width=W;uDesc.Height=H;
            uDesc.BindFlags=D3D11_BIND_UNORDERED_ACCESS;
            ComPtr<ID3D11Texture2D> dest;
            ComPtr<ID3D11UnorderedAccessView> image;
            HR(device->CreateTexture2D(&uDesc,nullptr,&dest));
            HR(device->CreateUnorderedAccessView(dest.Get(),nullptr,&image));
            EasuFrame* frame=nullptr;
            auto prepare=[&]{
                ctx->ClearState();
                ctx->CSSetShader(shader.Get(),nullptr,0);
                ctx->CSSetShaderResources(0,1,first.GetAddressOf());
                ctx->CSSetUnorderedAccessViews(0,1,image.GetAddressOf(),nullptr);
            };
            auto take=[&](UINT width,UINT height){
                return captureEasuV1(&frame,ctx,shader.Get(),(W+15)/16,(H+15)/16,1,output.Get(),z.Get(),v.Get(),width,height);
            };
            auto use=[&](UINT width){
                return applyEasuV1(frame,&s,path,z.Get(),v.Get(),output.Get(),width,h,0,102,0);
            };
            prepare();
            ctx->CSSetShader(nullptr,nullptr,0);
            if(take(w,h)!=0||frame)return 95;
            prepare();
            if(take(W,H)>=0||frame)return 96;
            ID3D11UnorderedAccessView* empty=nullptr;
            ctx->CSSetUnorderedAccessViews(0,1,&empty,nullptr);
            if(take(w,h)!=-4||frame)return 97;
            prepare();
            if(take(w,h)!=1||frame->format!=sample.Format)return 98;
            if(captureEasuV1(&frame,ctx,shader.Get(),1,1,1,output.Get(),z.Get(),v.Get(),w,h)!=-2||use(w)!=3)return 99;
            if(take(w,h)!=1||use(w-1)!=3||use(w)!=3)return 100;
            if(take(w,h)!=1||applyEasuV1(frame,&s,path,z.Get(),other.Get(),output.Get(),w,h,0,102,0)!=3)return 101;
            if(take(w,h)!=1||applyEasuV1(frame,&s,path,z.Get(),v.Get(),other.Get(),w,h,0,102,0)!=3)return 102;
            if(take(w,h)!=1)return 103;
            resetEasuV1(&frame,0);
            if(!frame||use(w)!=3)return 104;
            if(take(w,h)!=1||use(w)!=3)return 105; // no final RTV
            if(take(W/2,H/2)!=1||frame->w!=W/2||frame->h!=H/2)return 106;
            if(take(w,h)!=1||frame->w!=w||frame->h!=h)return 107;
            // sRGB views must keep encoded LDR bytes across a typed copy.
            for(auto pair:{std::pair{DXGI_FORMAT_R8G8B8A8_TYPELESS,DXGI_FORMAT_R8G8B8A8_UNORM_SRGB},
                           std::pair{DXGI_FORMAT_B8G8R8A8_TYPELESS,DXGI_FORMAT_B8G8R8A8_UNORM_SRGB},
                           std::pair{DXGI_FORMAT_B8G8R8X8_TYPELESS,DXGI_FORMAT_B8G8R8X8_UNORM_SRGB}}){
                auto desc=uDesc;desc.BindFlags=D3D11_BIND_SHADER_RESOURCE;desc.Format=pair.first;
                ComPtr<ID3D11Texture2D> tex,stage;
                ComPtr<ID3D11ShaderResourceView> view;
                HR(device->CreateTexture2D(&desc,nullptr,&tex));
                auto srgb=sd;srgb.Format=pair.second;
                HR(device->CreateShaderResourceView(tex.Get(),&srgb,&view));
                D3D11_BOX single{0,0,0,1,1,1};UINT encoded=0xff4281ad;
                ctx->UpdateSubresource(tex.Get(),0,&single,&encoded,4,0);
                ctx->CSSetShaderResources(0,1,view.GetAddressOf());
                if(take(w,h)!=1||frame->format!=easuFormat(pair.second)||!allowed(frame->format))return 111;
                auto staging=sample;staging.Format=frame->format;
                HR(device->CreateTexture2D(&staging,nullptr,&stage));
                ctx->CopySubresourceRegion(stage.Get(),0,0,0,0,frame->image.Get(),0,&single);
                D3D11_MAPPED_SUBRESOURCE data{};
                HR(ctx->Map(stage.Get(),0,D3D11_MAP_READ,0,&data));
                UINT value=*static_cast<UINT*>(data.pData);ctx->Unmap(stage.Get(),0);
                if((value&0xffffff)!=(encoded&0xffffff))return 112;
            }
            puts("PASS #4 EASU sRGB RGBA/BGRA/BGRX encoded byte readback");
            auto srgb=sd;srgb.Format=DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
            ComPtr<ID3D11ShaderResourceView> srgbScene;
            HR(device->CreateShaderResourceView(scene.Get(),&srgb,&srgbScene));
            ctx->CSSetShaderResources(0,1,srgbScene.GetAddressOf());
            if(take(w,h)!=1||frame->format!=sample.Format)return 113;
            ctx->ClearState();
            ctx->ClearRenderTargetView(sceneRtv.Get(),blue);
            ctx->ClearRenderTargetView(outRtv.Get(),green);
            bind(outRtv.Get(),nullptr);
            if(use(w)!=0||use(w)!=3)return 108;
            auto result=pixel();
            if((result&255)<150||((result>>8)&255)>80||((result>>16)&255)>100)return 109;
            resetEasuV1(&frame,1);
            if(frame)return 110;
            // Replay the live three-pass path with two display-sized FP16
            // textures. Destroy the original red colour before the third bind.
            auto fp=uDesc;fp.Format=DXGI_FORMAT_R16G16B16A16_FLOAT;
            fp.BindFlags|=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET;
            ComPtr<ID3D11Texture2D> tex[2];
            ComPtr<ID3D11ShaderResourceView> ins[2];
            ComPtr<ID3D11UnorderedAccessView> outs[2];
            ComPtr<ID3D11ComputeShader> programs[3];
            for(int i=0;i<2;++i){
                HR(device->CreateTexture2D(&fp,nullptr,&tex[i]));
                HR(device->CreateShaderResourceView(tex[i].Get(),nullptr,&ins[i]));
                HR(device->CreateUnorderedAccessView(tex[i].Get(),nullptr,&outs[i]));
            }
            for(int i=0;i<3;++i){
                std::string source="RWTexture2D<float4> o:register(u0); [numthreads(1,1,1)] void main(){o[uint2(0,0)]="+std::to_string(i)+";}";
                ComPtr<ID3DBlob> compiled;
                HR(D3DCompile(source.data(),source.size(),nullptr,nullptr,nullptr,"main","cs_5_0",0,0,&compiled,nullptr));
                HR(device->CreateComputeShader(compiled->GetBufferPointer(),compiled->GetBufferSize(),nullptr,&programs[i]));
            }
            D3D11_BUFFER_DESC bd{};bd.ByteWidth=128;bd.BindFlags=D3D11_BIND_CONSTANT_BUFFER;
            ComPtr<ID3D11Buffer> cb;HR(device->CreateBuffer(&bd,nullptr,&cb));
            D3D11_SAMPLER_DESC sm{};sm.Filter=D3D11_FILTER_MIN_MAG_MIP_LINEAR;
            sm.AddressU=sm.AddressV=sm.AddressW=D3D11_TEXTURE_ADDRESS_CLAMP;
            sm.ComparisonFunc=D3D11_COMPARISON_NEVER;sm.MaxLOD=FLT_MAX;sm.MaxAnisotropy=1;
            ComPtr<ID3D11SamplerState> sampler;HR(device->CreateSamplerState(&sm,&sampler));
            auto chain=[&](UINT step,int side=-1,int shaderIndex=-1,int offset=0,bool wrongAnchor=false){
                int i=side<0?int(step%2):side;
                ctx->ClearState();
                ctx->CSSetShader(programs[shaderIndex<0?step:shaderIndex].Get(),nullptr,0);
                ctx->CSSetSamplers(0,1,sampler.GetAddressOf());
                ctx->CSSetConstantBuffers(0,1,cb.GetAddressOf());
                ctx->CSSetShaderResources(0,1,ins[i].GetAddressOf());
                ctx->CSSetUnorderedAccessViews(0,1,outs[1-i].GetAddressOf(),nullptr);
                return captureSpatialChainV1(&frame,ctx,tex[wrongAnchor?1:0].Get(),
                    (step?(W+15)/16:(w+7)/8)+offset,step?(H+15)/16:(h+7)/8,1,
                    output.Get(),z.Get(),v.Get(),w,h,step);
            };
            // Use the real D3D bindings with a mock recording object. Both
            // ping-pong directions and a third scene texture are legal.
            {
                void* manager[8]{};
                void* handles[3][24]{};void* shaders[3][14]{};void* textures[3][14]{};
                for(int i=0;i<3;++i){
                    manager[1+i]=handles[i];
                    reinterpret_cast<BYTE*>(handles[i])[0xa9]=7;
                    handles[i][0xb0/8]=shaders[i];shaders[i][0x60/8]=programs[i].Get();
                    textures[i][0x68/8]=i<2?tex[i].Get():scene.Get();
                }
                manager[6]=textures[0];manager[7]=textures[1];
                FsrRoute route{};
                if(readFsrRouteV1(manager,&route)!=-2)return 131;
                manager[4]=textures[0];manager[3]=nullptr;
                if(readFsrRouteV1(manager,&route)!=1||route.rcas)return 143;
                manager[3]=handles[2];manager[2]=handles[0];
                if(readFsrRouteV1(manager,&route)!=-1||route.prepare)return 144;
                manager[2]=handles[1];
                auto state=reinterpret_cast<BYTE*>(handles[1]);
                state[0xa9]=6;if(readFsrRouteV1(manager,&route)!=-1)return 145;
                state[0xa9]=7;state[0xa8]=3;if(readFsrRouteV1(manager,&route)!=-1)return 146;
                state[0xa8]=0;
                auto guard=VirtualAlloc(nullptr,4096,MEM_COMMIT|MEM_RESERVE,PAGE_NOACCESS);
                if(!guard)return 147;
                int invalid=readFsrRouteV1(guard,&route);
                VirtualFree(guard,0,MEM_RELEASE);
                if(invalid!=-3||route.source)return 148;
                manager[3]=nullptr; // drive the full two-pass test with no RCAS handle
                for(int i:{2,1,0}){
                    manager[4]=textures[i];
                    if(readFsrRouteV1(manager,&route)!=1||route.source!=textures[i][0x68/8]||
                       route.temp!=tex[i==1?0:1].Get()||route.result!=tex[i==1?1:0].Get())return 132;
                }
                ctx->ClearState();ctx->ClearUnorderedAccessViewFloat(outs[0].Get(),red);
                ctx->CSSetShader(programs[0].Get(),nullptr,0);
                ctx->CSSetShaderResources(0,1,ins[0].GetAddressOf());
                ctx->CSSetUnorderedAccessViews(0,1,outs[1].GetAddressOf(),nullptr);
                FsrDispatch d{};inspectFsrV1(ctx,&d);
                if(d.shader!=route.prepare||d.src!=route.source||d.dst!=route.temp)return 133;
                auto takeFsr=[&](){return captureFsrV1(&frame,ctx,&route,output.Get(),z.Get(),v.Get(),w,h);};
                route.source=route.temp;if(takeFsr()!=-10)return 134;
                if(readFsrRouteV1(manager,&route)!=1||takeFsr()!=1)return 135;
                ctx->ClearState();
                ctx->CSSetShader(programs[1].Get(),nullptr,0);
                ctx->CSSetShaderResources(0,1,ins[1].GetAddressOf());
                ctx->CSSetUnorderedAccessViews(0,1,outs[0].GetAddressOf(),nullptr);
                ctx->ClearUnorderedAccessViewFloat(outs[0].Get(),green);
                inspectFsrV1(ctx,&d);
                if(d.shader!=route.easu||d.src!=route.temp||d.dst!=route.result||takeFsr()!=-9)return 136;
                ctx->ClearState();
                auto desc=sample;desc.Format=fp.Format;
                ComPtr<ID3D11Texture2D> readback;HR(device->CreateTexture2D(&desc,nullptr,&readback));
                D3D11_BOX box{0,0,0,1,1,1};
                ctx->CopySubresourceRegion(readback.Get(),0,0,0,0,frame->image.Get(),0,&box);
                D3D11_MAPPED_SUBRESOURCE data{};HR(ctx->Map(readback.Get(),0,D3D11_MAP_READ,0,&data));
                auto p=static_cast<const UINT16*>(data.pData);bool ok=p[0]>0x3900&&p[1]<0x3400;
                ctx->Unmap(readback.Get(),0);
                if(!ok)return 137;
                const auto until=GetTickCount64()+20000;
                for(;;){
                    ctx->ClearRenderTargetView(outRtv.Get(),green);
                    bind(outRtv.Get(),nullptr);
                    int rc=use(w);
                    if(use(w)!=3)return 139;
                    if(rc==0)break;
                    if(rc<0||rc>2||GetTickCount64()>until)return 140;
                    Sleep(5);
                    ctx->ClearState();ctx->ClearUnorderedAccessViewFloat(outs[0].Get(),red);
                    ctx->CSSetShader(programs[0].Get(),nullptr,0);
                    ctx->CSSetShaderResources(0,1,ins[0].GetAddressOf());
                    ctx->CSSetUnorderedAccessViews(0,1,outs[1].GetAddressOf(),nullptr);
                    if(takeFsr()!=1)return 141;
                    ctx->ClearState();ctx->ClearUnorderedAccessViewFloat(outs[0].Get(),green);
                }
                auto actual=pixel();
                if((actual&255)<150||((actual>>8)&255)>80||((actual>>16)&255)>100)return 142;
                resetEasuV1(&frame,1);
                printf("PASS #4 FSR manager %ux%u -> %ux%u EASU without RCAS, single-use XeSS pixel=%08x\n",w,h,W,H,actual);
            }
            if(chain(0,-1,-1,0,true)!=0||chain(0,-1,-1,1)!=0||chain(1)!=0)return 114;
            const char* rejection=nullptr;
            if(captureSpatialChainV2(&frame,ctx,tex[0].Get(),1,1,1,output.Get(),z.Get(),v.Get(),w,h,0,&rejection)
               ||!rejection||strcmp(rejection,"grid mismatch"))return 138;
            if(chain(0)!=1||chain(2)!=0||chain(0)!=1||chain(1,0)!=0)return 115;
            if(chain(0)!=1||chain(1,1,0)!=0||chain(0)!=1||chain(1)!=2||chain(2,1)!=0)return 116;
            if(chain(0)!=1||chain(1)!=2)return 117;
            ctx->ClearState();bind(outRtv.Get(),nullptr);
            if(use(w)!=3||chain(2)!=0)return 118;
            ctx->ClearState();ctx->ClearUnorderedAccessViewFloat(outs[0].Get(),red);
            if(chain(0)!=1||chain(1)!=2)return 119;
            ctx->ClearUnorderedAccessViewFloat(outs[0].Get(),green);
            if(chain(2)!=3)return 120;
            ctx->ClearState();
            auto rdback=sample;rdback.Format=fp.Format;
            ComPtr<ID3D11Texture2D> verify;
            HR(device->CreateTexture2D(&rdback,nullptr,&verify));
            D3D11_BOX centre{w/2,h/2,0,w/2+1,h/2+1,1};
            ctx->CopySubresourceRegion(verify.Get(),0,0,0,0,frame->image.Get(),0,&centre);
            D3D11_MAPPED_SUBRESOURCE mapped{};
            HR(ctx->Map(verify.Get(),0,D3D11_MAP_READ,0,&mapped));
            auto rgb=static_cast<const UINT16*>(mapped.pData);
            bool isRed=rgb[0]>0x3900&&rgb[1]<0x3400;
            ctx->Unmap(verify.Get(),0);
            if(!isRed)return 121;
            const auto deadline=GetTickCount64()+20000;
            for(;;){
                ctx->ClearState();
                ctx->ClearRenderTargetView(outRtv.Get(),green);
                bind(outRtv.Get(),nullptr);
                int rc=use(w);
                if(use(w)!=3)return 122;
                if(rc==0)break;
                if(rc<0||rc>2||GetTickCount64()>deadline)return 123;
                Sleep(5);
                ctx->ClearUnorderedAccessViewFloat(outs[0].Get(),red);
                if(chain(0)!=1||chain(1)!=2)return 124;
                ctx->ClearUnorderedAccessViewFloat(outs[0].Get(),green);
                if(chain(2)!=3)return 125;
            }
            auto finalPixel=pixel();
            if((finalPixel&255)<150||((finalPixel>>8)&255)>80||((finalPixel>>16)&255)>100)return 126;
            printf("PASS #4 compute chain XeSS output %ux%u -> %ux%u pixel=%08x\n",w,h,W,H,finalPixel);
            resetEasuV1(&frame,1);
            printf("PASS #4 compute chain %ux%u -> %ux%u, pre-overwrite FP16, incomplete/wrong order rejected\n",w,h,W,H);

            printf("PASS #4 EASU %ux%u -> %ux%u identity, resize, stale input, single use, pixel=%08x\n",w,h,W,H,result);
        }
        closeXe(s);Sleep(150);
        return 0;
    }
    auto apply=[&](int paired=1){return replaceSpatialV5(&s,path,z.Get(),v.Get(),output.Get(),w,h,1,0,.24f,&pass,&probe,paired);};
    bind(midRtv.Get(),first.Get());observeSpatialV2(&pass,output.Get());
    if(pass.target!=mid.Get()||pass.input!=first.Get())return 41;
    if(apply()!=3||!probe.reason||strcmp(probe.reason,"RTV mismatch"))return 42; // wrong output target
    bind(outRtv.Get(),unrelated.Get());
    if(padded){
        bind(outRtv.Get(),nullptr);
        int rc=apply();
        printf("#4 %ux%u inside %ux%u PS=%d rc=%d reason=%s\n",w,h,W,H,probe.slot,rc,probe.reason?probe.reason:"-");
        if(rc!=5||s||pixel()!=0xff00ff00)return 55;
        if(apply(0)!=3||s)return 56;
        if(replaceSpatialV4(&s,path,z.Get(),v.Get(),output.Get(),w,h,1,0,0,&pass,&probe)!=3||s)return 57;
        auto prior=[&](float left){
            D3D11_VIEWPORT active{left,0,float(w),float(h),0,1};
            ctx->RSSetViewports(1,&active);
            bind(sceneRtv.Get(),nullptr);observeSpatialV2(&pass,output.Get());
            ctx->RSSetViewports(1,&vp);bind(outRtv.Get(),nullptr);
        };
        prior(1);if(apply()!=5||s)return 58;
        prior(0);
        auto bad=d;bad.Width=w-1;bad.Height=h;
        ComPtr<ID3D11Texture2D> shortDepth;
        HR(device->CreateTexture2D(&bad,nullptr,&shortDepth));
        if(replaceSpatialV5(&s,path,shortDepth.Get(),v.Get(),output.Get(),w,h,1,0,0,&pass,&probe,1)!=3||s)return 63;
        vp.Width--;ctx->RSSetViewports(1,&vp);
        if(apply()!=3||s)return 64;
        vp.Width++;
        prior(0);bind(outRtv.Get(),unrelated.Get());if(apply()!=5||s)return 59;
        observeSpatialV2(&pass,nullptr);bind(outRtv.Get(),nullptr);
        if(apply()!=5||s)return 60;
        for(int slot:{-1,0,5}){
            prior(0);
            if(slot>=0)bind(outRtv.Get(),first.Get(),slot);
            ctx->ClearRenderTargetView(outRtv.Get(),green);
            auto start=GetTickCount64();
            while((rc=apply())!=0){
                if(rc<0||rc>2||GetTickCount64()-start>20000){printf("padded rc=%d\n",rc);return 61;}
                Sleep(5);
            }
            auto color=pixel();
            if((color&255)<150||((color>>8)&255)>80||s->prevW!=w||s->prevH!=h)return 62;
            printf("PASS #4 padded %ux%u PS=%d scene=%08x\n",w,h,slot,color);
        }
        observeSpatialV2(&pass,nullptr);closeXe(s);Sleep(150);
        return 0;
    }
    if(apply()!=5||s||pixel()!=0xff00ff00)return 43; // verified game image only
    vp.Width--;ctx->RSSetViewports(1,&vp);
    if(apply()!=3||s||!probe.reason||strcmp(probe.reason,"viewport"))return 44;
    vp.Width++;ctx->RSSetViewports(1,&vp);
    if(replaceSpatialV3(&s,path,z.Get(),v.Get(),output.Get(),w-1,h,1,0,0,&pass)!=3||s)return 45;
    ComPtr<ID3D11Texture2D> multiDepth,multiMotion;
    d.MipLevels=2;
    HR(device->CreateTexture2D(&d,nullptr,&multiDepth));
    d.Format=DXGI_FORMAT_R16G16_FLOAT;d.BindFlags=D3D11_BIND_RENDER_TARGET;
    HR(device->CreateTexture2D(&d,nullptr,&multiMotion));
    if(replaceSpatialV3(&s,path,multiDepth.Get(),v.Get(),output.Get(),w,h,1,0,0,&pass)!=3||
       replaceSpatialV3(&s,path,z.Get(),multiMotion.Get(),output.Get(),w,h,1,0,0,&pass)!=3||s)return 50;
    bind(outRtv.Get(),first.Get(),2); // plausible size but not the preceding target
    if(apply()!=5||s||pixel()!=0xff00ff00)return 51;
    observeSpatialV2(&pass,nullptr);bind(outRtv.Get(),second.Get());
    if(pass.target||pass.input||apply()!=5||s||pixel()!=0xff00ff00||!probe.reason||strcmp(probe.reason,"verified game frame"))return 46;
    if(replaceSpatialV3(&s,path,z.Get(),v.Get(),output.Get(),w,h,1,0,0,&pass)!=5||s)return 52;
    vp.TopLeftX=1;ctx->RSSetViewports(1,&vp);
    if(apply()!=3||s||!probe.reason||strcmp(probe.reason,"viewport"))return 53;
    vp.TopLeftX=0;ctx->RSSetViewports(1,&vp);
    if(replaceSpatialV2(&s,path,z.Get(),v.Get(),output.Get(),w,h,1,0,0)!=3||s)return 47;
    puts("PASS #4 unmatched source, output, viewport, frame reset and V2 fallback");
    for(int mode=0;mode<6;mode++){
        if(mode==0){bind(midRtv.Get(),first.Get());observeSpatialV2(&pass,output.Get());bind(outRtv.Get(),second.Get());}
        if(mode==1){bind(sceneRtv.Get(),nullptr);observeSpatialV2(&pass,output.Get());bind(outRtv.Get(),first.Get(),5);}
        if(mode==2)bind(outRtv.Get(),first.Get());
        if(mode==3){bind(midRtv.Get(),first.Get());observeSpatialV2(&pass,output.Get());bind(outRtv.Get(),second.Get(),4);}
        if(mode==4||mode==5){
            bool twoStage=mode==4;
            bind(twoStage?midRtv.Get():sceneRtv.Get(),twoStage?first.Get():nullptr);
            observeSpatialV2(&pass,output.Get());
            bind(outRtv.Get(),unrelated.Get());
            auto matched=twoStage?second.Get():first.Get();
            ctx->PSSetShaderResources(twoStage?4:7,1,&matched);
        }
        ctx->ClearRenderTargetView(outRtv.Get(),green);
        auto start=GetTickCount64();
        for(;;){
            int rc=apply();if(!rc)break;
            if(rc<0||rc>2||GetTickCount64()-start>20000){printf("spatial mode=%d rc=%d\n",mode,rc);return 48;}
            Sleep(5);
        }
        if((mode==4&&probe.slot!=4)||(mode==5&&probe.slot!=7))return 54;
        auto color=pixel();
        if((color&255)<150||((color>>8)&255)>80||s->prevW!=w||s->prevH!=h)return 49;
        observeSpatialV2(&pass,nullptr);
        printf("PASS #4 mode=%d %ux%u -> %ux%u scene readback=%08x\n",mode,w,h,W,H,color);
    }
    closeXe(s);Sleep(150);
    return 0;
}
