#pragma once
// The game still executes all its compute passes. Snapshot the active rectangle
// before EASU, since the game can reuse t0 before the pre-UI target bind.
struct EasuFrame {
    ComPtr<ID3D11Texture2D> image;
    UINT w{},h{},capacityW{},capacityH{};
    DXGI_FORMAT format{};
    // Frame-local identity only. Do not keep swap-chain resources alive.
    ID3D11Texture2D *output{},*depth{},*motion{};
    ID3D11Resource *a{},*b{};
    ID3D11ComputeShader *first{},*second{};
    unsigned pending{};
    void reset(){output=depth=motion=nullptr;a=b=nullptr;first=second=nullptr;pending=0;}
};

API void resetEasuV1(EasuFrame** ref,int release){
    if(!ref||!*ref)return;
    if(release){delete *ref;*ref=nullptr;}
    else (*ref)->reset();
}

// CopySubresourceRegion preserves encoded bytes. Feed the corresponding
// UNORM format to the XeSS LDR path, without a second sRGB conversion.
static DXGI_FORMAT easuFormat(DXGI_FORMAT format){
    switch(format){
        case DXGI_FORMAT_R8G8B8A8_UNORM_SRGB:return DXGI_FORMAT_R8G8B8A8_UNORM;
        case DXGI_FORMAT_B8G8R8A8_UNORM_SRGB:return DXGI_FORMAT_B8G8R8A8_UNORM;
        case DXGI_FORMAT_B8G8R8X8_UNORM_SRGB:return DXGI_FORMAT_B8G8R8X8_UNORM;
        default:return format;
    }
}

static int snapshotScene(EasuFrame** ref,ID3D11DeviceContext* ctx,ID3D11Texture2D* back,
    ID3D11Texture2D* z,ID3D11Texture2D* motion,UINT w,UINT h,ID3D11ShaderResourceView* input,
    ID3D11UnorderedAccessView* output){
    if(*ref)(*ref)->reset();
    if(!back||!z||!motion||ctx->GetType()!=D3D11_DEVICE_CONTEXT_IMMEDIATE)return -1;
    D3D11_TEXTURE2D_DESC o{};back->GetDesc(&o);
    // ReShade with VIDEO_SUPPORT exposes a proxy from the context and
    // the underlying device from resources. Compare all resource owners.
    ComPtr<ID3D11Device> dev;back->GetDevice(&dev);
    if(spatialRejection(dev.Get(),z,motion,o,w,h,true))return -3;

    if(!input||!output)return -4;
    D3D11_SHADER_RESOURCE_VIEW_DESC srv{};input->GetDesc(&srv);
    D3D11_UNORDERED_ACCESS_VIEW_DESC uav{};output->GetDesc(&uav);
    const auto format=easuFormat(srv.Format);
    if(srv.ViewDimension!=D3D11_SRV_DIMENSION_TEXTURE2D||srv.Texture2D.MostDetailedMip||
       !inputFormat(format)||uav.ViewDimension!=D3D11_UAV_DIMENSION_TEXTURE2D||uav.Texture2D.MipSlice)return -5;
    ComPtr<ID3D11Resource> src,dst;input->GetResource(&src);output->GetResource(&dst);
    ComPtr<ID3D11Device> srcDevice,dstDevice;
    src->GetDevice(&srcDevice);dst->GetDevice(&dstDevice);
    if(srcDevice.Get()!=dev.Get()||dstDevice.Get()!=dev.Get())return -3;
    ComPtr<ID3D11Texture2D> color,target;
    if(src.Get()==dst.Get()||src.Get()==back||src.Get()==z||src.Get()==motion||
       dst.Get()==z||dst.Get()==motion||FAILED(src.As(&color))||FAILED(dst.As(&target)))return -6;
    D3D11_TEXTURE2D_DESC c{},d{};color->GetDesc(&c);target->GetDesc(&d);
    if(c.Width<w||c.Height<h||c.Width>o.Width||c.Height>o.Height||c.ArraySize!=1||c.SampleDesc.Count!=1||
       d.Width!=o.Width||d.Height!=o.Height||d.ArraySize!=1||d.SampleDesc.Count!=1)return -7;

    if(!*ref)*ref=new(std::nothrow) EasuFrame();
    if(!*ref)return -8;
    auto& f=**ref;
    ComPtr<ID3D11Device> previous;
    if(f.image)f.image->GetDevice(&previous);
    // Keep the high-water allocation across dynamic-resolution changes.
    if(!f.image||previous.Get()!=dev.Get()||f.capacityW<w||f.capacityH<h||f.format!=format){
        f.image.Reset();
        D3D11_TEXTURE2D_DESC desc{};
        desc.Width=w;desc.Height=h;desc.Format=format;
        desc.SampleDesc.Count=desc.MipLevels=desc.ArraySize=1;
        desc.BindFlags=D3D11_BIND_SHADER_RESOURCE;
        if(FAILED(dev->CreateTexture2D(&desc,nullptr,&f.image)))return -8;
        f.capacityW=w;f.capacityH=h;f.format=format;
    }
    f.w=w;f.h=h;
    D3D11_BOX box{0,0,0,w,h,1};
    // Copy using the immediate context of the resource owner. VIDEO_SUPPORT
    // proxies may not track private textures created on the underlying device.
    ComPtr<ID3D11DeviceContext> owner;dev->GetImmediateContext(&owner);
    if(!owner)return -3;
    owner->CopySubresourceRegion(f.image.Get(),0,0,0,0,color.Get(),0,&box);
    f.output=back;f.depth=z;f.motion=motion;
    return 1;
}

