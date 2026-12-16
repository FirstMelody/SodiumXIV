#include <windows.h>
#include <cmath>
#define API
#include "NrControl.h"

// Loaded only by TestNr.ps1 in an isolated test process.
using namespace nr;
static float intensity=1;
static char scale[64]="1",follow[64]="0",hook[64]="0";
static int describe(unsigned i,Info* out){
    if(i)return 0;
    *out={"NRIntensity",0,1,0};return 1;
}
static int get(const char*,float* out){*out=intensity;return 1;}
static int set(const Value* v,unsigned n){intensity=v->value;return n==1;}
extern "C" __declspec(dllexport) const Table* RenoDX_NR_GetControlApi(int version){
    static Table api{sizeof(Table),1,describe,get,set};
    return version==1?&api:nullptr;
}
extern "C" __declspec(dllexport) bool ReShadeGetConfigValue(void*,void*,const char* section,const char* key,char* out,size_t* size){
    if(strcmp(section,"RenoDX.DLSS5"))return false;
    if(!strcmp(key,"NRHookPoint"))return strcpy_s(out,*size,hook)==0;
    if(!strcmp(key,"NRFollowInputRes"))return strcpy_s(out,*size,follow)==0;
    return !strcmp(key,"NRResolutionScale")&&strcpy_s(out,*size,scale)==0;
}
extern "C" __declspec(dllexport) void ReShadeSetConfigValue(void*,void*,const char*,const char* key,const char* value){
    if(!strcmp(key,"NRHookPoint"))strcpy_s(hook,value);
    else if(!strcmp(key,"NRFollowInputRes"))strcpy_s(follow,value);
    else if(!strcmp(key,"NRResolutionScale"))strcpy_s(scale,value);
}
