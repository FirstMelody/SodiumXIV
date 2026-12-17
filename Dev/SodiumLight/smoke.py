"""Run smoke.cmd [repeat] after building, using the same LW_FIXTURES as CoreTests."""
import os
import shutil
import subprocess
import sys
import tempfile
from hashlib import sha256
from pathlib import Path
from zipfile import ZipFile

fixtures = Path(os.environ['LW_FIXTURES'])
render = fixtures / 'Lightwarden-1.208.4.zip'
header = fixtures / 'ReShade.fxh'
for path, digest in [
    (render, '7f154ac2f76bd31b734d105fcce148c2f17421e0a66caf27ceb811bd0a360635'),
    (header, '6dabfbbaf968c3871905d2ea17f96572ff7b1cec01310b5d0e5252b66b30174f')
]:
    if sha256(path.read_bytes()).hexdigest() != digest:
        raise ValueError(f'Bad fixture: {path.name}')

with tempfile.TemporaryDirectory(dir=Path.cwd()) as tmp:
    stage = Path(tmp)
    shutil.copyfile('Smoke.exe', stage / 'Smoke.exe')
    with ZipFile('SodiumLight.zip') as payload:
        payload.extractall(stage)
    with ZipFile(render) as package:
        for entry in package.infolist():
            name = entry.filename.removeprefix('Lightwarden-1.208.4/game folder/')
            if name == entry.filename or entry.is_dir():
                continue
            if name == 'Lightwarden.addon64' or name.startswith('reshade-shaders/'):
                dest = stage / name
                dest.parent.mkdir(exist_ok=True, parents=True)
                dest.write_bytes(package.read(entry))
    shaders = stage / 'reshade-shaders' / 'Shaders'
    shutil.copyfile(header, shaders / 'ReShade.fxh')
    (shaders / 'Unrelated.fx').write_text('#error Unrelated shader should never be loaded')
    child = subprocess.run([stage / 'Smoke.exe', *sys.argv[1:]], cwd=stage, timeout=165)
    log = (stage / 'SodiumLight.log').read_text(encoding='utf-8', errors='replace')
    cycles = 3 if len(sys.argv)>1 else 1
    if child.returncode or 'Unrelated.fx' in log or log.count('found 78 bridge uniform(s) in 11 effect(s)') != cycles:
        print(log[-2000:])
        raise RuntimeError(f'Lightwarden smoke test failed, exit {child.returncode}')
    print('Verified the packaged DX11 host, add-on bindings, overlay, effects and shader isolation.')
