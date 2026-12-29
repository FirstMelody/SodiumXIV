#pragma once
#include "PixelPack.h"
// Tests only. Shipped code uses STEP with a fixed number.
#define CHECK(x) do { auto rc_=(x); if(rc_!=0){error=(unsigned)rc_;return -__LINE__;} }while(0)

static int testPlateFormat(ID3D11Device* dev,ID3D11DeviceContext* ctx,DXGI_FORMAT format){
    unsigned error{};
    const auto layer=format==DXGI_FORMAT_R10G10B10A2_UNORM?DXGI_FORMAT_R16G16B16A16_FLOAT:format;
    constexpr int W=128,H=64;
    Surface set[6];
    D3D11_TEXTURE2D_DESC d{};
    d.Width=W;d.Height=H;d.ArraySize=d.MipLevels=d.SampleDesc.Count=1;
    d.BindFlags=D3D11_BIND_UNORDERED_ACCESS|D3D11_BIND_SHADER_RESOURCE;
    ComPtr<ID3D11Texture2D> read[6];
    for(int i:{0,2,3,5}){
        d.Format=i==2?DXGI_FORMAT_R16G16_FLOAT:i==3?layer:format;
        CHECK(dev->CreateTexture2D(&d,nullptr,&set[i].image));
        CHECK(dev->CreateUnorderedAccessView(set[i].image.Get(),nullptr,&set[i].uav));
        auto s=d;s.Usage=D3D11_USAGE_STAGING;s.BindFlags=0;s.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
        CHECK(dev->CreateTexture2D(&s,nullptr,&read[i]));
    }
    CHECK(dev->CreateShaderResourceView(set[0].image.Get(),nullptr,&set[0].finalView));
    auto pixel=[&](int i,int x,int y)->UINT{
        ctx->CopyResource(read[i].Get(),set[i].image.Get());
        D3D11_MAPPED_SUBRESOURCE m{};
        if(FAILED(ctx->Map(read[i].Get(),0,D3D11_MAP_READ,0,&m)))return ~0u;
        const auto row=static_cast<char*>(m.pData)+m.RowPitch*y;
        const UINT value=i==3&&layer!=format?packedPixel(reinterpret_cast<UINT64*>(row)[x]):reinterpret_cast<UINT*>(row)[x];
        ctx->Unmap(read[i].Get(),0);return value;
    };
    if(format==DXGI_FORMAT_R8G8B8A8_UNORM){
        WorldGuides guides;
        auto shader=WorldGuides::compile(dev);
        if(!shader)return 230;
        auto desc=d;
        desc.BindFlags=D3D11_BIND_RENDER_TARGET;
        ComPtr<ID3D11Texture2D> back;
        ComPtr<ID3D11RenderTargetView> target,old;
        ComPtr<ID3D11DepthStencilView> depth;
        CHECK(dev->CreateTexture2D(&desc,nullptr,&back));
        CHECK(dev->CreateRenderTargetView(back.Get(),nullptr,&target));
        ctx->OMGetRenderTargets(1,&old,&depth);
        ctx->OMSetRenderTargets(1,target.GetAddressOf(),nullptr);
        auto mark=[&](bool begin){return guides.mark(dev,ctx,back.Get(),W,H,begin);};
        if(mark(false)||guides.take())return 231;
        if(!mark(true)||guides.take())return 232;
        if(!mark(true)||mark(true)||mark(false)||guides.take())return 233;
        if(guides.mark(dev,ctx,set[0].image.Get(),W,H,true)||guides.take())return 234;
        if(guides.mark(dev,ctx,back.Get(),W-1,H,true)||guides.take())return 235;
        constexpr UINT scene=0xff202020,stroke=0xffed812a,edge=0xff53482a,hud=0xff4040bb;
        UINT data[W*H];
        for(int x:{10,19,28,37}){
            guides.reset();
            std::fill_n(data,W*H,scene);
            ctx->UpdateSubresource(set[5].image.Get(),0,nullptr,data,W*4,0);
            data[2*W+x]=hud; // earlier overlay
            ctx->UpdateSubresource(back.Get(),0,nullptr,data,W*4,0);
            if(!mark(true))return 236;
            for(int y=0;y<H;y++){data[y*W+x]=stroke;data[y*W+x+1]=edge;}
            ctx->UpdateSubresource(back.Get(),0,nullptr,data,W*4,0);
            if(!mark(false)||guides.take()!=layers::bufferId(back.Get())||guides.take())return 237;
            data[3*W+x]=data[4*W+100]=hud; // later window and fixed toolbar
            ctx->UpdateSubresource(set[0].image.Get(),0,nullptr,data,W*4,0);
            for(auto& p:data)if(p==scene)p=0;
            ctx->UpdateSubresource(set[3].image.Get(),0,nullptr,data,W*4,0);
            std::fill_n(data,W*H,0x3c003800u);
            ctx->UpdateSubresource(set[2].image.Get(),0,nullptr,data,W*4,0);
            if(!guides.apply(dev,ctx,set,shader.Get(),(x/9)%3))return 238;
            if(pixel(5,x,1)!=stroke||pixel(5,x+1,1)!=edge||pixel(3,x,1)||pixel(3,x+1,1))return 239;
            if(pixel(5,x,2)!=scene||pixel(3,x,2)!=stroke||pixel(5,x,3)!=scene||pixel(3,x,3)!=hud)return 240;
            if(pixel(3,100,4)!=hud||pixel(5,100,4)!=scene||pixel(0,x,1)!=stroke||
               pixel(2,x,1)!=0x3c003800u||pixel(5,x-9,1)!=scene)return 241;
        }
        if(!mark(true))return 242;
        guides.reset();
        if(mark(false)||guides.take())return 243;
        for(int i=0;i<120;++i)guides.reset();
        if(guides.scratch.image[0]||guides.scratch.commands[0])return 244;
        ctx->OMSetRenderTargets(1,old.GetAddressOf(),depth.Get());
        puts("PASS: world guides, moving lines, AA, early/late HUD, real colour, MV, invalid pairs, idle release");
    }
    PlateMotion plates;
    auto shader=PlateMotion::compile(dev);
    if(!shader)return 226;
    const auto cached=std::chrono::steady_clock::now();
    if(!PlateMotion::compile(dev))return 227;
    const double again=std::chrono::duration<double,std::milli>(std::chrono::steady_clock::now()-cached).count();
    printf("cached nameplate shader %.2f ms\n",again);
    if(again>50)return 228;
    const bool ten=format==DXGI_FORMAT_R10G10B10A2_UNORM;
    const UINT text=ten?(0xc0000000u|(129u<<20)|(513u<<10)|1019u):0xff2080ffu,ui=ten?0xc00ffc00u:0xff00ff00u;
    auto run=[&](int x,int count=1,bool cut=false,bool allow=true,int mode=0){
        PlateMotion::Box b[]={{x,8,48,20,1},{x+10+(mode==6),10,48,20,2}};
        plates.set(b,count);
        UINT data[W*H]{};
        int dx=mode==7||mode==11,dy=mode==7;
        for(int y=10;y<=14;y++)data[(y+dy)*W+x+2+dx]=data[(y+dy)*W+x+3+dx]=text;
        if(count==2)for(int y=18;y<=22;y++)data[y*W+x+52]=data[y*W+x+53]=text;
        data[12*W+100]=ui; // static HUD outside the plate
        if(mode==1)data[12*W+44]=data[12*W+36]=ui;
        if(mode==2)data[12*W+x+2]=0x80102880; // translucent edge
        if(mode==3)for(int y=10;y<=12;y++)data[y*W+x+3]=0; // partial occlusion
        if(mode==4)data[12*W+x+2]=0xff99ffff; // changing stroke color
        if(mode==5)data[12*W+x]=text; // clipped
        if(mode==8)data[12*W+x+4]=0x80102880; // premultiplied edge
        if(mode==9)for(int y=10;y<=14;y++)data[y*W+x+2]=data[y*W+x+3]=0x80102880;
        if(mode==12||mode==14)for(int y=mode==12?5:0;y<10;y++)data[y*W+x+2]=data[y*W+x+3]=text;
        if(mode==13)data[12*W+x+47]=ui; // unrelated ink in the outer click margin
        if(mode==15)data[12*W+x+4]=0x01000001; // new, barely visible AA against a previously empty pixel
        uploadPixels(ctx,set[3].image.Get(),nullptr,data,W*4);
        if(mode==8)data[12*W+x+4]=0xff7060a2; // actual edge over a coloured background
        uploadPixels(ctx,set[0].image.Get(),nullptr,data,W*4);
        float zero[4]{};
        for(auto i:{2,5})ctx->ClearUnorderedAccessViewFloat(set[i].uav.Get(),zero);
        if(mode==10)plates.apply(dev,ctx,set,W,H,85,42,-85,42,allow,cut,shader.Get(),0);
        else plates.apply(dev,ctx,set,W,H,W/2,H/2,W/2,H/2,allow,cut,shader.Get(),0);
    };
    auto warm=[&](int x,int count=1,int mode=0){
        run(x-4,count,true,true,mode);run(x-2,count,false,true,mode);run(x,count,false,true,mode);
    };
    run(12);run(14);
    if(pixel(3,16,12)!=text||pixel(5,16,12)||pixel(2,8,6))return 233; // no one-frame handoff
    run(16);
    if(pixel(3,18,12)!=text||pixel(5,18,12)!=text||!pixel(2,9,6))return 234; // seed, retain UI
    run(24);
    if(plates.failed||plates.moved!=1||pixel(5,26,12)!=text||pixel(3,26,12)!=0||
       pixel(2,13,6)!=0xac00||pixel(3,100,12)!=ui||pixel(2,50,6)!=0||pixel(0,26,12)!=text)return 201;
    for(int mode:{1,2,3,5}){
        warm(16,1,mode==1?1:0);run(24,1,false,true,mode);
        if(pixel(5,26,11)!=0||pixel(3,26,11)!=text||pixel(2,13,5)!=0)return 209;
    }
    warm(16);run(24,1,false,true,4);
    if(pixel(5,26,12)!=0xff99ffff||pixel(3,26,12)!=0||pixel(5,27,12)!=text)return 210;
    run(32,2);if(plates.moved||pixel(3,34,12)!=text)return 202;
    run(40);if(plates.moved)return 203;
    run(48,1,true);if(plates.moved)return 204;
    run(56,1,false,false);run(64);if(plates.moved)return 205;
    run(48,0);run(40);if(plates.moved)return 206;
    warm(23);run(24);
    if(pixel(5,26,12)!=text||pixel(3,26,12)!=0||pixel(2,13,6)!=0xa000||
       pixel(3,100,12)!=ui)return 208; // one output pixel, -1/128 in the MV
    plates.set(nullptr,-1);
    // Read actual layer ownership across two asynchronous vote batches.
    for(int i=0;i<64;i++){
        int x=24+(i%2)*8;
        run(x);
        if(pixel(3,x+2,12)!=(i<3?text:0)||pixel(5,x+2,12)!=(i<2?0:text)||
           (pixel(2,(x+2)/2,6)!=0)!=(i>=2))return 211;
    }
    plates.poll(ctx);
    if(plates.pending||plates.usePrevious||!plates.settled)return 219;
    if(!ten){
        warm(16,1,8);run(24,1,false,true,8);
        if(pixel(5,28,12)!=0xff7060a2||pixel(3,28,12)||pixel(0,28,12)!=0xff7060a2||
           pixel(2,14,6)!=0xac00||pixel(5,26,12)!=text)return 220;
        warm(16,1,9);run(24,1,false,true,9);
        if(pixel(5,26,12)||pixel(3,26,12)!=0x80102880||pixel(2,13,6))return 221;
        warm(16);run(24);
        for(int i=0;i<10;i++){
            int x=24+(i%2?0:8);
            run(x,1,false,true,i%2?0:15);
            if(pixel(3,x+2,12)||pixel(5,x+2,12)!=text||!pixel(2,(x+2)/2,6))return 260;
        }
    }
    warm(16);run(24,1,false,true,7);
    if(pixel(5,27,12)!=text||pixel(2,13,6)!=0xa400ac80)return 222;
    warm(16,1,7);run(17);
    if(pixel(5,19,12)!=text||pixel(2,9,6)!=0x24000000)return 223;
    run(16,1,true,true,11);run(17); // the box moved, the text did not
    if(pixel(5,19,12)||pixel(3,19,12)!=text||pixel(2,9,6))return 227;
    warm(16);run(24,1,false,true,10);
    if(pixel(5,26,12)!=text||pixel(2,17,7)!=0x2c00||pixel(2,19,7))return 224;
    warm(16,2);run(24,2);
    if(plates.moved!=1||pixel(5,26,12)!=text||pixel(5,76,19)!=text)return 212;
    run(32,2,false,true,6);
    if(plates.moved||pixel(3,34,12)!=text||pixel(3,84,19)!=text)return 213;
    warm(16,1,12);
    for(int i=0;i<16;i++){
        int x=17+i/2;
        run(x,1,false,true,12); // alternating one-pixel motion and rounding plateaus
        if(pixel(5,x+2,5)!=text||pixel(5,x+2,12)!=text||pixel(3,x+2,12)||
           pixel(3,x+2,5)||pixel(2,(x+2)/2,6)!=(i%2?0:0xa000))return 235;
    }
    run(24,1,false,true,12);run(24,1,false,true,12);
    if(plates.moved||pixel(3,26,12)!=text||pixel(5,26,5))return 236; // prolonged stop
    warm(16,1,13);run(24,1,false,true,13);
    if(pixel(5,26,12)!=text||pixel(3,71,12)!=ui||pixel(5,71,12))return 237;
    warm(16,1,14);run(24,1,false,true,14);
    if(pixel(5,26,12)||pixel(3,26,12)!=text||pixel(2,13,6))return 238; // no true outer edge
    // Repeated single good comparisons between occlusions must never
    // transfer a label. Then recover, even after a missed frame.
    run(16,1,true);
    for(int i=0;i<18;i++){
        int x=17+i;
        run(x,1,false,true,i%3==1?3:0);
        if(pixel(5,x+2,12)||pixel(3,x+2,12)!=text||pixel(2,(x+2)/2,6))return 239;
    }
    run(35);run(36);run(37);
    if(pixel(5,39,12)!=text||pixel(3,39,12))return 240;
    run(38,0);run(39);run(40);
    if(pixel(5,42,12)||pixel(3,42,12)!=text)return 241;
    // Swap draw order every frame. Only the first label has a continuous
    // history, even when both commands happen to use the same group index.
    for(int i=0;i<8;i++){
        int x=10+i;
        PlateMotion::Box b[]={{x,8,24,16,1},{x+64,8,24,16,UINT(i/2+2)}};
        UINT data[W*H]{};
        for(int y=11;y<=16;y++)for(int dx:{4,5,68,69})data[y*W+x+dx]=text;
        for(int s:{0,3})uploadPixels(ctx,set[s].image.Get(),nullptr,data,W*4);
        float zero[4]{};
        for(int s:{2,5})ctx->ClearUnorderedAccessViewFloat(set[s].uav.Get(),zero);
        if(i&1)std::swap(b[0],b[1]);
        plates.set(b,2);
        plates.apply(dev,ctx,set,W,H,W,H,W,H,true,i==0,shader.Get(),0);
        if(pixel(3,x+4,12)!=(i<3?text:0)||pixel(3,x+68,12)!=text||pixel(5,x+68,12))return 242;
    }
    // Two adjacent click boxes leave no spare horizontal MV cells. They
    // still have enough vertical space to include a tall title. Different
    // speeds must never write into the other label's vectors.
    for(int i=0;i<7;i++){
        int x=16+i,x2=x+34+i;
        PlateMotion::Box b[]={{x,10,32,18,1},{x2,10,32,18,2}};
        UINT data[W*H]{};
        for(int y=3;y<=16;y++)for(int sx:{x+10,x+11,x2+10,x2+11})data[y*W+sx]=text;
        for(int s:{0,3})uploadPixels(ctx,set[s].image.Get(),nullptr,data,W*4);
        float zero[4]{};
        for(int s:{2,5})ctx->ClearUnorderedAccessViewFloat(set[s].uav.Get(),zero);
        plates.set(b,2);
        plates.apply(dev,ctx,set,W,H,W/2,H/2,W/2,H/2,true,i==0,shader.Get(),0);
        if(i>=3&&(pixel(3,x+10,3)||pixel(5,x+10,3)!=text||pixel(5,x2+10,3)!=text||
           pixel(2,(x+10)/2,2)!=0xa000||pixel(2,(x2+10)/2,2)!=0xa400||pixel(2,(x+32)/2,2)))return 243;
    }
    puts("PASS: adjacent tall titles with independent motion and per-side clearance");
    // A tall title and a wide side icon are part of the same moving mask.
    // Increase the pan speed, then reverse it. A stationary HUD element just
    // outside the clear perimeter must not acquire the label's motion.
    plates.set(nullptr,-1);
    for(int i=0;i<16;i++){
        constexpr int path[]={31,33,35,37,39,45,51,57,63,69,75,69,63,57,51,45};
        int x=path[i];
        PlateMotion::Box b{x,30,42,22,1};
        UINT data[W*H]{};
        for(int y=7;y<46;y++)for(int k=4;k<8;k++)data[y*W+x+k]=text;
        for(int y=36;y<42;y++)for(int k=-23;k<32;k++)data[y*W+x+k]=text;
        for(int y=0;y<4;y++)for(int k=0;k<W;k++)data[y*W+k]=ui;
        for(int s:{0,3})uploadPixels(ctx,set[s].image.Get(),nullptr,data,W*4);
        float zero[4]{};
        for(int s:{2,5})ctx->ClearUnorderedAccessViewFloat(set[s].uav.Get(),zero);
        plates.set(&b,1);
        plates.apply(dev,ctx,set,W,H,W/2,H/2,W/2,H/2,true,false,shader.Get(),0);
        if(i>=3){
            if(pixel(3,x+4,7)||pixel(3,x-23,37)||pixel(5,x+4,7)!=text||
               pixel(5,x-23,37)!=text||!pixel(2,(x-23)/2,18))return 254;
            if(pixel(3,x+4,3)!=ui||pixel(5,x+4,3)||pixel(2,(x+4)/2,1))return 255;
        }
    }
    puts("PASS: complete title and side icon while accelerating and reversing past fixed HUD");
    // A transient overlay grazes the hit target on alternate frames. The
    // label must stay on one timeline if both frames have a clear gap. No
    // ink along the gap may be discarded when the overlay touches the text.
    for(int mode=0;mode<2;mode++)for(int i=0;i<10;i++){
        int x=20+i;
        PlateMotion::Box b{x,8,66,36,1};
        UINT data[W*H]{};
        for(int y=13;y<35;y++)for(int dx:{8,9,10,18,19,20,47,48,49})data[y*W+x+dx]=text;
        if(i%2)for(int y=15;y<20;y++)for(int dx=mode?50:60;dx<68;dx++)data[y*W+x+dx]=ui;
        for(int s:{0,3})uploadPixels(ctx,set[s].image.Get(),nullptr,data,W*4);
        float zero[4]{};
        for(int s:{2,5})ctx->ClearUnorderedAccessViewFloat(set[s].uav.Get(),zero);
        plates.set(&b,1);
        plates.apply(dev,ctx,set,W,H,W/2,H/2,W/2,H/2,true,i==0,shader.Get(),0);
        if(i>=3){
            if(pixel(5,x+49,17)!=(mode?0:text)||pixel(3,x+49,17)!=(mode?text:0))return 256+mode;
            if(pixel(3,x+62,17)!=(i%2?ui:0)||pixel(5,x+62,17)||pixel(2,(x+62)/2,8))return 258;
        }
    }
    // The two neighbouring names are only two pixels apart. One clear
    // column on each side is a read-only guard, never a second MV writer.
    for(int i=0;i<8;i++){
        int x=12+i;
        PlateMotion::Box pair[]={{x,10,36,22,1},{x+38,10,36,22,2}};
        UINT data[W*H]{};
        for(int y=12;y<26;y++)for(int dx:{32,33,34,35,38,39,40,41})data[y*W+x+dx]=text;
        for(int s:{0,3})uploadPixels(ctx,set[s].image.Get(),nullptr,data,W*4);
        float zero[4]{};
        for(int s:{2,5})ctx->ClearUnorderedAccessViewFloat(set[s].uav.Get(),zero);
        plates.set(pair,2);
        plates.apply(dev,ctx,set,W,H,W/2,H/2,W/2,H/2,true,i==0,shader.Get(),0);
        if(i>=3&&(pixel(5,x+35,13)!=text||pixel(5,x+38,13)!=text||
           pixel(3,x+35,13)||pixel(3,x+38,13)||pixel(5,x+36,13)||pixel(5,x+37,13)))return 259;
    }
    puts("PASS: detached overlay, touching overlay veto and adjacent read-only borders");
    // A one-pixel stroke crosses a fractional render grid at low base FPS.
    // Sample all texels used to reconstruct its motion at the display pixel
    // centre. No background motion should leak into the stroke between steps.
    for(int i=0;i<20;i++){
        constexpr int rw=85,rh=42;
        int x=12+i*3;
        PlateMotion::Box b{x,9,40,32,1};
        UINT data[W*H]{};
        for(int y=15;y<34;y++)data[y*W+x+9]=text;
        for(int y=15;y<34;y++)data[y*W+x+41]=ui;
        for(int s:{0,3})uploadPixels(ctx,set[s].image.Get(),nullptr,data,W*4);
        float zero[4]{};
        for(int s:{2,5})ctx->ClearUnorderedAccessViewFloat(set[s].uav.Get(),zero);
        plates.set(&b,1);
        plates.apply(dev,ctx,set,W,H,rw,rh,rw,rh,true,i==0,shader.Get(),0);
        if(i<3)continue;
        int left=((2*(x+9)+1)*rw-W)/(2*W),top=((2*15+1)*rh-H)/(2*H);
        for(int y=top;y<=top+1;y++)for(int r=left;r<=left+1;r++)
            if(pixel(2,r,y)!=0xa600)return 261; // -3 / 128, including the tip of the stroke
        if(pixel(2,left-2,top)||pixel(2,left+3,top)||pixel(2,(x+41)*rw/W,top)||
           pixel(3,x+41,15)!=ui||pixel(5,x+41,15)||pixel(5,x+8,15)||pixel(3,x+9,15))return 262;
    }
    puts("PASS: alternating faint outline and fractional motion at single-pixel stroke tips");
    // A binary difference mask may gain or lose just the outside pixel
    // of a stroke. An isolated mark on that same boundary is not a stroke.
    for(int i=0;i<14;i++){
        int x=16+i*3;
        PlateMotion::Box b{x,8,38,26,1};
        UINT data[W*H]{};
        for(int y=14;y<=28;y++)for(int dx:{1,2,9,10,11,16,17,18})data[y*W+x+dx]=text;
        bool outline=i%2||i==6; // include several successive edge hits
        if(outline)data[(i==13?10:18)*W+x]=text;
        for(int s:{0,3})uploadPixels(ctx,set[s].image.Get(),nullptr,data,W*4);
        float zero[4]{};
        for(int s:{2,5})ctx->ClearUnorderedAccessViewFloat(set[s].uav.Get(),zero);
        plates.set(&b,1);
        plates.apply(dev,ctx,set,W,H,W,H,W,H,true,i==0,shader.Get(),0);
        if(i>=3&&i<13&&(pixel(3,x+9,15)||pixel(5,x+9,15)!=text||
           pixel(3,x,18)||pixel(5,x,18)!=(outline?text:0)))return 263;
        if(i==13&&(pixel(3,x+9,15)!=text||pixel(5,x+9,15)||pixel(2,x+9,15)))return 264;
    }
    // Only the extra five-pixel click margins overlap. Two names change
    // relative speed and draw order while sharing a row, then actually touch.
    for(int i=0;i<16;i++){
        int x=9+i*2,x2=x+29+(i%5);
        PlateMotion::Box pair[]={{x,8,34,28,1},{x2,8,34,28,2}};
        UINT data[W*H]{};
        for(int y=14;y<=28;y++){
            for(int dx:{8,9,24,25})data[y*W+x+dx]=data[y*W+x2+dx]=text;
            if(i==15)for(int k=x+25;k<x2+8;k++)data[y*W+k]=text;
        }
        for(int s:{0,3})uploadPixels(ctx,set[s].image.Get(),nullptr,data,W*4);
        float zero[4]{};
        for(int s:{2,5})ctx->ClearUnorderedAccessViewFloat(set[s].uav.Get(),zero);
        if(i%2)std::swap(pair[0],pair[1]);
        plates.set(pair,2);
        plates.apply(dev,ctx,set,W,H,W/2,H/2,W/2,H/2,true,i==0,shader.Get(),0);
        if(i>=3&&i<15&&(plates.moved!=2||pixel(3,x+24,15)||pixel(3,x2+8,15)||
           pixel(5,x+24,15)!=text||pixel(5,x2+8,15)!=text||pixel(2,(x+24)/2,7)!=0xa400||
           pixel(2,(x2+8)/2,7)!=(i%5?0xa600:0x2400)))return 265;
        if(i==15&&(pixel(3,x+24,15)!=text||pixel(3,x2+8,15)!=text||
           pixel(5,x+24,15)||pixel(5,x2+8,15)))return 266;
    }
    puts("PASS: single edge pixel, detached ink veto, overlapping margins and true contact");
    // The hit target is wider than the name. A fixed panel covers the left
    // margin, separated from the moving ink by a clear gap in both frames.
    // Fractional rounding on alternating frames also changes the outline.
    for(int mode=0;mode<4;mode++)for(int i=0;i<8;i++){
        int x=18+i,offset=mode==1||mode==2?i%2:0;
        PlateMotion::Box b{x,9,70,28,1};
        UINT data[W*H]{};
        for(int y=13;y<29;y++){
            for(int dx:{18,19,20,26,27,28,37,38,39})data[y*W+x+dx+offset]=text;
            if(mode!=1)for(int k=0;k<28;k++)data[y*W+k]=ui;
            if(mode==3)for(int k=28;k<=x+18;k++)data[y*W+k]=ui; // no clear gap
        }
        if(offset)data[13*W+x+21+offset]=text;
        for(int s:{0,3})uploadPixels(ctx,set[s].image.Get(),nullptr,data,W*4);
        float zero[4]{};
        for(int s:{2,5})ctx->ClearUnorderedAccessViewFloat(set[s].uav.Get(),zero);
        plates.set(&b,1);
        plates.apply(dev,ctx,set,W,H,W,H,W,H,true,i==0,shader.Get(),0);
        if(pixel(3,27,14)!=(mode==1?0:ui)||pixel(5,27,14)||pixel(2,27,14))return 244;
        if(i>=6){
            const int p=x+26+offset;
            if(mode==3){
                if(pixel(5,p,14)||pixel(3,p,14)!=text||pixel(2,p,14))return 245;
            }else if(pixel(5,p,14)!=text||pixel(3,p,14)||
                     pixel(2,p,14)!=(mode==0?0xa000:offset?0xa400:0))return 246+mode;
        }
    }
    puts("PASS: fixed panel separated from moving text, changing outline and one-pixel rounding");
    // Same source frames and changing camera velocity. Only the click-box
    // callback gets ahead of the image, then returns to being synchronous.
    plates.set(nullptr,-1);
    for(int i=0;i<128;i++){
        constexpr int paths[]={14,17,24,29,21};
        int x=paths[i%5], ink=paths[(i+(i<64?4:0))%5]+22;
        PlateMotion::Box b{x,8,64,24,1};
        UINT data[W*H]{};
        for(int y=11;y<=22;y++)for(int dx:{0,1,2,11,12,13})data[y*W+ink+dx]=text;
        for(int s:{0,3})uploadPixels(ctx,set[s].image.Get(),nullptr,data,W*4);
        float zero[4]{};
        for(int s:{2,5})ctx->ClearUnorderedAccessViewFloat(set[s].uav.Get(),zero);
        plates.set(&b,1);
        plates.apply(dev,ctx,set,W,H,W,H,W,H,true,false,shader.Get(),0);
        UINT layer=pixel(3,ink,15);
        if(i<32 && (layer!=text||pixel(5,ink,15)||pixel(2,ink,15)))return 251;
        if((i>=40&&i<64)||i>=104){
            if(plates.usePrevious!=(i<64)||layer||pixel(5,ink,15)!=text||!pixel(2,ink,15))return 252;
        }
        if(i==31||i==95){
            plates.poll(ctx);
            if(plates.pending||plates.usePrevious!=(i==31))return 253;
        }
    }
    plates.set(nullptr,-1);
    puts("PASS: one-update geometry lead, read-only comparison, recovery to synchronous draw");
    // A window with a translucent background covers all, half or just the
    // edge of a label. Text under the glass must never reach the HUD-less
    // image, where it would be warped beneath the window without its blur.
    for(int mode=0;mode<4;mode++)for(int i=0;i<12;i++){
        const int x=24+i*2;
        const int left=mode==0?0:mode==1?x+28:mode==2?x+50:96; // 96: the label moves in from outside
        PlateMotion::Box b{x,8,60,24,1};
        UINT layer[W*H]{},image[W*H]{};
        const UINT glass=ten?0xc4010040u:0x60101010u,shown=ten?0xc8020080u:0xff303030u;
        for(int y=12;y<=24;y++)for(int dx:{6,7,8,24,25,26,44,45,46,52,53})layer[y*W+x+dx]=image[y*W+x+dx]=text;
        for(int y=0;y<H;y++)for(int k=left;k<W;k++){
            const bool ink=image[y*W+k]==text;
            layer[y*W+k]=ink?(text&0x00ffffffu)|(ten?0xc0000000u:0xf0000000u):glass;
            image[y*W+k]=ink?text:shown;
        }
        uploadPixels(ctx,set[3].image.Get(),nullptr,layer,W*4);
        uploadPixels(ctx,set[0].image.Get(),nullptr,image,W*4);
        float zero[4]{};
        for(int s:{2,5})ctx->ClearUnorderedAccessViewFloat(set[s].uav.Get(),zero);
        plates.set(&b,1);
        plates.apply(dev,ctx,set,W,H,W,H,W,H,true,i==0,shader.Get(),0);
        for(int k=left;k<W;k+=1){
            if(pixel(5,k,16)||pixel(2,k,16)||pixel(3,k,16)!=layer[16*W+k]){
                printf("FAIL glass mode %d frame %d x %d\n",mode,i,k);return 270+mode;
            }
        }
    }
    plates.set(nullptr,-1);
    puts("PASS: label under translucent glass stays in the UI layer");
    puts("PASS: stable handoff, click-boundary recovery, short stalls, isolated matches and occlusion recovery");
    auto pair=[&](int x,int other,int y,bool cut){
        PlateMotion::Box b[]={{x,24,12,10,1},{other,y,12,10,2}};
        plates.set(b,2);
        plates.apply(dev,ctx,set,W,H,W,H,W,H,true,cut,shader.Get(),0);
        return plates.moved;
    };
    if(pair(16,40,24,true)||pair(40,16,24,false))return 228; // swap sides within a frame
    if(pair(16,40,38,true)||pair(40,16,38,false)!=2)return 229; // same paths on separate rows
    // Bounding sweeps overlap, but the labels are never close at the same time.
    if(PlateMotion::crosses({10,20,10,8,1},32,0,{34,20,10,8,2},{62,20,10,8,2},1))return 230;
    plates.apply(dev,ctx,set,W,H,W,H,W,H,true,false,shader.Get(),0);
    if(plates.moved||plates.lastCount||pair(16,40,38,false))return 231; // missed callback
    plates.set(nullptr,-1);
    if(plates.enabled||plates.constants||plates.cur.image||plates.prev.image||plates.cur.dispatch[0]||plates.prev.dispatch[0])return 207;
    // Full-size textures with far-apart and overlapping labels. Exercise
    // nonzero atlas offsets, stationary-history checks and the 4K copy budget.
    constexpr int w4=3840,h4=2160;
    auto copied=[&]{
        UINT pixels=0;
        for(int i=0;i<plates.prev.size;i++){
            auto b=plates.prev.regions[i].screen;
            pixels+=b.w*b.h;
        }
        return pixels;
    };
    Surface large[6];
    d.Width=w4;d.Height=h4;
    for(int i:{0,2,3,5}){
        d.Format=i==2?DXGI_FORMAT_R16G16_FLOAT:i==3?layer:format;
        CHECK(dev->CreateTexture2D(&d,nullptr,&large[i].image));
        CHECK(dev->CreateUnorderedAccessView(large[i].image.Get(),nullptr,&large[i].uav));
    }
    CHECK(dev->CreateShaderResourceView(large[0].image.Get(),nullptr,&large[0].finalView));
    auto at=[&](int x,int y){
        D3D11_BOX rect{UINT(x),UINT(y),0,UINT(x+1),UINT(y+1),1};
        ctx->CopySubresourceRegion(read[3].Get(),0,0,0,0,large[3].image.Get(),0,&rect);
        D3D11_MAPPED_SUBRESOURCE m{};
        if(FAILED(ctx->Map(read[3].Get(),0,D3D11_MAP_READ,0,&m)))return ~0u;
        UINT c=*static_cast<UINT*>(m.pData);
        ctx->Unmap(read[3].Get(),0);return c;
    };
    for(int i=0;i<=32;i++){
        int shift=(i%2)*12;
        PlateMotion::Box labels[]={{200+shift,200,128,36,1},{280+shift,200,128,36,2},
                                   {3400+shift,1800,160,40,3}};
        const float black[4]{};
        ctx->ClearUnorderedAccessViewFloat(large[3].uav.Get(),black);
        for(auto b:labels){
            UINT stroke[12]={text,text,text,text,text,text,text,text,text,text,text,text};
            D3D11_BOX rect{UINT(b.x+8),UINT(b.y+8),0,UINT(b.x+10),UINT(b.y+14),1};
            uploadPixels(ctx,large[3].image.Get(),&rect,stroke,8);
            uploadPixels(ctx,large[0].image.Get(),&rect,stroke,8);
        }
        plates.set(labels,3);
        plates.apply(dev,ctx,large,w4,h4,w4,h4,w4,h4,true,false,shader.Get(),0);
        if(plates.failed||plates.prev.size!=2||copied()>=55000||
           plates.width*plates.height>2048*1024||plates.moved!=(i?2:0))return 214;
    }
    if(at(208,208)||at(288,208)||at(3408,1808))return 215;
    puts("PASS: bounded 4K plate atlas and copy budget");
    PlateMotion::Box crowd[50];
    for(int i=0;i<50;i++)crowd[i]={50+i%10*350,100+i/10*380,160,40,UINT(i+1)};
    plates.set(crowd,50);
    plates.apply(dev,ctx,large,w4,h4,w4,h4,w4,h4,true,true,shader.Get(),0);
    if(plates.moved||plates.prev.size!=50||copied()>=2048*1024)return 216;
    for(auto& box:crowd)box.x+=100;
    plates.set(crowd,50);
    plates.apply(dev,ctx,large,w4,h4,w4,h4,w4,h4,true,false,shader.Get(),0);
    if(plates.moved)return 217; // old crop lacks stationary context
    for(auto& box:crowd)box.x+=100;
    plates.set(crowd,50);
    plates.apply(dev,ctx,large,w4,h4,w4,h4,w4,h4,true,false,shader.Get(),0);
    if(plates.moved!=50)return 232; // predicted history recovers on sustained motion
    puts("PASS: crossing, parallel motion, missing callback and 50 fast-moving plates");
    plates.set(nullptr,-1);
    if(plates.prev.image||plates.cur.image||plates.read||plates.tracking)return 218;
    printf("PASS: %s plates, exact colour, scaled MV, raster rounding, HUD, occlusion, overlap, cut and release\n",
        ten?"RGB10A2":"RGBA8");
    return 0;
}

