#pragma once
#include <d3dcompiler.h>
#include <map>
#include <mutex>
#include <string>
#include <vector>

// Every output session builds the same compute shaders. The nameplate shader
// alone takes about half a second to compile, so keep the bytecode until the
// module unloads. No D3D objects are retained, only plain memory.
namespace shaders {
inline HRESULT create(ID3D11Device* device,const char* source,size_t size,const D3D_SHADER_MACRO* macros,ID3D11ComputeShader** out){
    static std::mutex lock;
    static std::map<std::string,std::vector<char>> cache;
    std::string key;
    for(auto m=macros;m&&m->Name;++m){key+=m->Name;key+='=';key+=m->Definition;key+=';';}
    key+='\n';key.append(source,size);
    std::lock_guard guard(lock);
    auto found=cache.find(key);
    if(found==cache.end()){
        Microsoft::WRL::ComPtr<ID3DBlob> code;
        HRESULT hr=D3DCompile(source,size,nullptr,macros,nullptr,"main","cs_5_0",0,0,&code,nullptr);
        if(FAILED(hr))return hr; // Never remember a failure.
        auto bytes=static_cast<const char*>(code->GetBufferPointer());
        found=cache.emplace(std::move(key),std::vector<char>(bytes,bytes+code->GetBufferSize())).first;
    }
    return device->CreateComputeShader(found->second.data(),found->second.size(),nullptr,out);
}
}
