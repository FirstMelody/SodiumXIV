#include <windows.h>
#include <cmath>
#include <cassert>
#include <cstdio>
#include "AdaptiveMultiplier.h"
#define API
#include "NrControl.h"

static float intensity=.5f;
static int describe(unsigned i,nr::Info* f){
    if(i)return 0;
    *f={"NRIntensity",0,1,0};
    return 1;
}
static int readValue(const char*,float* v){*v=intensity;return 1;}
static int setValue(const nr::Value* v,unsigned n){intensity=v->value;return n==1;}

int main(){
    wchar_t image[1024]{};
    if(GetEnvironmentVariableW(L"SODIUM_TEST_NR_IMAGE",image,1024)){
        // Map as a resource only, without invoking the provider's entry point.
        HMODULE m=LoadLibraryExW(image,nullptr,LOAD_LIBRARY_AS_IMAGE_RESOURCE|LOAD_LIBRARY_AS_DATAFILE_EXCLUSIVE);
        assert(m && (reinterpret_cast<uintptr_t>(m)&2));
        assert(nr::knownToggle(reinterpret_cast<const unsigned char*>(reinterpret_cast<uintptr_t>(m)&~uintptr_t(3))));
        FreeLibrary(m);
        puts("PASS RenoDX 10.8 master switch image check");
    }
    assert(nrMaster(nullptr,1,117)==-1);
    AdaptiveMultiplier a;
    auto feed=[&](int count,float fps,int every=0,unsigned target=239,unsigned cap=4,int gpu=-1){
        for(int i=0;i<count;++i){
            unsigned skips=every && i%every==0;
            a.choose((target<<8)|4,cap,(1+skips)*1000.f/fps,skips,gpu,a.level);
        }
        return a.level;
    };
    assert(feed(300,29)==2);
    assert(feed(210,60)==4);
    a.elapsed=0;a.samples=a.missed=0;
    assert(feed(10,60,10)==4); // one late frame
    assert(feed(3,60,1)==3); // repeated rejections before 500 ms
    a.resume();
    assert(feed(90,60)==2);
    assert(feed(150,60)==2); // preserve the congestion retry delay
    assert(feed(300,60)==4);
    assert(a.choose(4,4,16,0,100,1)==4);
    a.resume();
    assert(a.choose(4,4,16,4,100,1)==4); // manual selection survives a pause
    a={};
    assert(feed(300,60)==4);
    // Redistribute the two log windows evenly. No per-frame trace was recorded.
    auto replay=[&](unsigned completed,unsigned busy,float fps){
        for(unsigned i=1;i<=completed;i++){
            unsigned skip=i*busy/completed-(i-1)*busy/completed;
            a.choose((239<<8)|4,4,(1+skip)*1000.f/fps,skip,-1,a.level);
        }
        return a.level;
    };
    assert(replay(605,282,29)==2);
    assert(replay(514,22,31)==2);
    a={};
    assert(feed(300,77)==3);
    assert(feed(300,130)==2);
    assert(feed(300,60)==4);
    assert(feed(90,60,5)==2);
    assert(feed(180,60)==2);
    assert(feed(300,60,0,239,2)==2);
    assert(feed(300,44,0,100)==2);
    assert(a.choose(4,4,35,1,100,1)==4);
    assert(a.choose(4,2,35,1,100,1)==2);
    a={};
    assert(feed(120,30,0,239,4,40)==4);
    assert(feed(60,30,0,239,4,87)==4);
    assert(feed(60,30,0,239,4,97)==2);
    assert(feed(300,60,0,239,4,98)==2);
    assert(feed(300,60,0,239,4,-2)==2);
    a={};
    assert(feed(180,30,0,120,4,38)==4);
    assert(feed(60,30,0,120,4,38)==4);
    assert(feed(120,20,0,120,4,38)==2);
    a={};
    assert(feed(120,30,0,239,3,45)==3);
    assert(feed(180,30,4,239,3,45)==2);
    assert(feed(90,30,0,239,3,45)==2);
    // Even if every submitted frame is generated, a large input slowdown
    // can negate the gain. Compare total presentations with the pre-step rate.
    a={};
    assert(feed(25,50,0,239,4,40)==3);
    assert(feed(36,31,0,239,4,40)==2);
    assert(feed(120,31,0,239,4,40)==2);
    // Replay one-second source/GPU windows from 22:35:38-55 with a
    // simulated healthy backend. No sub-second timing is implied.
    a={};
    int rates[]={47,46,32,41,40,37,39,41,30,41,44,42,29,32,31,30,30,31};
    int loads[]={39,41,46,40,37,44,40,42,27,37,35,38,35,35,36,38,37,36};
    for(int i=0;i<18;++i){
        auto level=feed(rates[i],float(rates[i]),0,239,4,loads[i]);
        printf("%d FPS GPU %d%% -> x%u\n",rates[i],loads[i],level);
        if(i>=12)assert(level==4);
    }
    for(float gap:{250.f,251.f,300.f,500.f,501.f}){
        a={};assert(feed(240,60)==4);
        for(int i=0;i<20;i++)a.choose((239u<<8)|4,4,gap,0,99,1);
        assert(a.level==2);
        assert(feed(300,60)==4);
    }
    a.choose((239u<<8)|4,4,300.f,0,40,1);
    assert(a.level==4); // isolated slow frame
    for(int i=0;i<240;i++)a.choose((239u<<8)|4,4,i%8==7?300.f:16.f,0,40,a.level);
    assert(a.level==2);
    assert(a.choose(4,4,300.f,0,99,1)==4);
    assert(a.choose(4,4,300.f,0,99,1)==4);
    nr::Table api{32,1,describe,readValue,setValue};
    nr::Entry row{};
    assert(nr::controls(&api,&row,1,false)==1 && row.value==.5f);
    row.value=.75f;
    assert(nr::controls(&api,&row,1,true)==1 && intensity==.75f);
    row.value=NAN;
    assert(nr::controls(&api,&row,1,true)<0);
    row.value=2;
    assert(nr::controls(&api,&row,1,true)<0);
    row.key[0]='X';
    assert(nr::controls(&api,&row,1,true)==0);
    api.version=2;
    assert(nr::controls(&api,&row,1,false)<0);
    assert(nrControls(nullptr,&row,1,0)<0);
    puts("PASS adaptive cadence, overload, fixed caps and NR v1 mock");
}
