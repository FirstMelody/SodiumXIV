// External ReShade only. The managed side publishes the DLSS evaluation's
// effective rectangle. Never dereference an address from shared memory.
struct SceneDepth {
    Runtime *runtime{};
    Command *pass{};
    View before{},srgb{};
    ComPtr<ID3D11Texture2D> copy,cropped;
    ComPtr<ID3D11ShaderResourceView> view;
    UINT width{},height{},fullWidth{},fullHeight{};
    LONG consumed{},observed{};
    static constexpr auto motionFx="Lightwarden_MotionBlur.fx";
    View motionBefore{};
    ComPtr<ID3D11Texture2D> motionCopy;
    ComPtr<ID3D11ShaderResourceView> motionView;
    UINT motionWidth{},motionHeight{};
    enum class Usage { None, Automatic, Manual };
    struct Effect { std::string file; Usage usage; };
    std::vector<Effect> effects;
    std::string variable="DepthBufferTex";
    ULONGLONG scan{},motionScan{};
    static View binding(Runtime *rt,reshade::api::effect_texture_variable t,View *other=nullptr){
        View v{};
        if(t.handle)rt->get_texture_binding(t,&v,other);
        return v;
    }
    View binding(Runtime *rt,View *other=nullptr){
        return binding(rt,rt->find_texture_variable(nullptr,variable.c_str()),other);
    }
    static std::string label(Runtime *rt,reshade::api::effect_texture_variable t){
        char name[128]{};
        rt->get_texture_variable_name(t,name);
        return name;
    }
    static bool namedDepth(std::string name){
        for(auto &c:name)if(c>='A'&&c<='Z')c+='a'-'A';
        return name.find("depth")!=std::string::npos;
    }
    // Effect files cannot create this format, so a full-size view of it is the
    // buffer Generic Depth selected, or the copy it made before a clear.
    static bool sceneView(Runtime *rt,View v,UINT W,UINT H){
        if(!v.handle)return false;
        auto device=rt->get_device();
        auto r=device->get_resource_from_view(v);
        if(!r.handle)return false;
        auto d=device->get_resource_desc(r);
        return d.type==reshade::api::resource_type::texture_2d&&d.texture.width==W&&d.texture.height==H&&
               d.texture.format==reshade::api::format::r24_g8_typeless;
    }
    // Packs pick their own name for the DEPTH texture. iMMERSE uses
    // DepthInputTex, for example, and the API does not expose semantics.
    // Only views of depth-like names are inspected. An add-on may leave a
    // stale view behind under an unrelated semantic.
    View original(Runtime *rt,UINT W,UINT H,View &other){
        View v=binding(rt,&other);
        if(sceneView(rt,v,W,H))return v;
        const auto now=GetTickCount64();
        if(now<scan)return {};
        scan=now+1000;
        v=other={};
        rt->enumerate_texture_variables(nullptr,[&](Runtime *r,reshade::api::effect_texture_variable t){
            if(v.handle)return;
            auto name=label(r,t);
            if(!namedDepth(name))return;
            View alt{},found=binding(r,t,&alt);
            if(!sceneView(r,found,W,H))return;
            v=found;other=alt;variable=name;
        });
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
    Usage usage(Runtime *rt,const char *file,View depth){
        // Cache compiled declarations only. A preset change or reload clears
        // this list. ReShade technique handles never survive the callback.
        for(const auto &e:effects)if(e.file==file)return e.usage;
        Usage result=Usage::None;
        bool uses=false;
        rt->enumerate_texture_variables(file,[&](Runtime *r,reshade::api::effect_texture_variable t){
            uses=uses||binding(r,t)==depth;
        });
        if(uses)
            result=manualTransform(rt,nullptr)||manualTransform(rt,file)?Usage::Manual:Usage::Automatic;
        effects.push_back({file,result});
        return result;
    }
    Usage activeDepth(Runtime *rt,View depth){
        Usage result=Usage::None;
        // DEPTH is shared. One active shader with custom coordinates takes
        // precedence over automatic correction for the entire pass.
        rt->enumerate_techniques(nullptr,[&](Runtime *r,Technique t){
            if(result==Usage::Manual||!r->get_technique_state(t))return;
            char file[260]{};
            r->get_technique_effect_name(t,file);
            auto current=usage(r,file,depth);
            if(current!=Usage::None)result=current;
        });
        return result;
    }
    void finish(Runtime *rt,Command *cmd,Channel *state=nullptr){
        if(!pass||runtime!=rt||pass!=cmd)return;
        // Respect a later add-on's replacement of either view.
        auto stillBound=[&](const char *file,const char *name,ID3D11ShaderResourceView *expected){
            View alt{},current=binding(rt,rt->find_texture_variable(file,name),&alt);
            return current==alt&&current.handle==reinterpret_cast<UINT64>(expected);
        };
        if(before.handle){
            if(stillBound(nullptr,variable.c_str(),view.Get()))rt->update_texture_bindings("DEPTH",before,srgb);
            else if(state)state->depthStatus=9;
        }
        if(motionBefore.handle){
            if(stillBound(motionFx,"LWMB_MotionTex",motionView.Get()))
                rt->update_texture_bindings("LIGHTWARDEN_MOTION",motionBefore,motionBefore);
            else if(state)state->motionStatus=9;
        }
        pass=nullptr;
        before=srgb=motionBefore={};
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
        const UINT64 window=c.depthWindow,source=c.depthSource,motion=c.motionSource,tick=c.depthTick;
        if(!source||!window||window!=reinterpret_cast<UINT64>(rt->get_hwnd())||GetTickCount64()-tick>250||
           seq!=InterlockedCompareExchange(&c.depthSeq,0,0)||!w||!h||w>=W||h>=H||W>16384||H>16384||
           std::abs(INT64(w)*H-INT64(h)*W)>W+H||
           rt->get_device()->get_api()!=reshade::api::device_api::d3d11||!target.handle)return;
        auto device=rt->get_device();
        auto desc=device->get_resource_desc(device->get_resource_from_view(target));
        if(desc.type!=reshade::api::resource_type::texture_2d||desc.texture.width!=W||desc.texture.height!=H||desc.texture.samples!=1)return;
        runtime=rt;
        observed=seq;
        if(!rt->get_effects_state()){c.depthStatus=c.motionStatus=7;return;}
        // Lightwarden copies motion independently of ReShade's Generic Depth.
        c.motionStatus=alignMotion(rt,cmd,motion,w,h,W,H);
        View alt{},depth=original(rt,W,H,alt);
        if(!depth.handle){c.depthStatus=6;return;}
        auto use=activeDepth(rt,depth);
        if(use!=Usage::Automatic){c.depthStatus=use==Usage::Manual?2:5;return;}
        c.depthStatus=align(rt,cmd,depth,alt,source,w,h,W,H);
    }
    LONG alignMotion(Runtime *rt,Command *cmd,UINT64 source,UINT w,UINT h,UINT W,UINT H){
        // Avoid walking a large preset every frame when the effect is absent.
        const auto now=GetTickCount64();
        if(now<motionScan)return 5;
        auto technique=rt->find_technique(motionFx,"Lightwarden_MotionBlur");
        if(!technique.handle){motionScan=now+1000;return 5;}
        if(!rt->get_technique_state(technique))return 5;
        auto enabled=rt->find_uniform_variable(motionFx,"LW_Motion");
        bool active=false;
        if(enabled.handle)rt->get_uniform_value_bool(enabled,&active,1);
        if(!active)return 6;
        if(!source)return 3;
        View alt{},original=binding(rt,rt->find_texture_variable(motionFx,"LWMB_MotionTex"),&alt);
        if(!original.handle||alt!=original)return 3;
        auto srv=reinterpret_cast<ID3D11ShaderResourceView*>(original.handle);
        D3D11_SHADER_RESOURCE_VIEW_DESC sd{};srv->GetDesc(&sd);
        if(sd.Format!=DXGI_FORMAT_R16G16_FLOAT||sd.ViewDimension!=D3D11_SRV_DIMENSION_TEXTURE2D)return 3;
        ComPtr<ID3D11Resource> resource;
        ComPtr<ID3D11Texture2D> velocity;
        srv->GetResource(&resource);
        if(FAILED(resource.As(&velocity)))return 3;
        D3D11_TEXTURE2D_DESC d{};velocity->GetDesc(&d);
        // The add-on publishes a full-size, SRV-only copy. A writable game
        // texture is acceptable only if it is the current velocity buffer.
        if(d.Format!=DXGI_FORMAT_R16G16_FLOAT||d.Width!=W||d.Height!=H||d.SampleDesc.Count!=1||
           d.MipLevels!=1||d.ArraySize!=1||d.Usage!=D3D11_USAGE_DEFAULT||
           (d.BindFlags!=D3D11_BIND_SHADER_RESOURCE&&reinterpret_cast<UINT64>(velocity.Get())!=source))return 3;
        auto ctx=reinterpret_cast<ID3D11DeviceContext*>(cmd->get_native());
        if(!ctx||ctx->GetType()!=D3D11_DEVICE_CONTEXT_IMMEDIATE)return 3;
        ComPtr<ID3D11Device> dev,owner;
        ctx->GetDevice(&dev);srv->GetDevice(&owner);
        if(dev.Get()!=owner.Get())return 3;
        if(!motionView||motionWidth!=w||motionHeight!=h){
            motionView.Reset();motionCopy.Reset();
            d.Width=w;d.Height=h;
            d.BindFlags=D3D11_BIND_SHADER_RESOURCE;
            d.MiscFlags=d.CPUAccessFlags=0;
            if(FAILED(dev->CreateTexture2D(&d,nullptr,&motionCopy))||
               FAILED(dev->CreateShaderResourceView(motionCopy.Get(),nullptr,&motionView)))return 4;
            motionWidth=w;motionHeight=h;
        }
        // Only the sampling rectangle changes. Motion is already in UV units.
        D3D11_BOX region{0,0,0,w,h,1};
        ctx->CopySubresourceRegion(motionCopy.Get(),0,0,0,0,velocity.Get(),0,&region);
        motionBefore=original;pass=cmd;
        const View corrected{reinterpret_cast<UINT64>(motionView.Get())};
        rt->update_texture_bindings("LIGHTWARDEN_MOTION",corrected,corrected);
        return 1;
    }
    LONG align(Runtime *rt,Command *cmd,View original,View alt,UINT64 source,UINT w,UINT h,UINT W,UINT H){
        if(alt!=original)return 3;
        auto srv=reinterpret_cast<ID3D11ShaderResourceView*>(original.handle);
        D3D11_SHADER_RESOURCE_VIEW_DESC sd{};srv->GetDesc(&sd);
        if(sd.Format!=DXGI_FORMAT_R24_UNORM_X8_TYPELESS||sd.ViewDimension!=D3D11_SRV_DIMENSION_TEXTURE2D)return 3;
        ComPtr<ID3D11Resource> resource;
        ComPtr<ID3D11Texture2D> z;
        srv->GetResource(&resource);
        if(FAILED(resource.As(&z)))return 3;
        D3D11_TEXTURE2D_DESC d{};z->GetDesc(&d);
        if(d.Format!=DXGI_FORMAT_R24G8_TYPELESS||d.Width!=W||d.Height!=H||d.SampleDesc.Count!=1||d.MipLevels!=1||d.ArraySize!=1)return 3;
        // A game depth buffer must be the one DLSS just used. "Copy depth
        // buffer before clear operations" binds Generic Depth's own copy,
        // which has no depth-stencil binding and keeps the same layout.
        if((d.BindFlags&D3D11_BIND_DEPTH_STENCIL)&&reinterpret_cast<UINT64>(z.Get())!=source)return 3;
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
        if(runtime==rt)finish(rt,pass,&c);
        LONG next=InterlockedCompareExchange(&c.depthSeq,0,0);
        const bool expired=!next||GetTickCount64()-c.depthTick>250;
        if(expired||(next&1)||next==consumed)
            c.depthStatus=c.motionStatus=0;
        else if(next!=observed)
            c.depthStatus=c.motionStatus=rt->get_effects_state()?8:7;
        observed=0;
        consumed=next;
        if(expired)reset(rt);
    }
} static sceneDepth;
