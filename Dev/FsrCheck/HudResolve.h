#pragma once
// The game's final blit can apply an arbitrary brightness transform. Compare
// both HUD samples BEFORE that blit, then take unchanged pixels from its
// actual output. Alpha records HUD coverage for later overlay extraction.
struct HudResolve {
    ComPtr<ID3D11ComputeShader> shader;
    ComPtr<ID3D11Texture2D> pre,post,standalone;
    ComPtr<ID3D11CommandList> lists[3];
    ID3D11Texture2D *first{},*thirdImage{};
    int slotIndex(const Surface* set)const{
        auto p=set[5].image.Get();
        return p==first?0:p==thirdImage?2:1;
    }
    DXGI_FORMAT format{};
    void compile(ID3D11Device* dev,bool wide=false){
        const char source[]=R"(
            Texture2D<float4> pre:register(t0),post:register(t1),blit:register(t2);
            RWTexture2D<float4> clean:register(u0);
            [numthreads(8,8,1)] void main(uint3 id:SV_DispatchThreadID){
                float3 a=pre[id.xy].rgb,b=post[id.xy].rgb;
                bool hud=any(abs(a-b)>(WIDE?0.0:0.5/255.0));
                // RenoDX can render the game UI in a different colour space
                // from its final PQ blit. Use that intermediate for coverage
                // only. Never inject its raw RGB into the HDR back buffer.
                clean[id.xy]=float4(hud&&!WIDE?a:blit[id.xy].rgb,hud?0:1);
            })";
        ComPtr<ID3DBlob> code;
        D3D_SHADER_MACRO macros[]={{"WIDE",wide?"1":"0"},{}};
        if(SUCCEEDED(D3DCompile(source,sizeof(source)-1,nullptr,macros,nullptr,"main","cs_5_0",0,0,&code,nullptr)))
            dev->CreateComputeShader(code->GetBufferPointer(),code->GetBufferSize(),nullptr,&shader);
    }
    bool prepare(ID3D11Device* dev,Surface* input,Surface* work,DXGI_FORMAT fmt,Surface* third=nullptr){
        if(!shader)return false;
        if(format==fmt)return lists[0]!=nullptr;
        format=fmt;
        for(auto& l:lists)l.Reset();
        pre.Reset();post.Reset();
        first=input[5].image.Get();
        thirdImage=third?third[5].image.Get():nullptr;
        D3D11_TEXTURE2D_DESC d{};first->GetDesc(&d);
        d.MiscFlags=0;d.BindFlags=D3D11_BIND_SHADER_RESOURCE;
        if(!work&&!standalone&&FAILED(dev->CreateTexture2D(&d,nullptr,&standalone)))return false;
        d.Format=fmt;
        ComPtr<ID3D11DeviceContext> deferred;
        if(FAILED(dev->CreateTexture2D(&d,nullptr,&pre))||FAILED(dev->CreateTexture2D(&d,nullptr,&post))||
           FAILED(dev->CreateDeferredContext(0,&deferred)))return false;
        for(int i=third?2:work?1:0;i>=0;--i){
            auto slot=i==2?third:i?work:input;
            ComPtr<ID3D11ShaderResourceView> views[3];
            ID3D11ShaderResourceView* raw[3]{};
            ID3D11Texture2D* src[]={pre.Get(),post.Get(),work?slot[0].image.Get():standalone.Get()};
            for(int j=0;j<3;j++){
                if(FAILED(dev->CreateShaderResourceView(src[j],nullptr,&views[j])))return false;
                raw[j]=views[j].Get();
            }
            deferred->CSSetShader(shader.Get(),nullptr,0);
            deferred->CSSetShaderResources(0,3,raw);
            deferred->CSSetUnorderedAccessViews(0,1,slot[5].uav.GetAddressOf(),nullptr);
            deferred->Dispatch((d.Width+7)/8,(d.Height+7)/8,1);
            if(FAILED(deferred->FinishCommandList(FALSE,&lists[i])))return false;
        }
        return true;
    }
};
