// Uses the MIT-licensed MFG-Unlocker v1.7.3 XeFG model port (see LICENSE).
// No proxy DLL, game-wide interception or dependency on the upstream loader.
#include "xess/port/port_support.h"
#include "xess/host_unlock.h"
#include "xess/port/model_port.h"
#include "xess/port/shader_port.h"

void xess_mod::WriteLog(const char*,const std::string&) noexcept {}
namespace xess_payload {
std::string Hash(std::span<const unsigned char> bytes){
    sha256_util::Digest hash{};
    if(!sha256_util::Compute(bytes.data(),bytes.size(),hash))throw std::runtime_error("XeMFG digest");
    return sha256_util::LowerHex(hash);
}
// Retain Intel's native shaders. Only the missing MFG programs are supplied.
std::vector<Replacement> LoadReplacements(HMODULE){return {};}
Programs LoadPrograms(HMODULE fg){
    wchar_t file[32768]{};
    if(!GetModuleFileNameW(fg,file,32768))throw std::runtime_error("XeMFG path");
    std::ifstream input(std::filesystem::path(file).parent_path()/L"programs.dat",std::ios::binary);
    std::vector<unsigned char> data(1379993);
    if(!input.read((char*)data.data(),data.size()) || input.peek()!=EOF ||
        Hash(data)!="7b27a369c77b29a460b5d59d97b32b2dad621cdaa77f32f2e0946846d23805e3")
        throw std::runtime_error("XeMFG programs");
    Programs out;
    for(size_t pos=0;pos<data.size();){
        auto end=std::find(data.begin()+pos,data.end(),0);
        std::string key(data.begin()+pos,end);
        pos+=key.size()+1;
        if(pos+32>data.size())throw std::runtime_error("XeMFG record");
        uint32_t len;memcpy(&len,&data[pos+24],4);
        if(len<32||len>data.size()-pos)throw std::runtime_error("XeMFG size");
        out[key].assign(data.begin()+pos,data.begin()+pos+len);
        pos+=len;
    }
    if(out.size()!=54)throw std::runtime_error("XeMFG count");
    return out;
}
}

namespace {
struct Port {
    ShaderPort shaders;
    ModelPort model;
    Port(HMODULE fg):shaders(fg,fg,{},0x1002),model(fg,true,true){}
};
std::mutex guard;
std::unique_ptr<Port> active;
HMODULE provider{},latency{};
bool failed{};
bool matches(HMODULE module,const std::filesystem::path& expected,const char* hash){
    wchar_t file[32768]{};
    return GetModuleFileNameW(module,file,32768)&&!_wcsicmp(file,expected.c_str())&&sha256(file)==hash;
}
}
bool openXeMfg(HMODULE fg,HMODULE ll,const std::wstring& path) noexcept {
    std::lock_guard lock(guard);
    try{
        auto dir=std::filesystem::path(path).parent_path();
        if(active||failed||dir.filename()!=L"XeMfg"||
            !matches(fg,dir/L"libxess_fg.dll","ec5e0c65e075570c6ede72618bb666d0be0c2e10b2ea9762c0fe8cb8e375ab27")||
            !matches(ll,dir/L"libxell.dll","d2030dcd694fda8f2ec7e044b13e6db8f0b56d4ba9113a5efad334e3f3ded8c7")||
            GetModuleHandleW(L"libxess_fg.dll")!=fg||GetModuleHandleW(L"libxell.dll")!=ll)return false;
        if(provider&&(provider!=fg||latency!=ll))return false;
        auto session=std::make_unique<Port>(fg);
        // Upstream retains the count capability on the pinned private pair.
        if(!provider){
            // The upstream provider pair stays mapped. Keep the owning bridge too,
            // so a Dalamud reload of this build reuses the same capacity state.
            HMODULE owner{};
            if(!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS|GET_MODULE_HANDLE_EX_FLAG_PIN,
                    reinterpret_cast<LPCWSTR>(&openXeMfg),&owner))return false;
            xess_host_unlock::Unlock capacity(fg,ll,3,false);
            provider=fg;latency=ll;
        }
        active=std::move(session);
        return true;
    }catch(const std::exception& e){
        OutputDebugStringA(e.what());
#ifdef FPCN_COMBO_TEST
        fprintf(stderr,"XeMFG: %s\n",e.what());
#endif
        failed=true;
        return false;
    }
}
void closeXeMfg(){
    std::lock_guard lock(guard);
    active.reset();
}
