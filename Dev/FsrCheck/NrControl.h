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

// Generic 10.8 only. The v1 parameter table excludes the master switch.
// Check both the poller's call site and the state-selection instructions.
// The managed caller also verifies the full file SHA-256 before enabling this.
namespace nr {
inline bool knownToggle(const unsigned char* base){
    const auto dos=reinterpret_cast<const IMAGE_DOS_HEADER*>(base);
    if(dos->e_magic!=IMAGE_DOS_SIGNATURE||dos->e_lfanew<0||dos->e_lfanew>4096)return false;
    const auto pe=reinterpret_cast<const IMAGE_NT_HEADERS64*>(base+dos->e_lfanew);
    return pe->Signature==IMAGE_NT_SIGNATURE && pe->FileHeader.Machine==IMAGE_FILE_MACHINE_AMD64 &&
        pe->FileHeader.TimeDateStamp==0x6ad7a323 && pe->OptionalHeader.SizeOfImage==0x7da000 &&
        !memcmp(base+0x1fa081,"\x33\xd2\x41\x8b\xce\xe8\xe5\x01\x0a\x00",10) &&
        !memcmp(base+0x29a270,"\x48\x89\x5c\x24\x18\x55\x56\x57\x41\x54\x41\x55\x41\x56\x41\x57",16) &&
        !memcmp(base+0x29a2c8,"\x0f\xb6\x35\x54\xf1\x4f\x00\x40\x84\xf6\x74\x14",12) &&
        !memcmp(base+0x29a2e8,"\x0f\xb6\x05\xca\x9b\x4c\x00\x90\x84\xc0\x40\x0f\x94\xc7\x40\x0f\xb6\xc7\x86\x05\xb9\x9b\x4c\x00",24);
}
}

// desired = -1 queries only. Never post a key to the game or write provider data.
API int nrMaster(HMODULE expected,int desired,unsigned key){
    HMODULE m{};
    if(!expected||desired < -1||desired>1||key>255||
       !GetModuleHandleExW(0,L"renodx-dlss5.addon64",&m))return -1;
    int state=-1;
    __try {
        auto base=reinterpret_cast<const unsigned char*>(m);
        if(m==expected&&nr::knownToggle(base)){
            auto data=reinterpret_cast<const volatile unsigned char*>(base);
            // Do not change a temporary override during capture.
            if(data[0x799423])state=-2;
            else {
                state=data[0x763eb9];
                if(desired>=0&&state<=1&&state!=desired){
                    auto toggle=reinterpret_cast<void(*)(unsigned,bool)>(base+0x29a270);
                    toggle(key,false);
                    state=data[0x763eb9];
                }
                if(state>1)state=-1;
            }
        }
    } __except(EXCEPTION_EXECUTE_HANDLER){state=-3;}
    FreeLibrary(m);
    return state;
}