// REST may copy RGB from an intermediate texture after finish_effects.
// Simulate that ordering with real D3D11 resources, without a third-party DLL.
static int testRestCapture(ID3D11Device* device,ID3D11DeviceContext* context){
    unsigned error{};
    Engine e;
    CHECK(context->QueryInterface(IID_PPV_ARGS(&e.ctx)));
    e.W=64;e.H=32;e.hasLayers=true;e.runtime=&e;e.gameContext=context;
    struct Commands{
        ID3D11DeviceContext* native{};
        virtual UINT64 getNative(){return reinterpret_cast<UINT64>(native);}
    } cmd,other;
    cmd.native=other.native=context;
    e.commands=&cmd;
    D3D11_TEXTURE2D_DESC d={e.W,e.H,1,1,DXGI_FORMAT_R8G8B8A8_UNORM,{1,0},D3D11_USAGE_DEFAULT,D3D11_BIND_RENDER_TARGET};
    ComPtr<ID3D11Texture2D> scene,temp,read;
    ComPtr<ID3D11RenderTargetView> target,aux;
    CHECK(device->CreateTexture2D(&d,nullptr,&scene));
    CHECK(device->CreateTexture2D(&d,nullptr,&temp));
    CHECK(device->CreateTexture2D(&d,nullptr,&e.input[5].image));
    CHECK(device->CreateRenderTargetView(scene.Get(),nullptr,&target));
    CHECK(device->CreateRenderTargetView(temp.Get(),nullptr,&aux));
    d.Usage=D3D11_USAGE_STAGING;d.BindFlags=0;d.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
    CHECK(device->CreateTexture2D(&d,nullptr,&read));
    auto finish=[&](ID3D11View* view){
        layers::beginEffects(&e,&cmd,UINT64(view),0);
        layers::finishEffects(&e,&cmd,UINT64(view),0);
    };
    const float red[]={1,0,0,1},green[]={0,1,0,1},blue[]={0,0,1,1};
    e.sceneSource=scene.Get();
    e.uiBegin();
    context->ClearRenderTargetView(aux.Get(),red);
    finish(aux.Get());
    if(e.restCommands||e.effectCopies||g_uiPhase)return 261;
    e.restLoaded=true;
    finish(aux.Get());
    if(e.restCommands!=&cmd||e.effectCopies||!g_uiPhase)return 262;
    context->ClearRenderTargetView(target.Get(),green);
    context->OMSetRenderTargets(1,target.GetAddressOf(),nullptr);
    layers::onDrawEvent(&other,3,1,0,0);
    if(e.effectCopies||!e.restCommands)return 263;
    layers::onDrawIndexedEvent(&cmd,3,1,0,0,0);
    context->ClearRenderTargetView(target.Get(),blue);
    layers::onDrawEvent(&cmd,3,1,0,0);
    if(e.restCommands||e.effectCopies!=1||g_uiPhase)return 264;
    context->CopyResource(read.Get(),e.sceneDestination());
    D3D11_MAPPED_SUBRESOURCE map{};
    CHECK(context->Map(read.Get(),0,D3D11_MAP_READ,0,&map));
    UINT pixel=*static_cast<UINT*>(map.pData);
    context->Unmap(read.Get(),0);
    if(pixel!=0xff00ff00)return 265;

    finish(aux.Get());
    context->OMSetRenderTargets(1,aux.GetAddressOf(),nullptr);
    layers::onDrawEvent(&cmd,3,1,0,0);
    if(e.restCommands||e.effectCopies!=1||g_uiPhase)return 266;
    context->OMSetRenderTargets(1,target.GetAddressOf(),nullptr);
    finish(aux.Get());
    e.uiAccepted=1;
    layers::onDrawEvent(&cmd,3,1,0,0);
    e.uiAccepted=0;
    if(e.restCommands||e.effectCopies!=1)return 267;
    finish(aux.Get());
    finish(target.Get());
    if(e.restCommands||e.effectCopies!=2||g_uiPhase)return 268;
    e.commands=nullptr; // overlay-only Present, command list learned from this effect
    finish(aux.Get());
    cmd.native=nullptr;
    layers::onDrawEvent(&cmd,3,1,0,0);
    cmd.native=context;
    if(e.restCommands||e.effectCopies!=2||g_uiPhase)return 270;
    finish(aux.Get());
    layers::onDrawEvent(&cmd,3,1,0,0);
    if(e.restCommands||e.effectCopies!=3||g_uiPhase)return 271;
    finish(aux.Get());
    e.closeEvents();
    layers::onDrawEvent(&cmd,3,1,0,0);
    context->OMSetRenderTargets(0,nullptr,nullptr);
    if(e.restCommands||e.effectCopies!=3||g_uiPhase)return 269;
    puts("PASS: REST alpha preservation, one-shot scene refresh, target and frame isolation");
    return 0;
}

