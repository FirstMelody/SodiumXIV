"""Run smoke.cmd [repeat] after building, using the same LW_FIXTURES as CoreTests."""
import os
import shutil
import subprocess
import sys
import tempfile
import json
from hashlib import sha256
from pathlib import Path
from zipfile import ZipFile

fixtures = Path(os.environ['LW_FIXTURES'])
header = fixtures / 'ReShade.fxh'
if sha256(header.read_bytes()).hexdigest() != '6dabfbbaf968c3871905d2ea17f96572ff7b1cec01310b5d0e5252b66b30174f':
    raise ValueError('Bad fixture: ReShade.fxh')

if sys.argv[1:2] == ['depth']:
    # Packs pick their own name for the DEPTH texture.
    custom = '''texture %s : DEPTH;
sampler Input { Texture = %s; };
void VS(uint id:SV_VertexID,out float4 p:SV_Position,out float2 uv:TEXCOORD) {
    uv = float2(id == 2 ? 2 : 0, id == 1 ? 2 : 0);
    p = float4(uv * float2(2,-2) + float2(-1,1),0,1);
}
float4 Probe(float4 p:SV_Position,float2 uv:TEXCOORD):SV_Target {
    float d = tex2Dlod(Input, float4(uv,0,0)).x;
    return float4((d/(1000-d*999)).xxx,1);
}
technique DepthProbe { pass { VertexShader=VS; PixelShader=Probe; } }
'''
    cases = [('direct', ''), ('immerse', ''), ('flair', ''), ('manual', ',RESHADE_DEPTH_INPUT_X_SCALE=1.03'), ('effect', ''),
             ('offset', ',RESHADE_DEPTH_INPUT_X_PIXEL_OFFSET=3'),
             ('backup', '\n[DEPTH]\nDepthCopyBeforeClears=1'), ('backup-immerse', '\n[DEPTH]\nDepthCopyBeforeClears=1'),
             ('motion', '\n[ADDON]\nDisabledAddons=Generic Depth'), ('motion-depth', ''),
             ('motion-manual', ',RESHADE_DEPTH_INPUT_X_SCALE=1.03')]
    if os.environ.get('LW_IMMERSE'):
        cases.append(('mxao', ''))
    for case, extra in [c for c in cases if not sys.argv[2:] or c[0] in sys.argv[2:]]:
        with tempfile.TemporaryDirectory(dir=Path.cwd()) as tmp:
            stage = Path(tmp)
            for name in ['DepthTest.exe', 'SodiumLightControl.addon64']:
                shutil.copyfile(name, stage / name)
            shutil.copyfile(os.environ['LW_RESHADE_DLL'], stage / 'dxgi.dll')
            shaders = stage / 'Shaders'
            shaders.mkdir()
            shutil.copyfile(header, shaders / 'ReShade.fxh')
            (stage / 'ReShade.ini').write_text(
                '[GENERAL]\nEffectSearchPaths=.\\Shaders\nPresetPath=.\\Test.ini\n'
                'PreprocessorDefinitions=RESHADE_DEPTH_INPUT_IS_REVERSED=0' + extra +
                '\n[OVERLAY]\nTutorialProgress=4\n', encoding='ascii')
            override = '[DepthProbe.fx]\nPreprocessorDefinitions=RESHADE_DEPTH_INPUT_Y_SCALE=1.03\n'
            (stage / 'Test.ini').write_text('Techniques=DepthProbe@DepthProbe.fx\n' + (override if case == 'effect' else ''))
            (shaders / 'DepthProbe.fx').write_text('''#include "ReShade.fxh"
float4 Probe(float4 p:SV_Position,float2 uv:TEXCOORD):SV_Target {
    float d = ReShade::GetLinearizedDepth(uv);
    return float4(d.xxx,1);
}
technique DepthProbe { pass { VertexShader=PostProcessVS; PixelShader=Probe; } }
''')
            if case in ('immerse', 'backup-immerse', 'flair'):
                name = 'TexDepthBuffer' if case == 'flair' else 'DepthInputTex'
                (shaders / 'DepthProbe.fx').write_text(custom % (name, name))
            if case.startswith('motion'):
                (shaders / 'DepthProbe.fx').unlink()
                (stage / 'Test.ini').write_text('Techniques=Lightwarden_MotionBlur@Lightwarden_MotionBlur.fx\n')
                (shaders / 'Lightwarden_MotionBlur.fx').write_text('''#include "ReShade.fxh"
uniform bool LW_Motion < source = "lightwarden_motion"; > = false;
texture LWMB_MotionTex : LIGHTWARDEN_MOTION;
sampler Motion { Texture = LWMB_MotionTex; };
float4 Probe(float4 p:SV_Position,float2 uv:TEXCOORD):SV_Target {
    float m = LW_Motion ? tex2Dlod(Motion, float4(uv,0,0)).x : 0;
    return float4(1-m,ReShade::GetLinearizedDepth(uv),0,1);
}
technique Lightwarden_MotionBlur { pass { VertexShader=PostProcessVS; PixelShader=Probe; } }
''')
            if case == 'mxao':
                pack = Path(os.environ['LW_IMMERSE'])
                (shaders / 'DepthProbe.fx').unlink()
                shutil.copytree(pack / 'Shaders' / 'MartysMods', shaders / 'MartysMods')
                shutil.copyfile(pack / 'Shaders' / 'MartysMods_MXAO.fx', shaders / 'MartysMods_MXAO.fx')
                shutil.copytree(pack / 'Textures', stage / 'Textures')
                (stage / 'Test.ini').write_text('Techniques=MartysMods_MXAO@MartysMods_MXAO.fx\n')
                config = stage / 'ReShade.ini'
                config.write_text(config.read_text().replace('PresetPath=', 'TextureSearchPaths=.\\Textures\nPresetPath='))
            code = subprocess.run([stage / 'DepthTest.exe', case], cwd=stage, timeout=60).returncode
            if code:
                print((stage / 'ReShade.log').read_text(encoding='utf-8', errors='replace')[-1500:])
                raise RuntimeError(f'{case} failed with {code}')
    sys.exit(0)

