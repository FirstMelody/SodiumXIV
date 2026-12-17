#pragma once

static int testUiState(ID3D11Device* device,ID3D11DeviceContext* context,ID3D11RenderTargetView* target,UINT width,UINT height){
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
    const char draws[]=R"(
        float4 vs(uint vertex:SV_VertexID):SV_Position{return float4(vertex==2?3:-1,vertex==1?3:-1,0,1);}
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
    printf("PASS: OM UAV and stream output guards, PS alias isolation, straight and premultiplied RGBA8 ramps\n");
    return 0;
}