// 0 = unrelated dispatch, 1 = captured, negative = matched but rejected.
// The handle comes from Fsr1Easu.shcd, never a second CreateComputeShader.
API int captureEasuV1(EasuFrame** ref,ID3D11DeviceContext* ctx,ID3D11ComputeShader* expected,
    UINT gx,UINT gy,UINT gz,ID3D11Texture2D* back,ID3D11Texture2D* z,ID3D11Texture2D* motion,UINT w,UINT h){
    if(!ref||!ctx||!expected)return 0;
    ComPtr<ID3D11ComputeShader> shader;ctx->CSGetShader(&shader,nullptr,nullptr);
    if(shader.Get()!=expected)return 0;
    if(*ref)(*ref)->reset();
    if(!back)return -1;
    D3D11_TEXTURE2D_DESC o{};back->GetDesc(&o);
    if(gz!=1||gx!=(o.Width+15)/16||gy!=(o.Height+15)/16)return -2;
    ComPtr<ID3D11ShaderResourceView> input;ctx->CSGetShaderResources(0,1,&input);
    ComPtr<ID3D11UnorderedAccessView> output;ctx->CSGetUnorderedAccessViews(0,1,&output);
    return snapshotScene(ref,ctx,back,z,motion,w,h,input.Get(),output.Get());
}

