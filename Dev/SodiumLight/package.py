"""Bundle only the host and its defaults. Lightwarden is downloaded by the user."""
from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED
from hashlib import sha256
import sys

here = Path(__file__).resolve().parent
out = here.parent / 'obj' / 'SodiumLight'
src = out / 'reshade'
dll = out / 'SodiumLight.dll'
notices = ['SodiumLight DX11, derived from ReShade 6.8.0\nhttps://github.com/crosire/reshade/tree/v6.8.0']
if sys.argv[1:] == ['controls-only']:
    with ZipFile(out / 'SodiumLight.Controls.zip', 'w', compression=ZIP_DEFLATED) as z:
        z.write(out / 'SodiumLightControl.addon64', 'SodiumLightControl.addon64')
    sys.exit(0)
for path in ['LICENSE.md', 'deps/minhook/LICENSE.txt', 'deps/stb/LICENSE', 'deps/utfcpp/LICENSE',
             'deps/jxl_simple_lossless/LICENSE', 'deps/spirv/LICENSE', 'deps/d3d12/LICENSE',
             'deps/d3d12on7/LICENSE.txt', 'deps/d3d911on12/LICENSE.txt']:
    raw = (src / path).read_bytes()
    try:
        text = raw.decode('utf-8-sig')
    except UnicodeDecodeError:
        text = raw.decode('cp1252')
    notices.append(path + '\n' + text)
notices.append('fpng\n' + (src / 'deps/fpng/src/fpng.cpp').read_text(encoding='utf-8-sig').rsplit('/*', 1)[-1])
notice = '\n\n'.join(notices)
(out / 'SodiumLight-Notices.txt').write_text(notice, encoding='utf-8')
with ZipFile(out / 'SodiumLight.zip', 'w', compression=ZIP_DEFLATED) as z:
    for name in ['SodiumLight.ini', 'SodiumLightPreset.ini']:
        z.write(here / name, name)
    z.writestr('SodiumLight-Notices.txt', notice)
    z.write(out / 'SodiumLightApi.dll', 'SodiumLightApi.dll')
    z.write(out / 'SodiumLightControl.addon64', 'SodiumLightControl.addon64')
    z.write(dll, 'dxgi.dll')
print('SodiumLight SHA-256', sha256(dll.read_bytes()).hexdigest())
