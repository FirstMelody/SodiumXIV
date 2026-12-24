// External ReShade only. The managed side publishes the DLSS evaluation's
// effective rectangle. Never dereference an address from shared memory.
struct SceneDepth {
    Runtime *runtime{};
    Command *pass{};
    View before{},srgb{};
    ComPtr<ID3D11Texture2D> copy,cropped;
    ComPtr<ID3D11ShaderResourceView> view;
    UINT width{},height{},fullWidth{},fullHeight{};
    LONG consumed{};
    enum class Usage { None, Automatic, Manual };
    struct Effect { std::string file; Usage usage; };
    std::vector<Effect> effects;
    static View binding(Runtime *rt,View *other=nullptr){
        auto t=rt->find_texture_variable(nullptr,"DepthBufferTex");
        View v{};
        if(t.handle)rt->get_texture_binding(t,&v,other);
        return v;
    }
    static bool manualTransform(Runtime *rt,const char *effect){
        auto changed=[&](const char *name,double standard){
            char value[48]{};
            if(!rt->get_preprocessor_definition_for_effect(effect,name,value))return false;
            char *end{};
            return strtod(value,&end)!=standard||end==value||*end;
        };
        return changed("RESHADE_DEPTH_INPUT_X_SCALE",1)||changed("RESHADE_DEPTH_INPUT_Y_SCALE",1)||
               changed("RESHADE_DEPTH_INPUT_X_OFFSET",0)||changed("RESHADE_DEPTH_INPUT_Y_OFFSET",0)||
               changed("RESHADE_DEPTH_INPUT_X_PIXEL_OFFSET",0)||changed("RESHADE_DEPTH_INPUT_Y_PIXEL_OFFSET",0);
    }
    Usage usage(Runtime *rt,const char *file){
        // Cache compiled declarations only. A preset change or reload clears
        // this list. ReShade technique handles never survive the callback.
        for(const auto &e:effects)if(e.file==file)return e.usage;
        Usage result=Usage::None;
        if(rt->find_texture_variable(file,"DepthBufferTex").handle)
            result=manualTransform(rt,nullptr)||manualTransform(rt,file)?Usage::Manual:Usage::Automatic;
        effects.push_back({file,result});
        return result;
    }
    Usage activeDepth(Runtime *rt){
        Usage result=Usage::None;
        if(!rt->get_effects_state())return result;
        // DEPTH is shared. One active shader with custom coordinates takes
        // precedence over automatic correction for the entire pass.
        rt->enumerate_techniques(nullptr,[&](Runtime *r,Technique t){
            if(result==Usage::Manual||!r->get_technique_state(t))return;
            char file[260]{};
            r->get_technique_effect_name(t,file);
            auto current=usage(r,file);
            if(current!=Usage::None)result=current;
        });
        return result;
    }
    void finish(Runtime *rt,Command *cmd){
        if(!pass||runtime!=rt||pass!=cmd)return;
        if(binding(rt).handle==reinterpret_cast<UINT64>(view.Get()))
            rt->update_texture_bindings("DEPTH",before,srgb);
        pass=nullptr;
        before=srgb={};
    }
    void reset(Runtime *rt){
        if(runtime!=rt)return;
        finish(rt,pass);
        *this=SceneDepth{};
    }
    bool prepare(ID3D11Device *dev,D3D11_TEXTURE2D_DESC d,UINT w,UINT h){
        if(view&&width==w&&height==h&&fullWidth==d.Width&&fullHeight==d.Height)return true;
        view.Reset();cropped.Reset();
        // D3D11 requires a whole-resource copy from a depth/stencil buffer.
        // Crop the SRV-only copy, keeping all 24 depth bits intact.
        d.Usage=D3D11_USAGE_DEFAULT;
        d.MiscFlags=d.CPUAccessFlags=0;
        d.BindFlags=D3D11_BIND_SHADER_RESOURCE;
        if(!copy||fullWidth!=d.Width||fullHeight!=d.Height){
            copy.Reset();
            if(FAILED(dev->CreateTexture2D(&d,nullptr,&copy)))return false;
            fullWidth=d.Width;fullHeight=d.Height;
        }
        d.Width=width=w;d.Height=height=h;
        if(FAILED(dev->CreateTexture2D(&d,nullptr,&cropped)))return false;
        D3D11_SHADER_RESOURCE_VIEW_DESC srv{};
        srv.Format=DXGI_FORMAT_R24_UNORM_X8_TYPELESS;
        srv.ViewDimension=D3D11_SRV_DIMENSION_TEXTURE2D;
        srv.Texture2D.MipLevels=1;
        return SUCCEEDED(dev->CreateShaderResourceView(cropped.Get(),&srv,&view));
    }
    void begin(Runtime *rt,Command *cmd,View target,Channel &c){
        LONG seq=InterlockedCompareExchange(&c.depthSeq,0,0);
        if(!seq||(seq&1)||pass||seq==consumed||(runtime&&runtime!=rt))return;
        const UINT w=c.w,h=c.h,W=c.W,H=c.H;
        const UINT64 window=c.depthWindow,source=c.depthSource,tick=c.depthTick;
        if(!source||!window||window!=reinterpret_cast<UINT64>(rt->get_hwnd())||GetTickCount64()-tick>250||
           seq!=InterlockedCompareExchange(&c.depthSeq,0,0)||!w||!h||w>=W||h>=H||W>16384||H>16384||
           std::abs(INT64(w)*H-INT64(h)*W)>W+H||
           rt->get_device()->get_api()!=reshade::api::device_api::d3d11||!target.handle)return;
        auto device=rt->get_device();
        auto desc=device->get_resource_desc(device->get_resource_from_view(target));
        if(desc.type!=reshade::api::resource_type::texture_2d||desc.texture.width!=W||desc.texture.height!=H||desc.texture.samples!=1)return;
        runtime=rt;
        auto use=activeDepth(rt);
        if(use!=Usage::Automatic){c.depthStatus=use==Usage::Manual?2:5;return;}
        c.depthStatus=align(rt,cmd,source,w,h,W,H);
    }
    LONG align(Runtime *rt,Command *cmd,UINT64 source,UINT w,UINT h,UINT W,UINT H){
        auto device=rt->get_device();
        View alt{},original=binding(rt,&alt);
        if(!original.handle||alt!=original||device->get_resource_from_view(original).handle!=source)return 3;
        auto srv=reinterpret_cast<ID3D11ShaderResourceView*>(original.handle);
        D3D11_SHADER_RESOURCE_VIEW_DESC sd{};srv->GetDesc(&sd);
        if(sd.Format!=DXGI_FORMAT_R24_UNORM_X8_TYPELESS||sd.ViewDimension!=D3D11_SRV_DIMENSION_TEXTURE2D)return 3;
        ComPtr<ID3D11Resource> resource;
        ComPtr<ID3D11Texture2D> z;
        srv->GetResource(&resource);
        if(FAILED(resource.As(&z)))return 3;
        D3D11_TEXTURE2D_DESC d{};z->GetDesc(&d);
        if(d.Format!=DXGI_FORMAT_R24G8_TYPELESS||d.Width!=W||d.Height!=H||d.SampleDesc.Count!=1||d.MipLevels!=1||d.ArraySize!=1)return 3;
        auto ctx=reinterpret_cast<ID3D11DeviceContext*>(cmd->get_native());
        if(!ctx||ctx->GetType()!=D3D11_DEVICE_CONTEXT_IMMEDIATE)return 3;
        ComPtr<ID3D11Device> dev;ctx->GetDevice(&dev);
        if(!prepare(dev.Get(),d,w,h))return 4;
        D3D11_BOX region{0,0,0,w,h,1};
        ctx->CopyResource(copy.Get(),z.Get());
        ctx->CopySubresourceRegion(cropped.Get(),0,0,0,0,copy.Get(),0,&region);
        before=original;srgb=alt;pass=cmd;
        const View corrected{reinterpret_cast<UINT64>(view.Get())};
        rt->update_texture_bindings("DEPTH",corrected,corrected);
        return 1;
    }
    void present(Runtime *rt,Channel &c){
        if(!c.depthWindow||c.depthWindow!=reinterpret_cast<UINT64>(rt->get_hwnd())||
           rt->get_device()->get_api()!=reshade::api::device_api::d3d11)return;
        if(runtime==rt)finish(rt,pass);
        LONG next=InterlockedCompareExchange(&c.depthSeq,0,0);
        if(next==consumed)c.depthStatus=0;
        consumed=next;
        if(!consumed||GetTickCount64()-c.depthTick>250){
            c.depthStatus=0;
            reset(rt);
        }
    }
} static sceneDepth;
