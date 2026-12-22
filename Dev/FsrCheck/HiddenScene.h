#pragma once
// RenoDX HDR10 lets the game draw into a private FP16 image and only writes the
// back buffer in its own Present callback, with one full-screen draw (#19).
// The picture without HUD exists in that private image, in RenoDX's encoding.
// Copy it before the HUD, then repeat the same draw on the copy. ReShade 6.6.2
// and later restore the draw's state before our overlay callback. Everything
// else is refused and the caller keeps using the finished image.
// With a game brightness other than 50 the scene and the HUD meet in an ordinary
// texture first, and one more full-screen draw brings it to the private image.
// Keep that texture without HUD and repeat this draw as well.
struct HiddenScene {
    ComPtr<ID3D11Texture2D> source;
    bool taken{},ended{};

    void nextFrame(){taken=ended=false;game.Reset();}
    bool waiting()const{return game!=nullptr;}
    void closeGame(){game.Reset();}
    // Also called again when an effect refreshed the scene before the HUD.
    bool takeGame(ID3D11DeviceContext* raw,ID3D11Texture2D* color){
        if(!source||!color||color==source.Get())return false;
        D3D11_TEXTURE2D_DESC d{},old{};color->GetDesc(&d);
        if(clean)clean->GetDesc(&old);
        if(!clean||d.Width!=old.Width||d.Height!=old.Height||d.Format!=old.Format){
            clean.Reset();cleanView.Reset();
            d.BindFlags=D3D11_BIND_SHADER_RESOURCE;d.Usage=D3D11_USAGE_DEFAULT;d.CPUAccessFlags=d.MiscFlags=0;
            ComPtr<ID3D11Device> device;raw->GetDevice(&device);
            if(FAILED(device->CreateTexture2D(&d,nullptr,&clean)))return false;
        }
        raw->CopyResource(clean.Get(),color);
        game=color;taken=false;
        return true;
    }
    // Before a draw of the game. Only the draw that reads the kept texture and
    // writes the private image counts. The last one of a frame wins.
    template<class Draw> void repeat(ID3D11DeviceContext* raw,Draw&& draw){
        if(!game)return;
        ComPtr<ID3D11RenderTargetView> to;ComPtr<ID3D11DepthStencilView> depth;
        ID3D11RenderTargetView* old[D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT]{};
        raw->OMGetRenderTargets(1,&to,nullptr);
        if(!to)return;
        ComPtr<ID3D11Resource> resource;to->GetResource(&resource);
        if(resource.Get()!=source.Get())return;
        UINT slot=0;ComPtr<ID3D11ShaderResourceView> view;
        for(;slot<4;slot++){
            raw->PSGetShaderResources(slot,1,view.ReleaseAndGetAddressOf());
            if(!view)continue;
            view->GetResource(&resource);
            if(resource.Get()==game.Get())break;
        }
        if(slot==4)return;
        raw->OMGetRenderTargets(D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT,old,&depth);
        bool single=!depth;
        for(UINT i=1;i<D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT;i++)if(old[i])single=false;
        D3D11_SHADER_RESOURCE_VIEW_DESC wanted{},have{};view->GetDesc(&wanted);
        if(cleanView)cleanView->GetDesc(&have);
        ComPtr<ID3D11Device> device;raw->GetDevice(&device);
        if(single&&(!cleanView||memcmp(&wanted,&have,sizeof(have)))){
            cleanView.Reset();
            single=SUCCEEDED(device->CreateShaderResourceView(clean.Get(),&wanted,&cleanView));
        }
        if(single&&create(raw,scene)&&scene.target){
            raw->OMSetRenderTargets(1,scene.target.GetAddressOf(),nullptr);
            raw->PSSetShaderResources(slot,1,cleanView.GetAddressOf());
            draw();
            raw->PSSetShaderResources(slot,1,view.GetAddressOf());
            raw->OMSetRenderTargets(D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT,old,depth.Get());
            taken=true;
        }
        for(auto item:old)if(item)item->Release();
    }
    // The image counts only if the game itself draws into it. A texture that an
    // effect happens to sample never does.
    void confirm(ID3D11DeviceContext* raw){
        if(!source||confirmed)return;
        ComPtr<ID3D11RenderTargetView> view;
        raw->OMGetRenderTargets(1,&view,nullptr);
        if(!view)return;
        ComPtr<ID3D11Resource> image;view->GetResource(&image);
        confirmed=image.Get()==source.Get();
    }
    bool takeScene(ID3D11DeviceContext* raw){
        confirm(raw);
        return taken=confirmed&&copy(raw,scene);
    }
    bool takeEnd(ID3D11DeviceContext* raw){return ended=taken&&copy(raw,end);}

