from pathlib import Path
import hashlib, re, struct, zlib, zipfile, subprocess, shutil, argparse, os

archive = "21492C9D414C990AA608EBAD12D330D77357DBA1655DDE5187A0FDDBA8E4CEBA"
addon = "79871879324053D49931A9F8C1865FCB83E8146DF4A56B146D7A8A14CC7E70FE"
models = {
    "native": "2BC19BC09A7B89DD44F73E2AC0108FCC586E2154BDD0830F242F4F040E28789F",
    "fp16": "CDFA6C1EC784867182164C7836F324F087B5C9F374D0C9FE46F54999FEABF3ED",
}
root = Path(__file__).resolve().parent.parent / "Dev/obj"
marker = "SodiumNR.profile"
files = ["ReShade.ini", "renodx-dlss5.addon64", "nvngx_dlssnr.dll",
         "dlss5-dx11-bridge.addon64", "dlss5-bridge.addon64", marker]

def digest(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest().upper()

def prepare_native():
    package = root / "nvngx_dlssnr_310.9.16-nvidia.zip"
    if not package.exists():
        subprocess.run(["curl.exe", "-x", "http://127.0.0.1:10808", "-fsSL", "--retry", "2",
                        "-o", str(package.with_suffix(".part")),
                        "https://github.com/RankFTW/rhi-repo/releases/download/dlssnr-310.9.16-nvidia/" + package.name], check=True)
        package.with_suffix(".part").replace(package)
    if digest(package) != "5277355F0578D36F2A25413D8C7FF4C6F9966CEA5BAD714305F23B20173E09F6":
        raise ValueError("Unexpected native archive. Remove the cache and retry.")
    with zipfile.ZipFile(package) as z:
        entry = z.getinfo("nvngx_dlssnr.dll")
        if entry.file_size != 266424944:
            raise ValueError("Unexpected native model size")
        target = root / models["native"]
        temp = target.with_suffix(".part")
        with z.open(entry) as source, temp.open("wb") as output:
            shutil.copyfileobj(source, output)
        if digest(temp) != models["native"]:
            raise ValueError("Unexpected native model checksum")
        temp.replace(target)

def prepare():
    root.mkdir(parents=True, exist_ok=True)
    src = root / "nr-nexus.zip"
    if not src.exists():
        subprocess.run(["curl.exe", "-x", "http://127.0.0.1:10808", "-fsSL", "--retry", "2",
                        "-o", str(src.with_suffix(".part")),
                        "https://github.com/daemosofchaos/dlss-nexus/releases/download/v1.3.0/DLSS-Nexus-1.3.0-win-x64.zip"], check=True)
        src.with_suffix(".part").replace(src)
    if digest(src) != archive:
        raise ValueError("Unexpected Nexus archive. Remove the cache and retry.")
    # Read the pinned .NET single-file assembly as data. Never launch the installer.
    with zipfile.ZipFile(src) as package, package.open("DLSS-Nexus.exe") as exe:
        exe.seek(8362352)
        header, = struct.unpack("<Q", exe.read(8))
        exe.seek(header + 65)
        pos, length, packed = struct.unpack("<3Q", exe.read(24))
        exe.seek(pos)
        data = zlib.decompress(exe.read(packed), -15)
        if len(data) != length:
            raise ValueError("Unexpected assembly size")
    needed = {addon, models["fp16"]}
    for match in re.finditer(b"MZ\x90\x00", data):
        i = match.start()
        size, = struct.unpack_from("<I", data, i-4)
        if 100000 < size <= len(data)-i:
            blob = memoryview(data)[i:i+size]
            key = hashlib.sha256(blob).hexdigest().upper()
            if key in needed:
                (root / key).write_bytes(blob)
                needed.remove(key)
    if needed:
        raise ValueError("Missing verified components")
    prepare_native()
    print("Verified RenoDX 10.8, native 310.9.16 and unsigned FP16 310.9.16")

def configure(text):
    lines = text.splitlines()
    def section(name, settings):
        header = "[" + name.lower() + "]"
        if not any(line.strip().lower() == header for line in lines):
            lines.extend(["", "[" + name + "]"])
        start, = [i+1 for i,s in enumerate(lines) if s.strip().lower()==header]
        end = next((i for i in range(start,len(lines)) if lines[i].strip().startswith("[")),len(lines))
        body = []
        for line in lines[start:end]:
            key, sep, value = line.partition("=")
            if sep and key.strip().lower() in {k.lower() for k in settings}:
                continue
            if sep and name=="ADDON" and key.strip().lower()=="disabledaddons":
                line = key+"="+",".join(v for v in value.split(",") if v.strip().lower().split("@")[-1]!="renodx-dlss5.addon64")
            body.append(line)
        lines[start:end] = body + [k+"="+v for k,v in settings.items()]
    section("ADDON", {})
    section("RenoDX.DLSS5", dict(DX11Source="native", NeuralUplift="1", NRPasses="1",
                                  EnableHooks="1", NRRuntimePath="nvngx_dlssnr.dll"))
    return "\n".join(lines)+"\n"

# This known local full-add-on proxy was previously disabled by renaming it.
# Never replace an active graphics proxy or activate an arbitrary DLL.
proxy_hash = "0CEE63F9C9F13F3AC909C5B4903F4DBB4B719A7AB3B4F13B0DEAF83C814B94F7"

def change(game, mode, enable_reshade=False):
    backup = game / ".SodiumNR-backup"
    proxy, parked = game/"dxgi.dll", game/"dxgi.dll.reshade"
    if not (game/"ffxiv_dx11.exe").is_file():
        raise ValueError("Expected the FFXIV game folder")
    if any(p.is_symlink() or p.is_junction() for p in [backup, *(game/f for f in files)]):
        raise ValueError("Unexpected linked path")
    if mode=="restore":
        if not (backup/"ready").is_file():
            raise ValueError("No completed backup")
        if (backup/"proxy-created").is_file() and proxy.exists():
            if proxy.is_symlink() or digest(proxy)!=proxy_hash:
                raise ValueError("ReShade proxy changed since installation; refusing to move it")
            proxy.rename(backup/"dxgi.dll.current")
        for name in files:
            old = backup/(name+".bak")
            if (game/name).exists():
                shutil.copy2(game/name,backup/(name+".current"))
            if old.exists():
                shutil.copy2(old,game/name)
            elif (game/name).exists():
                (game/name).rename(backup/(name+".new"))
        backup.rename(game/(".SodiumNR-restored-"+os.urandom(6).hex()))
        return
    if enable_reshade:
        if any(os.path.lexists(game/n) for n in ("dxgi.dll","d3d11.dll")):
            raise ValueError("An active graphics proxy is already installed")
        if parked.is_symlink() or digest(parked)!=proxy_hash:
            raise ValueError("Unrecognized ReShade proxy")
    elif not any((game/name).is_file() for name in ("dxgi.dll","d3d11.dll")):
        print("Warning: no local DXGI/D3D11 proxy. Activate full add-on ReShade before testing.")
    if backup.exists() or (game/marker).exists():
        raise ValueError("Restore the previous profile first")
    if any((game/n).exists() for n in ["renodx-dlss.addon64","gitc-uplift.addon64","dlss5-feeder.addon64"]):
        raise ValueError("Disable the other neural provider first")
    ini = configure((game/"ReShade.ini").read_text(encoding="utf-8-sig"))
    assets = {"renodx-dlss5.addon64":addon, "nvngx_dlssnr.dll":models[mode]}
    for key in assets.values():
        if digest(root/key)!=key:
            raise ValueError("Component checksum mismatch")
    backup.mkdir()
    for name in files:
        if (game/name).exists():
            shutil.copy2(game/name,backup/(name+".bak"))
    (backup/"ready").touch()
    try:
        for name in files[3:5]:
            (game/name).unlink(missing_ok=True)
        for name,key in assets.items():
            shutil.copyfile(root/key,game/name)
            if digest(game/name)!=key:
                raise IOError(name)
        (game/"ReShade.ini").write_text(ini,encoding="utf-8")
        (game/marker).write_text(mode,encoding="ascii")
        if enable_reshade:
            staged = backup/"proxy.tmp"
            shutil.copy2(parked,staged)
            if digest(staged)!=proxy_hash:
                raise IOError("ReShade copy mismatch")
            staged.rename(proxy)
            (backup/"proxy-created").touch()
    except Exception:
        change(game,"restore")
        raise

if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("mode",choices=["prepare","native","fp16","restore"])
    parser.add_argument("game",type=Path,nargs="?")
    parser.add_argument("--accept-unsigned",action="store_true")
    parser.add_argument("--enable-reshade",action="store_true")
    args=parser.parse_args()
    if args.mode=="prepare":
        prepare()
    else:
        if not args.game or (args.mode=="fp16" and not args.accept_unsigned):
            parser.error("Specify game directory. FP16 requires --accept-unsigned")
        tasks=subprocess.check_output(["tasklist.exe","/FI","IMAGENAME eq ffxiv_dx11.exe"])
        if b"ffxiv_dx11.exe" in tasks.lower():
            parser.error("Close FFXIV before changing profiles")
        change(args.game.resolve(strict=True),args.mode,args.enable_reshade)
        print(args.mode,"complete. Full add-on ReShade must be active for NR.")