// Opaque IDs only. Never dereference a game object after the recording callback.
// CN 2026.11.25: manager +08/10/18 = shader handles, +20 = scene,
// +30/38 = ping-pong textures. The producer can run ahead of D3D11.
struct FsrRoute {
    void *prepare,*easu,*rcas,*source,*temp,*result;
};
struct FsrDispatch {
    void *shader,*src,*dst;
};
static_assert(sizeof(FsrRoute)==48 && sizeof(FsrDispatch)==24);
static void* fsrField(void* p,size_t offset){
    return p?*reinterpret_cast<void**>(static_cast<unsigned char*>(p)+offset):nullptr;
}
static void* fsrProgram(void* p,size_t offset){
    auto handle=static_cast<unsigned char*>(fsrField(p,offset));
    if(!handle||handle[0xa9]!=7||handle[0xa8]==3)return nullptr;
    return fsrField(fsrField(handle,0xb0),0x60);
}
API int readFsrRouteV1(void* manager,FsrRoute* out){
    if(!manager||!out)return 0;
    *out={};
    __try{
        auto src=fsrField(manager,0x20);
        auto a=fsrField(manager,0x30),b=fsrField(manager,0x38);
        FsrRoute r{fsrProgram(manager,8),fsrProgram(manager,16),fsrProgram(manager,24),
                   fsrField(src,0x68),fsrField(src==b?a:b,0x68),fsrField(src==b?b:a,0x68)};
        if(!r.prepare||!r.easu||r.prepare==r.easu||
           (r.rcas&&(r.prepare==r.rcas||r.easu==r.rcas)))return -1;
        if(!r.source||!r.temp||!r.result||r.source==r.temp||r.temp==r.result)return -2;
        *out=r;
        return 1;
    }__except(GetExceptionCode()==EXCEPTION_ACCESS_VIOLATION?EXCEPTION_EXECUTE_HANDLER:EXCEPTION_CONTINUE_SEARCH){
        return -3;
    }
}
API void inspectFsrV1(ID3D11DeviceContext* ctx,FsrDispatch* out){
    if(!out)return;
    *out={};
    if(!ctx)return;
    ComPtr<ID3D11ComputeShader> shader;ctx->CSGetShader(&shader,nullptr,nullptr);
    ComPtr<ID3D11ShaderResourceView> input;ctx->CSGetShaderResources(0,1,&input);
    ComPtr<ID3D11UnorderedAccessView> output;ctx->CSGetUnorderedAccessViews(0,1,&output);
    ComPtr<ID3D11Resource> src,dst;
    if(input)input->GetResource(&src);
    if(output)output->GetResource(&dst);
    *out={shader.Get(),src.Get(),dst.Get()};
}
// The managed detour inspects t0/u0 immediately before this call, without
// executing any graphics commands in between. Only the actual bound views are used.
API int captureFsrV1(EasuFrame** ref,ID3D11DeviceContext* ctx,const FsrRoute* route,
    ID3D11Texture2D* back,ID3D11Texture2D* z,ID3D11Texture2D* motion,UINT w,UINT h){
    if(!ref||!ctx||!route||!route->prepare||!route->source||!route->temp)return -1;
    ComPtr<ID3D11ComputeShader> shader;ctx->CSGetShader(&shader,nullptr,nullptr);
    if(shader.Get()!=route->prepare)return -9;
    ComPtr<ID3D11ShaderResourceView> input;ctx->CSGetShaderResources(0,1,&input);
    ComPtr<ID3D11UnorderedAccessView> output;ctx->CSGetUnorderedAccessViews(0,1,&output);
    if(!input||!output)return -4;
    ComPtr<ID3D11Resource> src,dst;input->GetResource(&src);output->GetResource(&dst);
    if(src.Get()!=route->source||dst.Get()!=route->temp||dst.Get()==back)return -10;
    return snapshotScene(ref,ctx,back,z,motion,w,h,input.Get(),output.Get());
}

