#pragma once
// Producer-side only. The two callbacks run around the editor's background
// channel, before the foreground submission marker. Never retain a back buffer.
struct WorldGuides {
    enum class Phase { idle, started, complete, invalid } phase{};
    UINT64 id{};
    unsigned idle{};
    struct Scratch {
        ComPtr<ID3D11Texture2D> image[3];
        ComPtr<ID3D11ShaderResourceView> view[3];
        ComPtr<ID3D11CommandList> commands[3];
        bool init(ID3D11Device* dev,D3D11_TEXTURE2D_DESC d){
            d.BindFlags=D3D11_BIND_SHADER_RESOURCE;
            d.Usage=D3D11_USAGE_DEFAULT;
            d.CPUAccessFlags=d.MiscFlags=0;
            for(int i=0;i<3;++i)
                if(FAILED(dev->CreateTexture2D(&d,nullptr,&image[i]))||
                   FAILED(dev->CreateShaderResourceView(image[i].Get(),nullptr,&view[i])))return false;
            return true;
        }
    } scratch;
    static ComPtr<ID3D11ComputeShader> compile(ID3D11Device* dev){
        static constexpr char code[]=R"(
            Texture2D<float4> prior:register(t0), marked:register(t1), scene:register(t2), last:register(t3);
            RWTexture2D<float4> clean:register(u0), ui:register(u1);
            [numthreads(8,8,1)] void main(uint3 p:SV_DispatchThreadID){
                float3 a=prior[p.xy].rgb, b=marked[p.xy].rgb;
                if(all(a==b))return;
                // Keep earlier HUD, later windows and post-processed colours
                // in the normal compositor. Preserve the rasterized AA fringe.
                if(any(scene[p.xy].rgb!=a)||any(last[p.xy].rgb!=b))return;
                clean[p.xy]=float4(b,1);
                ui[p.xy]=0;
            })";
        ComPtr<ID3D11ComputeShader> shader;
        shaders::create(dev,code,sizeof(code)-1,nullptr,&shader);
        return shader;
    }
    void reset(){
        phase=Phase::idle;
        if(scratch.image[0]&&++idle>=120)scratch={};
    }
    bool mark(ID3D11Device* dev,ID3D11DeviceContext* ctx,ID3D11Texture2D* back,UINT w,UINT h,bool begin){
        const auto previous=phase;
        phase=Phase::invalid;
        if(!back||previous!=(begin?Phase::idle:Phase::started))return false;
        D3D11_TEXTURE2D_DESC d{};
        back->GetDesc(&d);
        if(d.Width!=w||d.Height!=h||d.Format!=DXGI_FORMAT_R8G8B8A8_UNORM||
           d.SampleDesc.Count!=1||d.MipLevels!=1||d.ArraySize!=1)return false;
        ComPtr<ID3D11RenderTargetView> target;
        ctx->OMGetRenderTargets(1,&target,nullptr);
        if(!target)return false;
        ComPtr<ID3D11Resource> resource;
        target->GetResource(&resource);
        if(resource.Get()!=back)return false;
        if(begin){
            id=layers::bufferId(back,true);
            if(!id)return false;
            if(!scratch.image[0]&&!scratch.init(dev,d)){scratch={};return false;}
        }else if(layers::bufferId(back)!=id)return false;
        ctx->CopyResource(scratch.image[begin?0:1].Get(),back);
        phase=begin?Phase::started:Phase::complete;
        idle=0;
        return true;
    }
    UINT64 take(){
        const auto result=phase==Phase::complete?id:0;
        phase=Phase::idle;
        return result;
    }
    bool apply(ID3D11Device* dev,ID3D11DeviceContext* ctx,Surface* input,ID3D11ComputeShader* shader,int slot){
        if(!shader||!scratch.image[2]||!input[0].finalView||!input[5].uav||!input[3].uav)return false;
        auto& list=scratch.commands[slot];
        if(!list){
            ComPtr<ID3D11DeviceContext> rec;
            if(FAILED(dev->CreateDeferredContext(0,&rec)))return false;
            D3D11_TEXTURE2D_DESC d{};
            scratch.image[2]->GetDesc(&d);
            rec->CopyResource(scratch.image[2].Get(),input[5].image.Get());
            rec->CSSetShader(shader,nullptr,0);
            ID3D11ShaderResourceView* views[]={scratch.view[0].Get(),scratch.view[1].Get(),
                scratch.view[2].Get(),input[0].finalView.Get()};
            ID3D11UnorderedAccessView* outputs[]={input[5].uav.Get(),input[3].uav.Get()};
            rec->CSSetShaderResources(0,4,views);
            rec->CSSetUnorderedAccessViews(0,2,outputs,nullptr);
            rec->Dispatch((d.Width+7)/8,(d.Height+7)/8,1);
            if(FAILED(rec->FinishCommandList(FALSE,&list)))return false;
        }
        ctx->ExecuteCommandList(list.Get(),TRUE);
        return true;
    }
};
