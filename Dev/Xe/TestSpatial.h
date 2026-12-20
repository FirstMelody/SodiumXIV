#pragma once
// #4: replay the initial portrait report and both scaled landscape reports.
// Feed deliberately different colours through the scene, upscale and final
// passes. Only the red, low-resolution source may reach the XeSS history.
static int testSpatialInputs(ID3D11Device* device,ID3D11DeviceContext* ctx,UINT W,UINT H,UINT w,UINT h,bool padded=false,bool trail=false){
    wchar_t path[MAX_PATH];GetFullPathNameW(L"bin\\libxess.dll",MAX_PATH,path,nullptr);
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
            if(mode>=8){unbind();resume(w);}else finish(current,w);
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
