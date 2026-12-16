import sys, tempfile
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/"scripts"))
import nr

with tempfile.TemporaryDirectory(dir=nr.root) as tmp:
    game=Path(tmp)
    (game/"ffxiv_dx11.exe").touch()
    (game/"ReShade.ini").write_bytes(b"[ADDON]\r\nDisabledAddons=other,DLSS 5@renodx-dlss5.addon64\r\n[RenoDX.DLSS5]\r\nNeuralUplift=0\r\n")
    for name in nr.files[1:4]:
        (game/name).write_bytes(b"old")
    for mode,key in nr.models.items():
        original={p.name:p.read_bytes() for p in game.iterdir() if p.is_file()}
        nr.change(game,mode)
        assert nr.digest(game/nr.files[2])==key
        assert nr.digest(game/nr.files[1])==nr.addon
        assert not (game/nr.files[3]).exists()
        cfg=(game/"ReShade.ini").read_text()
        assert "DisabledAddons=other\n" in cfg and "NeuralUplift=1" in cfg and "DX11Source=native" in cfg
        assert nr.configure(cfg)==cfg
        nr.change(game,"restore")
        assert original=={p.name:p.read_bytes() for p in game.iterdir() if p.is_file()}
        print("PASS",mode,"install and restore")