// Compatibility fallback when the manager cannot be identified.
// The first dispatch covers the active rect in 8x8 groups; the next two use
// 16x16 output groups. At 50% these grids coincide. Only trust the complete
// A -> B -> A -> B sequence rooted at the game's last scaled colour target.
// A is overwritten by the second dispatch, so copy it before the first.
// All identities are non-owning and compared only within this frame.
API int captureSpatialChainV2(EasuFrame** ref,ID3D11DeviceContext* ctx,ID3D11Texture2D* anchor,
    UINT gx,UINT gy,UINT gz,ID3D11Texture2D* back,ID3D11Texture2D* z,ID3D11Texture2D* motion,
    UINT w,UINT h,UINT step,const char** reason){
    if(reason)*reason=nullptr;
    if(!ref||!ctx)return 0;
    auto f=*ref;
    auto reject=[&](const char* why){if(reason)*reason=why;if(f)f->reset();return 0;};
    if(!back||!anchor||!z||!motion||step>2||gz!=1)return reject("invalid input or step");
    if(step&&(!f||f->pending!=step||f->a!=anchor||f->output!=back||f->depth!=z||
             f->motion!=motion||f->w!=w||f->h!=h))return reject("frame identity changed");
    D3D11_TEXTURE2D_DESC o{};back->GetDesc(&o);
    if(gx!=(step?(o.Width+15)/16:(w+7)/8)||gy!=(step?(o.Height+15)/16:(h+7)/8))return reject("grid mismatch");
    ComPtr<ID3D11ComputeShader> shader;ctx->CSGetShader(&shader,nullptr,nullptr);
    if(!shader||(step&&shader.Get()==f->first)||(step==2&&shader.Get()==f->second))return reject("missing or repeated shader");
    ComPtr<ID3D11Buffer> cb;ctx->CSGetConstantBuffers(0,1,&cb);
    ComPtr<ID3D11SamplerState> sampler;ctx->CSGetSamplers(0,1,&sampler);
    if(!cb||!sampler)return reject("missing b0 or s0");
    D3D11_BUFFER_DESC constants{};cb->GetDesc(&constants);
    if(constants.ByteWidth!=128)return reject("b0 size != 128");
    ComPtr<ID3D11ShaderResourceView> input;ctx->CSGetShaderResources(0,1,&input);
    ComPtr<ID3D11UnorderedAccessView> output;ctx->CSGetUnorderedAccessViews(0,1,&output);
    if(!input||!output)return reject("missing t0 or u0");
    D3D11_SHADER_RESOURCE_VIEW_DESC srv{};input->GetDesc(&srv);
    D3D11_UNORDERED_ACCESS_VIEW_DESC uav{};output->GetDesc(&uav);
    if(srv.ViewDimension!=D3D11_SRV_DIMENSION_TEXTURE2D||srv.Texture2D.MostDetailedMip||
       uav.ViewDimension!=D3D11_UAV_DIMENSION_TEXTURE2D||uav.Texture2D.MipSlice||
       srv.Format!=DXGI_FORMAT_R16G16B16A16_FLOAT||uav.Format!=srv.Format)return reject("not FP16 2D mip0");
    ComPtr<ID3D11Resource> src,dst;input->GetResource(&src);output->GetResource(&dst);
    if(!step){
        if(src.Get()!=anchor||dst.Get()==back)return reject("t0 not anchor or u0 is backbuffer");
        int rc=snapshotScene(ref,ctx,back,z,motion,w,h,input.Get(),output.Get());
        if(rc!=1)return rc;
        f=*ref;
        f->a=src.Get();f->b=dst.Get();f->first=shader.Get();
        return f->pending=1;
    }
    if(step==1){
        if(src.Get()!=f->b||dst.Get()!=f->a)return reject("expected B to A");
        f->second=shader.Get();
        return f->pending=2;
    }
    if(src.Get()!=f->a||dst.Get()!=f->b)return reject("expected A to B");
    f->pending=0;
    return 3;
}

API int captureSpatialChainV1(EasuFrame** ref,ID3D11DeviceContext* ctx,ID3D11Texture2D* anchor,
    UINT gx,UINT gy,UINT gz,ID3D11Texture2D* back,ID3D11Texture2D* z,ID3D11Texture2D* motion,
    UINT w,UINT h,UINT step){
    return captureSpatialChainV2(ref,ctx,anchor,gx,gy,gz,back,z,motion,w,h,step,nullptr);
}

// Consume at most once. Code 3 asks the caller to try the older spatial path.
API int applyEasuV1(EasuFrame* f,Session** session,const wchar_t* path,ID3D11Texture2D* z,
    ID3D11Texture2D* motion,ID3D11Texture2D* back,UINT w,UINT h,int cut,int preset,float strength){
    if(!f||!f->output)return 3;
    const bool match=!f->pending&&back==f->output&&f->depth==z&&f->motion==motion&&w==f->w&&h==f->h;
    f->reset();
    if(!match)return 3;
    ComPtr<ID3D11Device> dev;back->GetDevice(&dev);
    ComPtr<ID3D11DeviceContext> ctx;dev->GetImmediateContext(&ctx);
    ComPtr<ID3D11RenderTargetView> rtv;
    ComPtr<ID3D11DepthStencilView> dsv;
    if(!singleOutput(ctx.Get(),rtv,dsv)||!rtv||dsv)return 3;
    ComPtr<ID3D11Resource> target;rtv->GetResource(&target);
    if(target.Get()!=back)return 3;
    return dispatchXe(session,path,f->image.Get(),z,motion,back,w,h,0,0,float(w),float(h),cut,preset,strength);
}