catalog = json.loads((Path(__file__).resolve().parents[2] / 'runtimes.json').read_text(encoding='utf-8'))
light = catalog['hbyunjoe/FFXIV-Lightwarden']
version = light['tag'].removeprefix('v')
render = fixtures / f'Lightwarden-{version}.zip'
if sha256(render.read_bytes()).hexdigest() != light['files'][render.name]['sha']:
    raise ValueError(f'Bad fixture: {render.name}')

with tempfile.TemporaryDirectory(dir=Path.cwd()) as tmp:
    stage = Path(tmp)
    shutil.copyfile('Smoke.exe', stage / 'Smoke.exe')
    with ZipFile('SodiumLight.zip') as payload:
        payload.extractall(stage)
    with ZipFile(render) as package:
        for entry in package.infolist():
            name = entry.filename.removeprefix(f'Lightwarden-{version}/game folder/')
            if name == entry.filename or entry.is_dir():
                continue
            if name in ('Lightwarden.addon64', 'Lightwarden-ready.bin', 'Lightwarden-sounds.bin',
                        'Lightwarden-picked-textures.txt') or name.startswith('reshade-shaders/'):
                data = package.read(entry)
                if sha256(data).hexdigest() != light['files'][Path(name).name]['sha']:
                    raise ValueError(f'Bad renderer file: {name}')
                dest = stage / name
                dest.parent.mkdir(exist_ok=True, parents=True)
                dest.write_bytes(data)
    shaders = stage / 'reshade-shaders' / 'Shaders'
    shutil.copyfile(header, shaders / 'ReShade.fxh')
    if sys.argv[1:] == ['cold']:
        # Exercise the private FX runtime without opening the game's shared
        # scene channel. No managed controller will touch the cold frames.
        (stage / 'Lightwarden.addon64').unlink()
        subprocess.run([stage / 'Smoke.exe', 'cold'], cwd=stage, timeout=165, check=True)
        print('Verified cold start, explicit enable, mute and handoff across three DX11 devices.')
        sys.exit(0)
    if sys.argv[1:] == ['groups']:
        # Exercise the real external runtime without touching the session-wide
        # LW scene channel of a running game. Only the stage is modified.
        (stage / 'Lightwarden.addon64').unlink()
        shutil.copyfile(os.environ['LW_RESHADE_DLL'], stage / 'd3d11.dll')
        shutil.copyfile(stage / 'SodiumLight.ini', stage / 'ReShade.ini')
        (shaders / 'User.fx').write_text('''#include "ReShade.fxh"
float4 ProbePS(float4 p:SV_Position,float2 uv:TEXCOORD):SV_Target { return tex2D(ReShade::BackBuffer, uv); }
technique UserBloom { pass { VertexShader = PostProcessVS; PixelShader = ProbePS; } }
''')
        preset = stage / 'SodiumLightPreset.ini'
        preset.write_text('\n'.join(line+',UserBloom@User.fx' if line.startswith(('Techniques=', 'TechniqueSorting='))
                                    else line for line in preset.read_text(encoding='utf-8-sig').splitlines())+'\n', encoding='utf-8')
        subprocess.run([stage / 'Smoke.exe','groups'], cwd=stage, timeout=65, check=True)
        print('Verified external effect groups, overlap detection and per-group DX11 GPU timestamps.')
        sys.exit(0)
    (shaders / 'Unrelated.fx').write_text('#error Unrelated shader should never be loaded')
    child = subprocess.run([stage / 'Smoke.exe', *sys.argv[1:]], cwd=stage, timeout=165)
    log = (stage / 'SodiumLight.log').read_text(encoding='utf-8', errors='replace')
    cycles = 3 if len(sys.argv)>1 else 1
    if child.returncode or 'Unrelated.fx' in log or log.count('found 78 bridge uniform(s) in 11 effect(s)') != cycles:
        print(log[-2000:])
        raise RuntimeError(f'Lightwarden smoke test failed, exit {child.returncode}')
    print('Verified the packaged DX11 host, add-on bindings, overlay, effects and shader isolation.')

    # A partial installation must still let the program create a DXGI factory.
    api = stage / 'SodiumLightApi.dll'
    saved = api.with_suffix('.bak')
    api.rename(saved)
    subprocess.run([stage / 'Smoke.exe', 'missing'], cwd=stage, timeout=30, check=True)
    saved.rename(api)
    print('Verified DXGI forwarding when the optional API DLL is missing.')

    # Optionally exercise the real full add-on build. Only copy it into this
    # disposable test directory. Never modify the supplied binary or game.
    if os.environ.get('LW_RESHADE_DLL'):
        (shaders / 'Unrelated.fx').unlink()
        shutil.copyfile(os.environ['LW_RESHADE_DLL'], stage / 'd3d11.dll')
        shutil.copyfile(stage / 'SodiumLight.ini', stage / 'ReShade.ini')
        subprocess.run([stage / 'Smoke.exe'], cwd=stage, timeout=65, check=True)
        proxy = (stage / 'SodiumLight.log').read_text(encoding='utf-8', errors='replace')
        external = (stage / 'ReShade.log').read_text(encoding='utf-8', errors='replace')
        if ('forwarding DXGI only (route 2)' not in proxy or 'Registering hooks' in proxy or
                'Loading add-on' in proxy or 'found 78 bridge uniform(s) in 11 effect(s)' not in external):
            raise RuntimeError('Expected only the external ReShade to own rendering')
        print('Verified static dual imports, DXGI forwarding and a single external effect runtime.')
