#include "HostApi.h"
#include <wrl/client.h>
#include <sl.h>
#include <sl_dlss_g.h>
#include <sl_reflex.h>
#include <sl_pcl.h>
using Microsoft::WRL::ComPtr;
#include "Backend.h"
#include <cstdio>

// A tiny interposer in the test executable. No vendor runtime is installed.
using R=sl::Result;
using B=sodium::BindFailure;
static unsigned fault{},calls{};
static R injected=R::eErrorFeatureMissing;
extern "C" R testDevice(void*){return fault==B::SetDevice?injected:R::eOk;}
extern "C" R testUpgrade(void**){return fault==B::Upgrade?injected:R::eOk;}
extern "C" void testStub(){}
extern "C" R testFeature(sl::Feature,const char* name,void*& fn){
    static constexpr const char* order[]={"slDLSSGSetOptions","slDLSSGGetState","slReflexSetOptions","slReflexSleep","slPCLSetMarker"};
    if(calls>=std::size(order)||strcmp(name,order[calls]))return R::eErrorInvalidParameter;
    if(B::SetOptions+calls++==fault)return injected;
    fn=reinterpret_cast<void*>(&testStub);
    return R::eOk;
}
#pragma comment(linker,"/export:slSetD3DDevice=testDevice")
#pragma comment(linker,"/export:slUpgradeInterface=testUpgrade")
#pragma comment(linker,"/export:slGetFeatureFunction=testFeature")
#pragma comment(linker,"/export:slGetNewFrameToken=testStub")
#pragma comment(linker,"/export:slSetConstants=testStub")
#pragma comment(linker,"/export:slSetTagForFrame=testStub")

int main(){
    ComPtr<IDXGIFactory2> factory;
    if(FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))))return 1;
    for(unsigned step=B::SetDevice;step<=B::Upgrade;++step){
        for(R code:{R::eErrorFeatureMissing,R::eErrorInvalidIntegration,R::eOk}){
            fault=step;calls=0;injected=code;
            sodium::Backend backend;
            // Only testDevice receives this non-null opaque token.
            auto result=backend.bind(GetModuleHandleW(nullptr),reinterpret_cast<ID3D12Device*>(&fault),factory);
            auto& b=backend.binding;
            if(code==R::eOk&&(step==B::SetDevice||step==B::Upgrade)){
                if(result!=R::eOk||b.step||calls!=5)return 2;
                continue;
            }
            if(b.step!=step||b.raw!=UINT(code))return 3;
            if(code==R::eOk){
                if(result!=R::eErrorMissingOrInvalidAPI||!(b.flags&B::MissingPointer))return 4;
            }else if(result!=code||b.flags&B::MissingPointer)return 5;
        }
    }
    puts("PASS Streamline device, five feature lookups, null outputs, upgrade and raw SDK results");
    return 0;
}