static int testUiState(ID3D11Device* device,ID3D11DeviceContext* context,ID3D11RenderTargetView* target,UINT width,UINT height){
    if(int rc=testRestCapture(device,context))return rc;
    unsigned error{};
    Engine engine;
    CHECK(device->QueryInterface(IID_PPV_ARGS(&engine.a)));
    engine.W=width;engine.H=height;
    if(!engine.uiCreate())return 151;
    engine.uiOpen=true;
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width=256;desc.Height=2;desc.ArraySize=desc.MipLevels=desc.SampleDesc.Count=1;
    desc.Format=DXGI_FORMAT_R8G8B8A8_UNORM;
    desc.BindFlags=D3D11_BIND_UNORDERED_ACCESS|D3D11_BIND_SHADER_RESOURCE;
    ComPtr<ID3D11Texture2D> image,read;
    ComPtr<ID3D11UnorderedAccessView> output;
    ComPtr<ID3D11ShaderResourceView> alias;
    CHECK(device->CreateTexture2D(&desc,nullptr,&image));
    CHECK(device->CreateUnorderedAccessView(image.Get(),nullptr,&output));
    CHECK(device->CreateShaderResourceView(image.Get(),nullptr,&alias));
    D3D11_BLEND_DESC blend{};
    auto& rule=blend.RenderTarget[0];
    rule.BlendEnable=TRUE;rule.RenderTargetWriteMask=15;
    rule.SrcBlend=rule.SrcBlendAlpha=D3D11_BLEND_SRC_ALPHA;
    rule.DestBlend=rule.DestBlendAlpha=D3D11_BLEND_INV_SRC_ALPHA;
    rule.BlendOp=rule.BlendOpAlpha=D3D11_BLEND_OP_ADD;
    ComPtr<ID3D11BlendState> state;
    CHECK(device->CreateBlendState(&blend,&state));
    context->OMSetBlendState(state.Get(),nullptr,0x12345679);
    context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    for(UINT slot:{1u,engine.uiUavSlots-1}){
        context->OMSetRenderTargetsAndUnorderedAccessViews(1,&target,nullptr,slot,1,output.GetAddressOf(),nullptr);
        engine.uiUnsafe=false;
        engine.uiDraw(context,0,3,1,0,0,0);
        ComPtr<ID3D11UnorderedAccessView> bound;
        context->OMGetRenderTargetsAndUnorderedAccessViews(0,nullptr,nullptr,slot,1,&bound);
        if(!engine.uiUnsafe||engine.uiAccepted||bound!=output)return 152;
        context->OMSetRenderTargets(1,&target,nullptr);
    }
    D3D11_BUFFER_DESC bufferDesc{};bufferDesc.ByteWidth=256;bufferDesc.BindFlags=D3D11_BIND_STREAM_OUTPUT;
    ComPtr<ID3D11Buffer> stream;
    CHECK(device->CreateBuffer(&bufferDesc,nullptr,&stream));
    UINT offset{};
    context->SOSetTargets(1,stream.GetAddressOf(),&offset);
    engine.uiUnsafe=false;
    engine.uiDraw(context,0,3,1,0,0,0);
    ComPtr<ID3D11Buffer> saved;
    context->SOGetTargets(1,&saved);
    if(!engine.uiUnsafe||saved!=stream)return 153;
    context->SOSetTargets(0,nullptr,nullptr);
    const auto source=std::string(layers::straightAlpha)+R"(
        RWTexture2D<unorm float4> result:register(u0);
        [numthreads(256,1,1)] void main(uint3 pixel:SV_DispatchThreadID){
            float3 base=float3(64,192,0)/255;
            float3 finalRgb=lerp(base,float3(192,64,255)/255,pixel.x/255.0);
            result[pixel.xy]=encodeUi(base,finalRgb,pixel.x/255.0,pixel.y==1);
        })";
    ComPtr<ID3DBlob> code;
    ComPtr<ID3D11ComputeShader> shader;
    ComPtr<ID3D11DeviceContext> deferred;
    ComPtr<ID3D11CommandList> list;
    CHECK(D3DCompile(source.data(),source.size(),nullptr,nullptr,nullptr,"main","cs_5_0",0,0,&code,nullptr));
    CHECK(device->CreateComputeShader(code->GetBufferPointer(),code->GetBufferSize(),nullptr,&shader));
    CHECK(device->CreateDeferredContext(0,&deferred));
    deferred->CSSetShader(shader.Get(),nullptr,0);
    deferred->CSSetUnorderedAccessViews(0,1,output.GetAddressOf(),nullptr);
    deferred->Dispatch(1,2,1);
    CHECK(deferred->FinishCommandList(FALSE,&list));
    context->PSSetShaderResources(7,1,alias.GetAddressOf());
    context->ExecuteCommandList(list.Get(),TRUE);
    ComPtr<ID3D11ShaderResourceView> restored;
    context->PSGetShaderResources(7,1,&restored);
    if(alias!=restored)return 154;
    desc.BindFlags=0;desc.Usage=D3D11_USAGE_STAGING;desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
    CHECK(device->CreateTexture2D(&desc,nullptr,&read));
    context->CopyResource(read.Get(),image.Get());
    D3D11_MAPPED_SUBRESOURCE data{};
    CHECK(context->Map(read.Get(),0,D3D11_MAP_READ,0,&data));
    int errors{};
    for(int row=0;row<2;++row)for(int index=1;index<256;++index){
        auto pixel=static_cast<BYTE*>(data.pData)+row*data.RowPitch+4*index;
        float alpha=pixel[3]/255.f;
        if(abs(pixel[3]-index)>1)++errors;
        const int base[]={64,192,0},foreground[]={192,64,255};
        for(int channel=0;channel<3;++channel){
            float actual=base[channel]*(1-alpha)+pixel[channel]*(row?1.f:alpha);
            float expected=base[channel]+(foreground[channel]-base[channel])*index/255.f;
            if(std::abs(actual-expected)>1.01f||(row&&pixel[channel]>pixel[3]))++errors;
        }
    }
    context->Unmap(read.Get(),0);
    if(errors)return 155;
    Surface inputs[6];
    desc.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_UNORDERED_ACCESS;
    desc.Usage=D3D11_USAGE_DEFAULT;desc.CPUAccessFlags=0;
    for(int slot:{0,3,5}){
        CHECK(device->CreateTexture2D(&desc,nullptr,&inputs[slot].image));
        CHECK(device->CreateUnorderedAccessView(inputs[slot].image.Get(),nullptr,&inputs[slot].uav));
        const float zero[4]{};
        context->ClearUnorderedAccessViewFloat(inputs[slot].uav.Get(),zero);
    }
    ComPtr<ID3D11Buffer> params;
    bufferDesc.ByteWidth=32;bufferDesc.BindFlags=D3D11_BIND_CONSTANT_BUFFER;
    float constants[8]{0,0,1,.5f/255};D3D11_SUBRESOURCE_DATA init{constants};
    CHECK(device->CreateBuffer(&bufferDesc,&init,&params));
    layers::Coverage check;
    if(!check.init(device,inputs,inputs,params.Get(),nullptr,nullptr))return 170;
    for(int slot=0;slot<2;++slot){
        const float residual[4]{float(slot),0,0,0};
        context->ClearUnorderedAccessViewFloat(inputs[3].uav.Get(),residual);
        context->ExecuteCommandList(check.lists[0][slot].Get(),TRUE);
        CHECK(context->Map(check.read.Get(),0,D3D11_MAP_READ,0,&data));
        const auto sample=*static_cast<const layers::UiStats*>(data.pData);
        context->Unmap(check.read.Get(),0);
        if(sample.invalid!=slot*2304||sample.mismatch!=slot*2304||sample.changed||sample.faint)return 171;
    }
    printf("PASS: 2304 clean samples and 2304 injected alpha and reconstruction errors\n");
    {
        Engine probe;
        CHECK(context->QueryInterface(IID_PPV_ARGS(&probe.ctx)));
        probe.unified=probe.protection.active=true;
        auto& survey=probe.compositor.coverage;
        survey=check;
        probe.sampleCoverage(false,false);
        for(int i=1;i<=9;++i){
            // Synchronize only in the test. The bridge must still wait for
            // three submitted frames and consume each readback exactly once.
            if(survey.due!=probe.frame+3)return 182;
            CHECK(context->Map(survey.read.Get(),0,D3D11_MAP_READ,0,&data));
            context->Unmap(survey.read.Get(),0);
            if(i==4){
                const float clear[4]{};
                context->ClearUnorderedAccessViewFloat(inputs[3].uav.Get(),clear);
            }
            probe.frame+=2;
            probe.sampleCoverage(false,false);
            if(survey.due!=probe.frame+1)return 183;
            ++probe.frame;
            probe.sampleCoverage(false,false);
            if(probe.health.unsafe!=(i>=4&&i<9))return 184;
        }
        const auto failed=takeUiFailure(&probe);
        if(((failed>>16)&65535)!=2304||((failed>>32)&65535)!=2304||
           takeUiFailure(&probe)||uiSamples(&probe)!=(UINT64(1)<<63))return 185;
        puts("PASS: GPU UI fallback, five clean readbacks, trigger sample retained once");
    }
    inputs[4].image=inputs[0].image;
    layers::Coverage midpoint;
    if(!midpoint.init(device,inputs,nullptr,nullptr,nullptr,nullptr))return 174;
    const float white[4]{1,1,1,1};
    context->ClearUnorderedAccessViewFloat(inputs[0].uav.Get(),white);
    for(int slot=0;slot<2;++slot){
        if(slot)context->ClearUnorderedAccessViewFloat(inputs[3].uav.Get(),white);
        context->ExecuteCommandList(midpoint.lists[0][slot].Get(),TRUE);
        CHECK(context->Map(midpoint.read.Get(),0,D3D11_MAP_READ,0,&data));
        const auto sample=*static_cast<const layers::UiStats*>(data.pData);
        context->Unmap(midpoint.read.Get(),0);
        if(sample.changed!=2304||sample.mismatch!=(slot?0:2304))return 175;
    }
    printf("PASS: midpoint detects missing UI and accepts matching real and generated pixels\n");
    {
        // Two different luminance levels distinguish exposure from a
        // constant offset. Manual difference mode and explicit HUD alpha
        // must still copy the exact original even for a screen-wide change.
        layers::UiCompositor comp;
        std::atomic<unsigned> detail{};
        if(comp.init(device,deferred.Get(),inputs,nullptr,256,2,false,false,detail))return 186;
        const float base[4]{.4f,.8f,.2f,0},faded[4]{.2f,.4f,.1f,1},mid[4]{.6f,.6f,.6f,1};
        context->ClearUnorderedAccessViewFloat(inputs[5].uav.Get(),base);
        context->ClearUnorderedAccessViewFloat(inputs[0].uav.Get(),faded);
        const UINT black=0;
        const D3D11_BOX pixel{0,0,0,1,1,1};
        for(int slot:{0,5})context->UpdateSubresource(inputs[slot].image.Get(),0,&pixel,&black,4,0);
        for(int pass=0;pass<4;++pass){
            context->ClearUnorderedAccessViewFloat(inputs[3].uav.Get(),mid);
            comp.midpoint(context,inputs,pass==1,pass!=2);
            context->CopyResource(read.Get(),inputs[3].image.Get());
            CHECK(context->Map(read.Get(),0,D3D11_MAP_READ,0,&data));
            int dark=static_cast<BYTE*>(data.pData)[0],red=static_cast<BYTE*>(data.pData)[4];
            context->Unmap(read.Get(),0);
            bool corrected=comp.tintSupported&&(pass==0||pass==3);
            if(abs(red-(corrected?76:51))>1||abs(dark-(corrected?76:pass==1?0:153))>1)return 187;
        }
        const float zero[4]{};
        context->ClearUnorderedAccessViewFloat(inputs[5].uav.Get(),zero);
        context->ClearUnorderedAccessViewFloat(inputs[0].uav.Get(),white);
        context->ClearUnorderedAccessViewFloat(inputs[3].uav.Get(),white);
        puts("PASS: SDR exposure, explicit HUD alpha, manual difference and tint reset");
    }
    {
        // With SodiumLight muted, the first three pixels are a faint Acrylic
        // residue, a translucent panel and text drawn after the game frame.
        layers::Frame frame;
        frame.runtime=&frame;frame.overlay=true;
        if(!frame.overlayOnly())return 310;
        frame.began=true;
        if(frame.overlayOnly())return 311;
        frame.began=false;frame.partial=true;
        if(frame.overlayOnly())return 312;
        auto maskDesc=desc;
        maskDesc.Format=DXGI_FORMAT_R8_UNORM;maskDesc.BindFlags=D3D11_BIND_SHADER_RESOURCE;
        ComPtr<ID3D11Texture2D> mask;
        ComPtr<ID3D11ShaderResourceView> srv;
        CHECK(device->CreateTexture2D(&maskDesc,nullptr,&mask));
        CHECK(device->CreateShaderResourceView(mask.Get(),nullptr,&srv));
        BYTE trans[256*2]{255,127,255};
        context->UpdateSubresource(mask.Get(),0,nullptr,trans,256,0);
        layers::UiCompositor comp;
        comp.maskParams=params;comp.firstSlot=inputs[0].image.Get();
        auto& fx=comp.maskFx;
        if(!fx.init(device,inputs,inputs,params.Get(),srv.Get()))return 313;
        UINT pixels[256*2]{};
        auto upload=[&](ID3D11Texture2D* texture){context->UpdateSubresource(texture,0,nullptr,pixels,256*4,0);};
        upload(fx.before.Get());upload(fx.after.Get()); // Stale effect snapshots must be ignored.
        pixels[0]=pixels[1]=pixels[2]=0xff404040;
        upload(fx.scene.Get());
        pixels[0]=0xff404044;pixels[1]=0xff606060;
        upload(fx.gameEnd.Get());
        pixels[2]=0xffff00ff;upload(inputs[0].image.Get());
        for(auto encoding:{layers::UiEncoding::Straight,layers::UiEncoding::Premultiplied}){
            for(bool pair:{true,false,true,false}){
                comp.compose(context,inputs,{encoding,pair,true,true,false,false,true,false,true});
                context->CopyResource(read.Get(),inputs[3].image.Get());
                CHECK(context->Map(read.Get(),0,D3D11_MAP_READ,0,&data));
                auto ui=static_cast<const BYTE*>(data.pData);
                bool ok=ui[3]==(pair?255:0)&&ui[11]==255&&ui[8]==255&&ui[9]==0&&ui[10]==255;
                if(!pair){
                    float alpha=ui[7]/255.f;
                    float red=64*(1-alpha)+ui[4]*(encoding==layers::UiEncoding::Straight?alpha:1.f);
                    ok&=abs(ui[7]-128)<=1&&fabsf(red-96)<=1.01f;
                }
                context->Unmap(read.Get(),0);
                if(!ok)return 314;
            }
        }
        puts("PASS: Acrylic overlay-only and paired transitions, glass, background and late text");
    }
    const char draws[]=R"(
        float4 vs(uint vertex:SV_VertexID):SV_Position{return float4(vertex==2?3:-1,vertex==1?3:-1,vertex==2?1:0,1);}
        float4 ps():SV_Target{return float4(1,0,0,.25);}
    )";
    ComPtr<ID3D11VertexShader> vertex;
    ComPtr<ID3D11PixelShader> pixel;
    CHECK(D3DCompile(draws,sizeof(draws)-1,nullptr,nullptr,nullptr,"vs","vs_5_0",0,0,&code,nullptr));
    CHECK(device->CreateVertexShader(code->GetBufferPointer(),code->GetBufferSize(),nullptr,&vertex));
    CHECK(D3DCompile(draws,sizeof(draws)-1,nullptr,nullptr,nullptr,"ps","ps_5_0",0,0,&code,nullptr));
    CHECK(device->CreatePixelShader(code->GetBufferPointer(),code->GetBufferSize(),nullptr,&pixel));
    context->VSSetShader(vertex.Get(),nullptr,0);
    context->PSSetShader(pixel.Get(),nullptr,0);
    desc.Width=width;desc.Height=height;desc.Format=DXGI_FORMAT_D24_UNORM_S8_UINT;desc.BindFlags=D3D11_BIND_DEPTH_STENCIL;
    ComPtr<ID3D11Texture2D> depth;
    ComPtr<ID3D11DepthStencilView> depthView;
    CHECK(device->CreateTexture2D(&desc,nullptr,&depth));
    CHECK(device->CreateDepthStencilView(depth.Get(),nullptr,&depthView));
    context->ClearDepthStencilView(depthView.Get(),D3D11_CLEAR_DEPTH|D3D11_CLEAR_STENCIL,1,0);
    context->OMSetRenderTargets(1,&target,depthView.Get());
    D3D11_RASTERIZER_DESC rasterDesc{};
    rasterDesc.CullMode=D3D11_CULL_NONE;rasterDesc.FillMode=D3D11_FILL_SOLID;rasterDesc.ScissorEnable=TRUE;
    ComPtr<ID3D11RasterizerState> raster;
    CHECK(device->CreateRasterizerState(&rasterDesc,&raster));
    context->RSSetState(raster.Get());
    D3D11_VIEWPORT viewport{0,0,64,64,0,1};D3D11_RECT rect{1,1,32,32};
    context->RSSetViewports(1,&viewport);context->RSSetScissorRects(1,&rect);
    D3D11_SAMPLER_DESC samplerDesc{};
    samplerDesc.AddressU=samplerDesc.AddressV=samplerDesc.AddressW=D3D11_TEXTURE_ADDRESS_CLAMP;
    samplerDesc.ComparisonFunc=D3D11_COMPARISON_NEVER;
    ComPtr<ID3D11SamplerState> sampler;
    CHECK(device->CreateSamplerState(&samplerDesc,&sampler));
    context->PSSetSamplers(7,1,sampler.GetAddressOf());
    const float clear[4]{16.f/255,64.f/255,128.f/255,32.f/255};
    context->ClearRenderTargetView(target,clear);
    engine.uiUnsafe=false;
    rule.DestBlend=D3D11_BLEND_ONE;
    ComPtr<ID3D11BlendState> additive;
    CHECK(device->CreateBlendState(&blend,&additive));
    context->OMSetBlendState(additive.Get(),nullptr,~0u);
    engine.uiDraw(context,0,3,1,0,0,0);
    if(engine.uiAccepted||engine.uiUnsafe)return 176;
    context->OMSetBlendState(state.Get(),clear,0x12345679);
    engine.uiDraw(context,0,3,1,0,0,0);
    if(engine.uiAccepted!=1||engine.uiUnsafe)return 177;
    ComPtr<ID3D11RenderTargetView> savedTarget;ComPtr<ID3D11DepthStencilView> savedDepth;
    ComPtr<ID3D11BlendState> savedBlend;ComPtr<ID3D11RasterizerState> savedRaster;
    ComPtr<ID3D11PixelShader> savedPixel;ComPtr<ID3D11VertexShader> savedVertex;ComPtr<ID3D11SamplerState> savedSampler;
    D3D11_VIEWPORT savedViewport{};D3D11_RECT savedRect{};UINT views=1,rects=1,sampleMask{};float factors[4]{};
    context->OMGetRenderTargets(1,&savedTarget,&savedDepth);context->OMGetBlendState(&savedBlend,factors,&sampleMask);
    context->RSGetState(&savedRaster);context->RSGetViewports(&views,&savedViewport);context->RSGetScissorRects(&rects,&savedRect);
    context->PSGetShader(&savedPixel,nullptr,nullptr);context->VSGetShader(&savedVertex,nullptr,nullptr);
    context->PSGetShaderResources(7,1,&restored);context->PSGetSamplers(7,1,&savedSampler);
    if(savedTarget.Get()!=target||savedDepth!=depthView||savedBlend!=state||sampleMask!=0x12345679||memcmp(factors,clear,sizeof(clear))||
       savedRaster!=raster||views!=1||rects!=1||memcmp(&savedViewport,&viewport,sizeof(viewport))||memcmp(&savedRect,&rect,sizeof(rect))||
       savedPixel!=pixel||savedVertex!=vertex||restored!=alias||savedSampler!=sampler)return 178;
    ComPtr<ID3D11Resource> back;
    target->GetResource(&back);
    const D3D11_BOX sample{4,4,0,5,5,1};
    context->CopySubresourceRegion(read.Get(),0,0,0,0,back.Get(),0,&sample);
    CHECK(context->Map(read.Get(),0,D3D11_MAP_READ,0,&data));
    const BYTE expected[]{16,64,128,32};bool intact=!memcmp(data.pData,expected,4);
    context->Unmap(read.Get(),0);
    if(!intact)return 179;
    desc.Width=desc.Height=1;desc.Format=DXGI_FORMAT_R8_UNORM;desc.BindFlags=0;
    desc.Usage=D3D11_USAGE_STAGING;desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
    CHECK(device->CreateTexture2D(&desc,nullptr,&read));
    context->CopySubresourceRegion(read.Get(),0,0,0,0,engine.uiT.Get(),0,&sample);
    CHECK(context->Map(read.Get(),0,D3D11_MAP_READ,0,&data));
    auto transmittance=*static_cast<const BYTE*>(data.pData);
    context->Unmap(read.Get(),0);
    if(abs(transmittance-191)>1)return 180;
    printf("PASS: private mask %u, back buffer RGBA intact, OM/RS/VS/PS restored, UAV slot %u guarded\n",transmittance,engine.uiUavSlots-1);
    // The triangle crosses z=.125 at x=16. Replay the same draw repeatedly
    // without clearing the game DSV. Even its write-enabled state must survive.
    desc.Width=32;
    CHECK(device->CreateTexture2D(&desc,nullptr,read.ReleaseAndGetAddressOf()));
    auto checkOcclusion=[&](ID3D11DepthStencilState* ds,float wall,UINT ref,int left,int right)->int{
        context->ClearDepthStencilView(depthView.Get(),D3D11_CLEAR_DEPTH|D3D11_CLEAR_STENCIL,wall,42);
        context->OMSetDepthStencilState(ds,ref);
        for(int frame=0;frame<4;frame++){
            engine.uiAccepted=0;
            engine.uiDraw(context,0,3,1,0,0,0);
            ComPtr<ID3D11DepthStencilState> restoredState;
            UINT stencilRef{};
            context->OMGetDepthStencilState(&restoredState,&stencilRef);
            if(restoredState.Get()!=ds||stencilRef!=ref||engine.uiUnsafe||engine.uiAccepted!=1)return 315;
            const D3D11_BOX row{0,4,0,32,5,1};
            context->CopySubresourceRegion(read.Get(),0,0,0,0,engine.uiT.Get(),0,&row);
            CHECK(context->Map(read.Get(),0,D3D11_MAP_READ,0,&data));
            auto values=static_cast<const BYTE*>(data.pData);
            int l=values[4],r=values[28];
            context->Unmap(read.Get(),0);
            if(abs(l-left)>1||abs(r-right)>1){
                printf("FAIL: mask frame %d reads %d/%d, expected %d/%d (wall %.3f, ref %u)\n",frame,l,r,left,right,wall,ref);
                return 316;
            }
        }
        return 0;
    };
    D3D11_DEPTH_STENCIL_DESC ds=CD3D11_DEPTH_STENCIL_DESC(D3D11_DEFAULT);
    ds.DepthFunc=D3D11_COMPARISON_GREATER;
    ds.StencilEnable=TRUE;
    ds.FrontFace=ds.BackFace={D3D11_STENCIL_OP_INCR_SAT,D3D11_STENCIL_OP_INCR_SAT,
                              D3D11_STENCIL_OP_INCR_SAT,D3D11_COMPARISON_EQUAL};
    ComPtr<ID3D11DepthStencilState> reversed,readOnly;
    CHECK(device->CreateDepthStencilState(&ds,&reversed));
    if(int rc=checkOcclusion(reversed.Get(),1,42,255,255))return rc;
    if(int rc=checkOcclusion(reversed.Get(),.125f,42,255,191))return rc;
    if(int rc=checkOcclusion(reversed.Get(),0,41,255,255))return rc;
    ds.DepthWriteMask=D3D11_DEPTH_WRITE_MASK_ZERO;
    ds.StencilEnable=FALSE;
    CHECK(device->CreateDepthStencilState(&ds,&readOnly));
    if(int rc=checkOcclusion(readOnly.Get(),.125f,0,255,191))return rc;
    if(int rc=checkOcclusion(nullptr,.125f,0,191,255))return rc;
    context->OMSetRenderTargets(1,&target,nullptr);
    if(int rc=checkOcclusion(reversed.Get(),1,41,191,191))return rc;
    context->OMSetDepthStencilState(nullptr,0);
    puts("PASS: fully and partly occluded UI, reverse Z, stencil, default depth and HUD without a DSV");
    printf("PASS: OM UAV and stream output guards, PS alias isolation, straight and premultiplied RGBA8 ramps\n");
    return 0;
}
