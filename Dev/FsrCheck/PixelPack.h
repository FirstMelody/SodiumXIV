#pragma once
#include <DirectXPackedVector.h>
#include <cmath>
#include <vector>

// RGB10 output keeps its interface layer in RGBA16F. Tests describe both in packed RGB10.
inline UINT64 halfPixel(UINT c){
    using namespace DirectX::PackedVector;
    const float v[]{(c&1023)/1023.f,(c>>10&1023)/1023.f,(c>>20&1023)/1023.f,(c>>30)/3.f};
    UINT64 result=0;
    for(int i=0;i<4;i++)result|=UINT64(XMConvertFloatToHalf(v[i]))<<(16*i);
    return result;
}
inline UINT packedPixel(UINT64 h){
    using namespace DirectX::PackedVector;
    UINT result=0;
    for(int i=0;i<4;i++)result|=UINT(std::lround(XMConvertHalfToFloat(UINT16(h>>(16*i)))*(i==3?3:1023)))<<(10*i);
    return result;
}
inline void uploadPixels(ID3D11DeviceContext* ctx,ID3D11Texture2D* target,const D3D11_BOX* box,const UINT* data,UINT pitch){
    D3D11_TEXTURE2D_DESC d{};target->GetDesc(&d);
    if(d.Format!=DXGI_FORMAT_R16G16B16A16_FLOAT){ctx->UpdateSubresource(target,0,box,data,pitch,0);return;}
    std::vector<UINT64> wide(pitch/4*(box?box->bottom-box->top:d.Height));
    for(size_t i=0;i<wide.size();i++)wide[i]=halfPixel(data[i]);
    ctx->UpdateSubresource(target,0,box,wide.data(),pitch*2,0);
}