    // Overlay callback. Returns true when both requested pictures were written.
    bool resolve(ID3D11DeviceContext* raw,const D3D11_TEXTURE2D_DESC& output,ID3D11Texture2D* sceneTarget,ID3D11Texture2D* endTarget){
        ComPtr<ID3D11ShaderResourceView> view;
        raw->PSGetShaderResources(0,1,&view);
        if(!view||!fullscreenDraw(raw))return false;
        ComPtr<ID3D11Resource> resource;view->GetResource(&resource);
        ComPtr<ID3D11Texture2D> image;
        if(FAILED(resource.As(&image)))return false;
        if(image!=source){
            // First frame, or RenoDX rebuilt its image. Usable from the next frame on.
            D3D11_TEXTURE2D_DESC d{};image->GetDesc(&d);
            view->GetDesc(&viewDesc);
            if(d.Width==output.Width&&d.Height==output.Height&&d.SampleDesc.Count==1&&d.ArraySize==1&&d.MipLevels==1&&
               viewDesc.ViewDimension==D3D11_SRV_DIMENSION_TEXTURE2D){
                source=image;sourceDesc=d;confirmed=false;
                scene={};end={};
            }
            return false;
        }
        if(!taken||!prepare(raw,output))return false;
        UINT ports=D3D11_VIEWPORT_AND_SCISSORRECT_OBJECT_COUNT_PER_PIPELINE;
        D3D11_VIEWPORT oldPorts[D3D11_VIEWPORT_AND_SCISSORRECT_OBJECT_COUNT_PER_PIPELINE]{};
        raw->RSGetViewports(&ports,oldPorts);
        ID3D11RenderTargetView* oldTargets[D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT]{};
        ComPtr<ID3D11DepthStencilView> oldDepth;
        raw->OMGetRenderTargets(D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT,oldTargets,&oldDepth);
        const D3D11_VIEWPORT port{0,0,float(output.Width),float(output.Height),0,1};
        raw->RSSetViewports(1,&port);
        raw->OMSetRenderTargets(1,target.GetAddressOf(),nullptr);
        auto draw=[&](Copy& from,ID3D11Texture2D* to){
            raw->PSSetShaderResources(0,1,from.view.GetAddressOf());
            raw->Draw(3,0);
            raw->CopyResource(to,encoded.Get());
        };
        draw(scene,sceneTarget);
        if(ended)draw(end,endTarget);
        raw->PSSetShaderResources(0,1,view.GetAddressOf());
        raw->OMSetRenderTargets(D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT,oldTargets,oldDepth.Get());
        raw->RSSetViewports(ports,oldPorts);
        for(auto old:oldTargets)if(old)old->Release();
        return true;
    }
private:
    struct Copy {
        ComPtr<ID3D11Texture2D> image;
        ComPtr<ID3D11ShaderResourceView> view;
        ComPtr<ID3D11RenderTargetView> target;
    } scene,end;
    ComPtr<ID3D11Texture2D> game,clean;
    ComPtr<ID3D11ShaderResourceView> cleanView;
    ComPtr<ID3D11Texture2D> encoded;
    ComPtr<ID3D11RenderTargetView> target;
    D3D11_TEXTURE2D_DESC sourceDesc{};
    D3D11_SHADER_RESOURCE_VIEW_DESC viewDesc{};
    bool confirmed{};

    bool create(ID3D11DeviceContext* raw,Copy& to){
        if(!to.view){
            ComPtr<ID3D11Device> device;raw->GetDevice(&device);
            auto d=sourceDesc;
            d.BindFlags=D3D11_BIND_SHADER_RESOURCE|D3D11_BIND_RENDER_TARGET;d.Usage=D3D11_USAGE_DEFAULT;d.CPUAccessFlags=d.MiscFlags=0;
            if(FAILED(device->CreateTexture2D(&d,nullptr,&to.image))||
               FAILED(device->CreateShaderResourceView(to.image.Get(),&viewDesc,&to.view))){to={};return false;}
            CD3D11_RENDER_TARGET_VIEW_DESC r(D3D11_RTV_DIMENSION_TEXTURE2D,viewDesc.Format);
            device->CreateRenderTargetView(to.image.Get(),&r,&to.target);
        }
        return true;
    }
    bool copy(ID3D11DeviceContext* raw,Copy& to){
        if(!create(raw,to))return false;
        raw->CopyResource(to.image.Get(),source.Get());
        return true;
    }
    bool prepare(ID3D11DeviceContext* raw,const D3D11_TEXTURE2D_DESC& output){
        if(target)return true;
        ComPtr<ID3D11Device> device;raw->GetDevice(&device);
        auto d=output;
        d.BindFlags=D3D11_BIND_RENDER_TARGET;d.Usage=D3D11_USAGE_DEFAULT;d.CPUAccessFlags=d.MiscFlags=0;
        if(FAILED(device->CreateTexture2D(&d,nullptr,&encoded))||
           FAILED(device->CreateRenderTargetView(encoded.Get(),nullptr,&target))){encoded.Reset();return false;}
        return true;
    }
    static bool fullscreenDraw(ID3D11DeviceContext* raw){
        D3D11_PRIMITIVE_TOPOLOGY topology{};raw->IAGetPrimitiveTopology(&topology);
        ComPtr<ID3D11InputLayout> layout;raw->IAGetInputLayout(&layout);
        ComPtr<ID3D11VertexShader> vs;raw->VSGetShader(&vs,nullptr,nullptr);
        ComPtr<ID3D11PixelShader> ps;raw->PSGetShader(&ps,nullptr,nullptr);
        ComPtr<ID3D11GeometryShader> gs;raw->GSGetShader(&gs,nullptr,nullptr);
        ComPtr<ID3D11HullShader> hs;raw->HSGetShader(&hs,nullptr,nullptr);
        ComPtr<ID3D11DomainShader> ds;raw->DSGetShader(&ds,nullptr,nullptr);
        return topology==D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST&&!layout&&vs&&ps&&!gs&&!hs&&!ds;
    }
};
