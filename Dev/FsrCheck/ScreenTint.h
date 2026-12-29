#pragma once
namespace layers {
// Original-window SDR only. One group measures the *current* image pair
// before the HUD is restored. No readback or previous-frame colour state.
struct ScreenTint {
    ComPtr<ID3D11ComputeShader> shader;
    ComPtr<ID3D11UnorderedAccessView> result;
    ComPtr<ID3D11ShaderResourceView> view;
    bool init(ID3D11Device* device,DXGI_FORMAT format){
        D3D11_FEATURE_DATA_FORMAT_SUPPORT2 support{format};
        if(format!=DXGI_FORMAT_R8G8B8A8_UNORM||
           FAILED(device->CheckFeatureSupport(D3D11_FEATURE_FORMAT_SUPPORT2,&support,sizeof(support)))||
           !(support.OutFormatSupport2&D3D11_FORMAT_SUPPORT2_UAV_TYPED_LOAD))return false;
        const char source[]=R"(
            cbuffer P:register(b0){float4 k;};
            Texture2D<float4> scene:register(t0),finalColor:register(t1);
            RWBuffer<float4> tint:register(u0);
            groupshared uint changed,shifted,scaled;
            [numthreads(256,1,1)] void main(uint index:SV_GroupIndex){
                if(index==0){changed=shifted=scaled=0;}
                GroupMemoryBarrierWithGroupSync();
                uint w,h;scene.GetDimensions(w,h);
                uint2 at=uint2(w,h)/3;
                float3 a=scene[at].rgb,b=finalColor[at].rgb;
                float3 bias=b-a;
                float gain=dot(a,a)>.04?dot(a,b)/dot(a,a):0;
                uint3 matches=0;
                if(k.y>0){
                    for(uint j=index;j<2304;j+=256){
                        uint2 p=(uint2(j%64,j/64)*2+1)*uint2(w,h)/uint2(128,72);
                        float4 raw=scene[p];float3 finalRgb=finalColor[p].rgb;
                        if(all(abs(raw.rgb-finalRgb)<=k.w))continue;
                        matches.z++;
                        if(k.x>0&&raw.a<.5)continue;
                        if(all(abs(saturate(raw.rgb+bias)-finalRgb)<=k.w))matches.x++;
                        if(all(abs(saturate(raw.rgb*gain)-finalRgb)<=k.w*3))matches.y++;
                    }
                }
                InterlockedAdd(shifted,matches.x);InterlockedAdd(scaled,matches.y);InterlockedAdd(changed,matches.z);
                GroupMemoryBarrierWithGroupSync();
                if(index==0){
                    // Only a near-global change (>95%) with a common transform
                    // over >=80% of the grid. Leave room for the actual HUD.
                    float4 value=0;
                    if(changed>2188){
                        if(shifted>=1844&&all(abs(bias)<.25))value=float4(bias,1);
                        if(scaled>=1844&&gain>.05&&gain<2&&(scaled>shifted||value.w==0))value=float4(0,0,0,gain);
                    }
                    tint[0]=value;
                }
            })";
        D3D11_BUFFER_DESC desc{};
        desc.ByteWidth=16;desc.BindFlags=D3D11_BIND_UNORDERED_ACCESS|D3D11_BIND_SHADER_RESOURCE;
        ComPtr<ID3D11Buffer> buffer;
        D3D11_UNORDERED_ACCESS_VIEW_DESC output{};
        output.ViewDimension=D3D11_UAV_DIMENSION_BUFFER;
        output.Format=DXGI_FORMAT_R32G32B32A32_FLOAT;output.Buffer.NumElements=1;
        D3D11_SHADER_RESOURCE_VIEW_DESC input{};
        input.ViewDimension=D3D11_SRV_DIMENSION_BUFFER;
        input.Format=output.Format;input.Buffer.NumElements=1;
        return SUCCEEDED(shaders::create(device,source,sizeof(source)-1,nullptr,&shader))&&
               SUCCEEDED(device->CreateBuffer(&desc,nullptr,&buffer))&&
               SUCCEEDED(device->CreateUnorderedAccessView(buffer.Get(),&output,&result))&&
               SUCCEEDED(device->CreateShaderResourceView(buffer.Get(),&input,&view));
    }
    void measure(ID3D11DeviceContext* context,UINT slot){
        context->CSSetShader(shader.Get(),nullptr,0);
        context->CSSetUnorderedAccessViews(0,1,result.GetAddressOf(),nullptr);
        context->Dispatch(1,1,1);
        ID3D11UnorderedAccessView* empty{};
        context->CSSetUnorderedAccessViews(0,1,&empty,nullptr);
        context->CSSetShaderResources(slot,1,view.GetAddressOf());
    }
};
}
