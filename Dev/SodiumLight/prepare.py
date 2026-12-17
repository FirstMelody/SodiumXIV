"""Generate the DX11-only build from the locked ReShade sources in Dev/obj."""
from pathlib import Path
import re
import subprocess

BASE = '18deaa52de0c425a78b329e9cb3c497281cd00ec'
if subprocess.check_output(['git','rev-parse','HEAD']).decode().strip()!=BASE:
    raise RuntimeError('Expected ReShade 6.8.0 at '+BASE)

def original(name):
    return subprocess.check_output(['git','show','HEAD:'+name]).decode('utf-8-sig')

def put(name,text):
    data=text.encode('utf-8')
    if not Path(name).exists() or Path(name).read_bytes()!=data:
        Path(name).write_bytes(data)

def cut(text,start,end,replace=''):
    i=text.index(start)
    return text[:i]+replace+text[text.index(end,i):]

# DXGI shares COM wrappers between DirectX backends. Compile those, but
# only register D3D11 and DXGI. The DX12 output and NR devices stay native.
p='source/dll_main.cpp'
s=cut(original(p),'// Register modules to hook','reshade::log::message(reshade::log::level::info, "Initialized.',r'''// SodiumLight: no keyboard, network, VR or other graphics hooks.
            reshade::hooks::register_module(get_system_path() / L"d3d11.dll");
            reshade::hooks::register_module(get_system_path() / L"dxgi.dll");
            ''')
s=cut(s,'#if RESHADE_ADDON >= 2\n\t\t\t// It is not safe','\n\t\t}\n\t\tbreak;\n\tcase DLL_PROCESS_DETACH:')
put(p,s.replace('ReShade.ini','SodiumLight.ini').replace("Initializing crosire's ReShade","Initializing SodiumLight based on ReShade")+
    '\nextern "C" __declspec(dllexport) unsigned SodiumLightVersion() { return 1; }\n')
p='source/ini_file.cpp'
put(p,original(p).replace('ReShade.ini','SodiumLight.ini'))
p='source/runtime_manager.cpp'
s=original(p).replace('std::string config_name = "ReShade";','std::string config_name = "SodiumLight";')
s=s.replace('if (graphics_queue == nullptr ||','if (swapchain->get_device()->get_api() != api::device_api::d3d11 || graphics_queue == nullptr ||')
put(p,s)
p='source/runtime.cpp'
s=original(p).replace('ReShadePreset.ini','SodiumLightPreset.ini')
s=s.replace('#if RESHADE_GUI\n\t// Draw overlay','#if !RESHADE_GUI && RESHADE_ADDON\n\tinvoke_addon_event<addon_event::reshade_overlay>(this);\n#endif\n#if RESHADE_GUI\n\t// Draw overlay')
# No input interception or generic hotkey processing in this host.
s=cut(s,'\t\tconst input::window_handle window = get_hwnd();','\n\t}\n\n\t// Reset frame count','\t\t_primary_input_handler = false;')
s=cut(s,'\tif (config.get("INPUT", "GamepadNavigation"))','\t\t_input_gamepad.reset();','\t')
preset = Path(__file__).with_name('SodiumLightPreset.ini').read_text()
names = sorted(set(re.findall(r'@(Lightwarden_\w+\.fx)',preset)))
if len(names)!=11:
    raise RuntimeError("Unexpected Lightwarden effect list")
s=s.replace('const std::vector<std::filesystem::path> effect_files =','std::vector<std::filesystem::path> effect_files =')
s=s.replace('if (effect_files.empty())', """
    static const wchar_t *const allowed[] = { """ + ', '.join('L"'+name+'"' for name in names) + """ };
    effect_files.erase(std::remove_if(effect_files.begin(), effect_files.end(), [](const auto &path) {
        const auto file = path.filename();
        for (const wchar_t *name : allowed)
            if (_wcsicmp(file.c_str(), name)==0) return false;
        return true;
    }), effect_files.end());
    if (effect_files.empty())""")
put(p,s)
p='source/state_block.cpp'
s=re.sub(r'^#include "opengl/.*\n','',original(p),flags=re.M)
put(p,re.sub(r'\tcase api::device_api::opengl:.*?\t\tbreak;\n','',s,flags=re.S))
p='examples/09-depth/generic_depth_addon.cpp'
s=cut(original(p),'static void draw_settings_overlay','void register_addon_depth()')
put(p,s.replace('#include <imgui.h>', '#include <cassert>').replace('reshade::register_overlay(nullptr, draw_settings_overlay);',''))
p='source/addon_manager.cpp'
s=original(p).replace('if (path.extension() != L".addon" &&','if (_wcsicmp(path.filename().c_str(), L"Lightwarden.addon64") != 0) continue;\n\t\tif (path.extension() != L".addon" &&')
s=cut(s,'\t{\taddon_info &info = addon_loaded_info.emplace_back();\n\t\tinfo.name = "Effect Runtime Sync"','#endif')
put(p,s.replace('\tunregister_addon_effect_runtime_sync();',''))
p='res/exports.def'
s=original(p)
put(p,'EXPORTS\n'+s[s.index('\t; d3d11.dll'):s.index('\t; d3d12.dll')]+s[s.index('\t; dxgi.dll'):s.index('\t; opengl32.dll')])
put('res/version.h','''#define VERSION_MAJOR 6
#define VERSION_MINOR 8
#define VERSION_REVISION 0
#define VERSION_BUILD 1
#define VERSION_STRING_FILE "6.8.0.1"
#define VERSION_STRING_PRODUCT "6.8.0 SodiumLight"
''')
p='res/resource.rc'
put(p,'#ifndef _WIN64\n#define _WIN64\n#endif\n#include <winresrc.h>\n#include "resource.h"\n'+'\n'.join(line for line in original(p).splitlines()
    if line.startswith(('IDR_COPY_PS ','IDR_FULLSCREEN_VS ','IDR_MIPMAP_CS ')))+'\n#include "version.rc2"\n')
p='res/version.rc2'
put(p,original(p).replace('"ReShade"','"SodiumLight"').replace('"crosire"','"SodiumXIV"').replace("crosire's ReShade post-processing injector for 64-bit","SodiumLight DX11 (ReShade compatible)").replace("ReShade64.dll","SodiumLight.dll"))
p='deps/CMakeLists.txt'
s=cut(original(p),'# glad','# jxl')
s=cut(s,'# OpenVR','# SPIRV')
put(p,cut(s,'# VMA','# Windows'))
p='CMakeLists.txt'
s=original(p).replace('    RESHADE_GUI','    RESHADE_GUI=0').replace('    $<$<CXX_COMPILER_ID:MSVC>:RESHADE_LOCALIZATION>','')
s=s.replace('    \u0024{RESHADE_SOURCE_OPENGL}','').replace('    \u0024{RESHADE_SOURCE_VULKAN}','').replace('    \u0024{RESHADE_SOURCE_VR}','').replace('    \u0024{RESHADE_SOURCE_WINDOWS}','')
s=s.replace('fpng glad ImGui jxl MinHook OpenVR OpenXR stb utfcpp VMA Windows','fpng jxl MinHook stb utfcpp Windows')
s=s.replace(' /GL /GF /GS-',' /GF').replace(' /LTCG','').replace(' /OPT:NOICF',' /OPT:ICF')
s=s.replace('  examples/15-effect_runtime_sync/runtime_sync_addon.cpp\n','')
s=re.sub(r'^  source/imgui.*\n','',s,flags=re.M)
put(p,s)
