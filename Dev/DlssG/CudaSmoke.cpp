// Standalone SM86 convolution check. No game, Intel DLL or swapchain required.
#include <cuda.h>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include "xefg_cuda_params.h"

static void check(CUresult result,int line){
    if(result==CUDA_SUCCESS)return;
    const char* msg=nullptr;
    cuGetErrorString(result,&msg);
    fprintf(stderr,"CUDA line %d: %s\n",line,msg?msg:"unknown");
    exit(1);
}
#define GPU(call) check((call),__LINE__)

static CUtexObject texture(CUDA_RESOURCE_DESC desc){
    CUDA_TEXTURE_DESC params{};
    params.flags=CU_TRSF_READ_AS_INTEGER;
    for(auto& mode:params.addressMode)mode=CU_TR_ADDRESS_MODE_BORDER;
    CUtexObject obj{};
    GPU(cuTexObjectCreate(&obj,&desc,&params,nullptr));
    return obj;
}
static CUtexObject linear(unsigned word,unsigned count){
    CUDA_RESOURCE_DESC d{};
    d.resType=CU_RESOURCE_TYPE_LINEAR;
    auto& l=d.res.linear;
    l.format=CU_AD_FORMAT_UNSIGNED_INT32;
    l.numChannels=4;
    l.sizeInBytes=count*16;
    GPU(cuMemAlloc(&l.devPtr,l.sizeInBytes));
    GPU(cuMemsetD32(l.devPtr,word,count*4));
    return texture(d);
}
int main(){
    GPU(cuInit(0));
    int count=0;
    GPU(cuDeviceGetCount(&count));
    CUdevice device{};
    bool found=false;
    for(int i=0;i<count;++i){
        GPU(cuDeviceGet(&device,i));
        int major{},minor{};
        GPU(cuDeviceGetAttribute(&major,CU_DEVICE_ATTRIBUTE_COMPUTE_CAPABILITY_MAJOR,device));
        GPU(cuDeviceGetAttribute(&minor,CU_DEVICE_ATTRIBUTE_COMPUTE_CAPABILITY_MINOR,device));
        if(major==8&&minor==6){found=true;break;}
    }
    if(!found)return 2;
    CUcontext ctx{};
    GPU(cuCtxCreate(&ctx,nullptr,0,device));
    CUmodule module{};
    GPU(cuModuleLoad(&module,"layers.cubin"));
    CUfunction layer{};
    GPU(cuModuleGetFunction(&layer,module,"L_9481d452"));
    CUDA_ARRAY3D_DESCRIPTOR shape{16,16,1,CU_AD_FORMAT_UNSIGNED_INT32,4,
        CUDA_ARRAY3D_LAYERED|CUDA_ARRAY3D_SURFACE_LDST};
    CUDA_RESOURCE_DESC src{},dst{};
    src.resType=dst.resType=CU_RESOURCE_TYPE_ARRAY;
    GPU(cuArray3DCreate(&src.res.array.hArray,&shape));
    GPU(cuArray3DCreate(&dst.res.array.hArray,&shape));
    XefgCudaParams p{};
    p.input=texture(src);
    p.weights=linear(0x01010101,144);
    p.scale=linear(0x3e800000,4); // 0.25
    p.bias=linear(0,4);
    GPU(cuSurfObjectCreate(&p.output,&dst));
    p.limitW=p.limitH=16;
    void* args[]={&p};
    unsigned char bytes[16*16*16];
    for(int sign=-1;sign<=1;sign+=2){
        memset(bytes,sign,sizeof(bytes));
        CUDA_MEMCPY3D copy{};
        copy.WidthInBytes=256;copy.Height=16;copy.Depth=1;
        copy.srcMemoryType=CU_MEMORYTYPE_HOST;copy.srcHost=bytes;copy.srcPitch=256;copy.srcHeight=16;
        copy.dstMemoryType=CU_MEMORYTYPE_ARRAY;copy.dstArray=src.res.array.hArray;
        GPU(cuMemcpy3D(&copy));
        GPU(cuLaunchKernel(layer,1,1,1,128,1,1,0,nullptr,args,nullptr));
        GPU(cuCtxSynchronize());
        copy.srcMemoryType=CU_MEMORYTYPE_ARRAY;copy.srcArray=dst.res.array.hArray;
        copy.dstMemoryType=CU_MEMORYTYPE_HOST;copy.dstHost=bytes;copy.dstPitch=256;copy.dstHeight=16;
        GPU(cuMemcpy3D(&copy));
        for(int y=0;y<16;y++)for(int x=0;x<16;x++)for(int c=0;c<16;c++){
            int taps=(x==0||x==15?2:3)*(y==0||y==15?2:3);
            int actual=(signed char)bytes[256*y+16*x+c];
            if(actual!=sign*taps*4){
                printf("mismatch (%d,%d,%d) got %d expected %d\n",x,y,c,actual,sign*taps*4);
                return 3;
            }
        }
    }
    GPU(cuCtxDestroy(ctx));
    puts("PASS SM86 L_9481d452: 8192 signed INT8 convolution outputs");
}
