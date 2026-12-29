#pragma once
namespace layers {
struct UiStats {
    UINT changed,invalid,mismatch,faint;
};
struct UiHealth {
    UINT bad{},good{},wide{},swaps{},burst{};
    bool binary{},unsafe{},soften{},previous{},periodic{};
    // Keep the normal survey cheap. An unsafe composite still gets rendered
    // off-screen in unified mode, so verify its recovery on fresh GPU samples.
    UINT intervalMs()const{
        if(burst||(unsafe&&good))return 0;
        return unsafe?200:1000;
    }
    void observe(const UiStats& sample,bool native,bool midpoint=false){
        const bool failed=sample.invalid>=3||sample.mismatch>=12;
        // MIDPOINT checks exact final RGB at covered pixels. It has no
        // separated alpha or faint-colour histogram. Coverage alone cannot
        // prove that the original and interpolated HUD disagree.
        const bool flooded=!midpoint&&!native&&sample.changed>2188&&sample.faint<sample.changed/3;
        if(failed!=previous){
            if(!swaps)burst=6;
            if(++swaps>=4)periodic=unsafe=binary=true;
        }else swaps=0;
        previous=failed;
        if(failed){
            good=0;
            if(++bad>=2)binary=true;
            if(bad>=4)unsafe=true;
        }else{
            bad=0;
            if(!flooded&&++good>=5){
                unsafe=binary=periodic=false;
                swaps=good=0;
            }
        }
        if(flooded){
            good=0;
            if(++wide>=4)unsafe=true;
        }else wide=0;
        if(sample.faint>256&&sample.faint*2>sample.changed)soften=true;
        else if(sample.faint<64)soften=false;
        if(burst)--burst;
    }
};

struct CandidateCheck {
    UINT stable{},cooldown{};
    bool ready()const{return stable>=3;}
    void observe(const UiStats& sample){
        if(sample.changed>1036||sample.invalid||sample.mismatch>2){stable=0;cooldown=120;}
        else if(stable<3)++stable;
    }
};

struct Coverage {
    ComPtr<ID3D11CommandList> lists[2][3];
    ComPtr<ID3D11Buffer> read;
    UINT64 next{},due{};
    bool native{},paired{};
    bool init(ID3D11Device* device,Surface* first,Surface* second,ID3D11Buffer* params,
              ID3D11Texture2D* scene,ID3D11Texture2D* before,Surface* third=nullptr,ID3D11ShaderResourceView* tint=nullptr){
        const char source[]=R"(
            cbuffer P:register(b0){float4 k;float4 m;};
            Texture2D<float4> scene:register(t0),pre:register(t1),clean:register(t2),ui:register(t3),finalColor:register(t4);
            RWBuffer<uint> count:register(u0);
            groupshared uint changed,invalid,mismatch,faint;
            Buffer<float4> tint:register(t5);
            [numthreads(256,1,1)] void main(uint index:SV_GroupIndex){
                if(index==0){changed=0;invalid=0;mismatch=0;faint=0;}
                GroupMemoryBarrierWithGroupSync();
                uint width,height;clean.GetDimensions(width,height);
                uint4 totals=0;
                for(uint j=index;j<2304;j+=256){
                    uint2 p=(uint2(j%64,j/64)*2+1)*uint2(width,height)/uint2(128,72);
                    float4 raw=scene[p],layer=ui[p];
                    float3 delta=abs(raw.rgb-pre[p].rgb);
                    #ifdef MIDPOINT
                    bool hud=k.x>0&&raw.a<.5;
                    if(hud||any(delta>k.w)){
                        totals.x++;
                        float3 finalRgb=finalColor[p].rgb;
                        #ifdef TINT
                        float4 t=tint[0];
                        if(!hud&&t.w>0&&all(abs(saturate(raw.rgb*t.w+t.xyz)-finalRgb)<=k.w*(t.w==1?1:3)))continue;
                        #endif
                        if(any(abs(layer.rgb-finalRgb)>2.0/255))totals.z++;
                    }
                    #else
                    if((k.x>0&&raw.a<.5)||any(delta>k.w))totals.x++;
                    if(any(delta>k.w)&&all(delta<20.0/255))totals.w++;
                    bool premul=k.z>.5;
                    if((layer.a==0&&any(layer.rgb>0))||(premul&&any(layer.rgb>layer.a+k.w)))totals.y++;
                    float3 result=clean[p].rgb*(1-layer.a)+layer.rgb*(premul?1:layer.a);
                    if(any(abs(result-finalColor[p].rgb)>2.0/255))totals.z++;
                    #endif
                }
                InterlockedAdd(changed,totals.x);InterlockedAdd(invalid,totals.y);
                InterlockedAdd(mismatch,totals.z);InterlockedAdd(faint,totals.w);
                GroupMemoryBarrierWithGroupSync();
                if(index==0){count[0]=changed;count[1]=invalid;count[2]=mismatch;count[3]=faint;}
            })";
        ComPtr<ID3D11ComputeShader> shader;
        ComPtr<ID3D11DeviceContext> deferred;
        ComPtr<ID3D11Buffer> result;
        D3D11_BUFFER_DESC desc{};desc.ByteWidth=sizeof(UiStats);desc.BindFlags=D3D11_BIND_UNORDERED_ACCESS;
        D3D11_UNORDERED_ACCESS_VIEW_DESC view{};view.ViewDimension=D3D11_UAV_DIMENSION_BUFFER;
        view.Format=DXGI_FORMAT_R32_UINT;view.Buffer.NumElements=4;
        ComPtr<ID3D11UnorderedAccessView> output;
        const D3D_SHADER_MACRO standalone[]={{"MIDPOINT","1"},{tint?"TINT":nullptr,tint?"1":nullptr},{nullptr,nullptr}};
        if(FAILED(shaders::create(device,source,sizeof(source)-1,second?nullptr:standalone,&shader))||
           FAILED(device->CreateDeferredContext(0,&deferred))||FAILED(device->CreateBuffer(&desc,nullptr,&result))||
           FAILED(device->CreateUnorderedAccessView(result.Get(),&view,&output)))return false;
        desc.Usage=D3D11_USAGE_STAGING;desc.BindFlags=0;desc.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
        if(FAILED(device->CreateBuffer(&desc,nullptr,&read)))return false;
        for(int pair=0;pair<=(scene&&before?1:0);++pair)for(int slot=0;slot<(third?3:2);++slot){
            auto surfaces=slot==2?third:slot&&second?second:first;
            auto clean=surfaces[5].image.Get(),last=surfaces[slot&&!second?4:0].image.Get();
            ID3D11Texture2D* sources[]={pair?scene:clean,pair?before:last,clean,surfaces[3].image.Get(),last};
            ComPtr<ID3D11ShaderResourceView> views[5];
            ID3D11ShaderResourceView* raw[5]{};
            for(int index=0;index<5;++index){
                if(FAILED(device->CreateShaderResourceView(sources[index],nullptr,&views[index])))return false;
                raw[index]=views[index].Get();
            }
            deferred->CSSetShader(shader.Get(),nullptr,0);
            deferred->CSSetConstantBuffers(0,1,&params);
            deferred->CSSetShaderResources(0,5,raw);
            if(!second)deferred->CSSetShaderResources(5,1,&tint);
            deferred->CSSetUnorderedAccessViews(0,1,output.GetAddressOf(),nullptr);
            deferred->Dispatch(1,1,1);
            deferred->CopyResource(read.Get(),result.Get());
            if(FAILED(deferred->FinishCommandList(FALSE,&lists[pair][slot])))return false;
        }
        return true;
    }
};
}