// The game can draw scene and HUD to a separate surface before its final
// brightness pass. Validate the live colour-only binding before the UI bind.
// The snapshot is still tied to the original swap chain, never to a candidate.
API int applyOffscreenV1(EasuFrame* f,Session** session,const wchar_t* path,ID3D11Texture2D* z,
    ID3D11Texture2D* motion,ID3D11Texture2D* back,ID3D11Texture2D* color,ID3D11Texture2D* uiDepth,
    UINT w,UINT h,int cut,int preset,float strength,SpatialProbe* probe){
    if(probe)*probe={};
    auto reject=[&](const char* reason){if(probe)probe->reason=reason;return 3;};
    if(!back||!color||!uiDepth||!z||!motion||color==back||color==z||color==motion||color==uiDepth)
        return reject("offscreen resources");
    ComPtr<ID3D11Device> dev;back->GetDevice(&dev);
    D3D11_TEXTURE2D_DESC b{},o{},d{};back->GetDesc(&b);color->GetDesc(&o);uiDepth->GetDesc(&d);
    for(auto t:{color,uiDepth}){
        ComPtr<ID3D11Device> owner;t->GetDevice(&owner);
        if(owner!=dev)return reject("offscreen device");
    }
    if(o.Width!=b.Width||o.Height!=b.Height||d.Width!=b.Width||d.Height!=b.Height||
       d.SampleDesc.Count!=1||d.ArraySize!=1||!(d.BindFlags&D3D11_BIND_DEPTH_STENCIL))
        return reject("offscreen dimensions/depth");
    ComPtr<ID3D11DeviceContext> ctx;dev->GetImmediateContext(&ctx);
    ComPtr<ID3D11RenderTargetView> rtv;
    ComPtr<ID3D11DepthStencilView> dsv;
    if(!singleOutput(ctx.Get(),rtv,dsv)||!rtv||dsv)return reject("offscreen MRT/depth");
    ComPtr<ID3D11Resource> bound;rtv->GetResource(&bound);
    if(bound.Get()!=color)return reject("offscreen RTV mismatch");
    D3D11_RENDER_TARGET_VIEW_DESC view{};rtv->GetDesc(&view);
    if(view.ViewDimension!=D3D11_RTV_DIMENSION_TEXTURE2D||view.Texture2D.MipSlice)
        return reject("offscreen RTV mip");
    // A typeless texture has a typed RTV. Keep its encoded values when
    // reading/writing through the private typed copy.
    o.Format=easuFormat(view.Format);
    if(auto reason=spatialRejection(dev.Get(),z,motion,o,w,h,true,true))return reject(reason);
    UINT count=1;D3D11_VIEWPORT vp{};ctx->RSGetViewports(&count,&vp);
    if(count!=1||!sceneView(vp,o.Width,o.Height))return reject("offscreen viewport");
    const bool aa=w==o.Width&&h==o.Height;
    if(!aa){
        if(!f||!f->output){if(probe)probe->reason="verified offscreen game frame";return 5;}
        if(f->pending||f->output!=back||f->depth!=z||f->motion!=motion||f->w!=w||f->h!=h)
            return reject("offscreen snapshot mismatch");
        f->reset();
    }
    return dispatchXe(session,path,aa?color:f->image.Get(),z,motion,color,w,h,0,0,float(w),float(h),
        cut,preset,strength,aa?o.Format:DXGI_FORMAT_UNKNOWN,o.Format);
}
