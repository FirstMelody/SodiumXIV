#pragma once
#include <cstring>

// RenoDX_NR_GetControlApi v1. Only POD copies cross the managed boundary.
namespace nr {
struct Info { const char* key; float low,high; unsigned kind,reserved; };
struct Value { const char* key; float value; unsigned reserved; };
struct Table {
    unsigned size,version;
    int (*describe)(unsigned,Info*);
    int (*get)(const char*,float*);
    int (*set)(const Value*,unsigned);
};
struct Entry { char key[96]; float low,high,value; unsigned kind; };
static_assert(sizeof(Info)==24 && sizeof(Value)==16 && sizeof(Table)==32 && sizeof(Entry)==112);

inline int controls(const Table* api,Entry* items,unsigned count,bool write){
    if(!api || api->version!=1 || api->size<sizeof(Table) ||
       !api->describe || !api->get || !api->set)return -1;
    unsigned n=0;
    for(unsigned i=0;i<256 && n<count;i++){
        Info f{};
        if(!api->describe(i,&f)||!f.key)break;
        const auto len=strnlen(f.key,96);
        if(!len||len>=96||f.kind>2||!std::isfinite(f.low)||!std::isfinite(f.high)||f.low>f.high)continue;
        Entry& e=items[n];
        if(write){
            if(strncmp(e.key,f.key,96))continue;
            if(!std::isfinite(e.value)||e.value<f.low||e.value>f.high||
                (f.kind && truncf(e.value)!=e.value))return -2;
            Value v{f.key,e.value};
            if(!api->set(&v,1))return -3;
        }
        float current{};
        if(!api->get(f.key,&current)||!std::isfinite(current))continue;
        memcpy(e.key,f.key,len+1);
        e.low=f.low;e.high=f.high;e.kind=f.kind;e.value=current;
        ++n;
    }
    return int(n);
}
}

// Pin only for this call. ReShade may replace the add-on between UI events.
API int nrControls(HMODULE expected,nr::Entry* items,unsigned count,int write){
    HMODULE m{};
    if(!items||!count||count>256||(write&&count!=1)||
       !GetModuleHandleExW(0,L"renodx-dlss5.addon64",&m))return -1;
    int result=-1;
    __try {
        auto query=reinterpret_cast<const nr::Table*(*)(int)>(GetProcAddress(m,"RenoDX_NR_GetControlApi"));
        if(m==expected && query)result=nr::controls(query(1),items,count,write!=0);
    } __except(EXCEPTION_EXECUTE_HANDLER){result=-4;}
    FreeLibrary(m);
    return result;
}

// ReShade 6 global config API. Never open the INI for writing from the game.
API int nrConfig(HMODULE expected,const char* key,const char* value,char* output){
    HMODULE m{};
    if(!expected||!key||!output||!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
        reinterpret_cast<LPCWSTR>(expected),&m))return 0;
    int ok=0;
    __try {
        auto get=reinterpret_cast<bool(*)(void*,void*,const char*,const char*,char*,size_t*)>(GetProcAddress(m,"ReShadeGetConfigValue"));
        auto set=reinterpret_cast<void(*)(void*,void*,const char*,const char*,const char*)>(GetProcAddress(m,"ReShadeSetConfigValue"));
        constexpr auto section="RenoDX.DLSS5";
        size_t size=64;
        if(m==expected&&get&&set&&get(nullptr,nullptr,section,key,output,&size)){
            if(value){
                set(nullptr,nullptr,section,key,value);
                size=64;
                ok=get(nullptr,nullptr,section,key,output,&size)&&!strncmp(output,value,64);
            }else ok=1;
        }
    } __except(EXCEPTION_EXECUTE_HANDLER){ok=0;}
    FreeLibrary(m);
    return ok;
}
