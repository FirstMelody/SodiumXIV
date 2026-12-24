"""Generate the DX11-only build from the locked ReShade sources in Dev/obj."""
from pathlib import Path
from hashlib import sha256
import re
import shutil
import subprocess
import sys

BASE = '18deaa52de0c425a78b329e9cb3c497281cd00ec'
if subprocess.check_output(['git','rev-parse','HEAD']).decode().strip()!=BASE:
    raise RuntimeError('Expected ReShade 6.8.0 at '+BASE)

def original(name):
    return subprocess.check_output(['git','show','HEAD:'+name]).decode('utf-8-sig')

def put(name,text):
    data=text.encode('utf-8')
    if not Path(name).exists() or Path(name).read_bytes()!=data:
        Path(name).write_bytes(data)
        # Ninja cannot read the header list of a localized MSVC. Objects using
        # the old class layout would otherwise be linked into the new host.
        if name.endswith(('.h','.hpp')) and Path('../build').exists():
            shutil.rmtree('../build')

def cut(text,start,end,replace=''):
    i=text.index(start)
    return text[:i]+replace+text[text.index(end,i):]

def swap(text,old,new):
    if text.count(old)!=1:
        raise RuntimeError('Unexpected ReShade source: '+old.strip())
    return text.replace(old,new)

controls = Path(__file__).with_name('Controls.txt').read_bytes()
rows = []
for line in controls.decode('utf-8-sig').splitlines():
    effect, _, kind, name, _, low, high, *_ = line.split('|')
    rows.append(f'    {{"Lightwarden_{effect}.fx", "{name}", \'{kind}\', {float(low)}f, {float(high)}f}},')
layout = int.from_bytes(sha256(controls).digest()[:4], 'little')
put('../Controls.inc', f'constexpr DWORD layout = {layout}u;\nconstexpr Setting settings[] = {{\n' + '\n'.join(rows) + '\n};\n')

if sys.argv[1:] == ['controls-only']:
    sys.exit(0)

# DXGI shares COM wrappers between DirectX backends. Compile those, but
# only register D3D11 and DXGI. The DX12 output and NR devices stay native.
p='source/dll_main.cpp'
s=cut(original(p),'// Register modules to hook','reshade::log::message(reshade::log::level::info, "Initialized.',r'''// SodiumLight: no keyboard, network, VR or other graphics hooks.
            reshade::hooks::register_module(get_system_path() / L"d3d11.dll");
            reshade::hooks::register_module(get_system_path() / L"dxgi.dll");
            ''')
s=cut(s,'#if RESHADE_ADDON >= 2\n\t\t\t// It is not safe','\n\t\t}\n\t\tbreak;\n\tcase DLL_PROCESS_DETACH:')
# Only advertise the add-on ABI when SodiumLight owns rendering.
# Forwarders are generated from the pinned SDK, excluding the unsupported GUI.
api = re.findall(r'^RESHADE_API_LIBRARY_DECL \w+ ReShade(\w+)\(', original('include/reshade.hpp'), re.M)
api = [name for name in api if 'Overlay' not in name] + ['Version']
if len(api) != 15:
    raise RuntimeError('Unexpected ReShade ABI')
put('../SodiumLightApi.def', 'LIBRARY SodiumLightApi\nEXPORTS\n'+
    ''.join(f'    ReShade{name}=dxgi.Sodium{name}\n' for name in api))
private_api = ''.join(f'#define ReShade{name} Sodium{name}\n' for name in api)
put('include/reshade.hpp', '#ifdef RESHADE_API_LIBRARY_EXPORT\n'+private_api+'#endif\n'+original('include/reshade.hpp'))
put('source/addon.cpp', '// SodiumLight private API\n'+original('source/addon.cpp'))
s=s.replace('const char *ReShadeVersion', 'const char *SodiumVersion')
route = Path(__file__).with_name('Route.hpp').read_text(encoding='utf-8-sig')
s=s.replace('#ifndef RESHADE_TEST_APPLICATION', route+'\n#ifndef RESHADE_TEST_APPLICATION')
s=cut(s, '// Check if another ReShade instance', '#ifndef NDEBUG', r'''if (!select_route(true))
            {
                // Register only the forwarding table, no function or vtable hooks.
                reshade::hooks::register_export_module(get_system_path() / L"dxgi.dll");
                break;
            }
''')
put(p,s.replace('ReShade.ini','SodiumLight.ini').replace("Initializing crosire's ReShade","Initializing SodiumLight based on ReShade"))
p='source/dxgi/dxgi.cpp'
s='extern bool sodium_light_active();\n'+original(p)
for name, args in [('CreateDXGIFactory','riid, ppFactory'), ('CreateDXGIFactory1','riid, ppFactory'),
                   ('CreateDXGIFactory2','Flags, riid, ppFactory')]:
    i=s.index('\n{',s.index('extern "C" HRESULT WINAPI '+name+'('))+2
    s=s[:i]+f'\n\tif (!sodium_light_active()) return reshade::hooks::call({name})({args});'+s[i:]
put(p,s)
for p in ['source/d3d11/d3d11.cpp','source/d3d11/d3d11on12.cpp']:
    put(p,'extern bool sodium_light_active();\n'+original(p).replace('if (g_in_dxgi_runtime)','if (g_in_dxgi_runtime || !sodium_light_active())'))
# The game creates 11000 shaders on one thread while its first frames are shown.
# NVIDIA drivers stop compiling those in parallel as soon as effects are created
# on the render thread, so load effects once the game is done (or after 30 s).
p='source/d3d11/d3d11_device.cpp'
s=swap(original(p),'using reshade::d3d11::to_handle;\n',r'''using reshade::d3d11::to_handle;

static std::atomic<ULONGLONG> sodium_shader_tick = 0;
bool sodium_game_shaders_ready()
{
	const ULONGLONG now = GetTickCount64(), last = sodium_shader_tick;
	static const ULONGLONG first = now; // There is a longer pause before this frame.
	return now - first >= 30000 || (now - first >= 2000 && now - last >= 2000);
}
''')
s,found=re.subn(r'(D3D11Device::Create(?:Vertex|Hull|Domain|Geometry|Pixel|Compute)Shader\([^\n]*\)\n\{\n)',r'\1\tsodium_shader_tick = GetTickCount64();\n',s)
if found!=6:
    raise RuntimeError('Unexpected ReShade shader hooks')
put(p,swap(s,'#include <intrin.h>','#include <atomic>\n#include <intrin.h>'))
p='source/ini_file.cpp'
put(p,original(p).replace('ReShade.ini','SodiumLight.ini'))
p='source/runtime_manager.cpp'
s=original(p).replace('std::string config_name = "ReShade";','std::string config_name = "SodiumLight";')
s=s.replace('if (graphics_queue == nullptr ||','if (swapchain->get_device()->get_api() != api::device_api::d3d11 || graphics_queue == nullptr ||')
put(p,s)
p='source/runtime.hpp'
put(p,swap(original(p),'\t\tuint64_t _frame_count = 0;\n','\t\tuint64_t _frame_count = 0;\n\t\tbool _first_load_pending = false;\n'))
p='source/runtime.cpp'
s=original(p).replace('ReShadePreset.ini','SodiumLightPreset.ini')
# ReShade asks GitHub for its latest version on the render thread at startup.
s='extern bool sodium_game_shaders_ready();\n'+swap(s,'\tcheck_for_update();\n','')
s=swap(s,'\t_frame_count = 0;\n','\t_frame_count = 0;\n\t_first_load_pending = !_no_reload_on_init;\n')
s=swap(s,'\tif (_frame_count == 0 && !_no_reload_on_init)\n','\tif (_first_load_pending && sodium_game_shaders_ready())\n')
s=swap(s,'\t// Clear out any previous effects\n\tdestroy_effects();\n','\t_first_load_pending = false;\n\n\t// Clear out any previous effects\n\tdestroy_effects();\n')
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
s="// SodiumLight private API\n"+original(p).replace('if (path.extension() != L".addon" &&','if (_wcsicmp(path.filename().c_str(), L"Lightwarden.addon64") != 0 && _wcsicmp(path.filename().c_str(), L"SodiumLightControl.addon64") != 0) continue;\n\t\tif (path.extension() != L".addon" &&')
s=cut(s,'\t{\taddon_info &info = addon_loaded_info.emplace_back();\n\t\tinfo.name = "Effect Runtime Sync"','#endif')
put(p,s.replace('\tunregister_addon_effect_runtime_sync();',''))
p='res/exports.def'
s=original(p)
put(p,'EXPORTS\n'+s[s.index('\t; d3d11.dll'):s.index('\t; d3d12.dll')]+s[s.index('\t; dxgi.dll'):s.index('\t; opengl32.dll')])
put('res/version.h','''#define VERSION_MAJOR 6
#define VERSION_MINOR 8
#define VERSION_REVISION 0
#define VERSION_BUILD 4
#define VERSION_STRING_FILE "6.8.0.4"
#define VERSION_STRING_PRODUCT "6.8.0 SodiumLight"
''')
p='res/resource.rc'
# Include the version in the generated source as well as the header. Some
# MSVC/Ninja installations miss RC header changes in incremental builds.
put(p,'// '+Path('res/version.h').read_text().split('VERSION_STRING_FILE ')[1].splitlines()[0]+'\n#ifndef _WIN64\n#define _WIN64\n#endif\n#include <winresrc.h>\n#include "resource.h"\n'+'\n'.join(line for line in original(p).splitlines()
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
s=swap(s,'  source/runtime_update_check.cpp\n','')
s=re.sub(r'^  source/imgui.*\n','',s,flags=re.M)
put(p,s)
