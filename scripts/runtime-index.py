"""Collect only the release metadata used by the plugin. Run from repo root."""
import json
import re
import subprocess
from pathlib import Path

def api(path):
    return json.loads(subprocess.check_output(["gh", "api", "repos/" + path]))

def collect(repo, prefix, names):
    tag = api(repo + "/releases/latest")["tag_name"]
    if not re.fullmatch(r"v?[0-9]+(?:[.][0-9]+){1,3}", tag):
        raise ValueError(tag)
    tree = api(f"{repo}/git/trees/{tag}?recursive=1")
    entries = {item["path"]: item for item in tree["tree"] if item["type"] == "blob"}
    files = {}
    for name in names:
        item = entries[prefix + name]
        if not re.fullmatch("[0-9a-f]{40}", item["sha"]) or not 100000 < item["size"] < 268435456:
            raise ValueError(name)
        files[name] = {k: item[k] for k in ("sha", "size")}
    return {"tag": tag, "files": files}

index = {
    "NVIDIA/DLSS": collect("NVIDIA/DLSS", "lib/Windows_x86_64/rel/", ["nvngx_dlss.dll"]),
    "GPUOpen-LibrariesAndSDKs/FidelityFX-SDK": collect("GPUOpen-LibrariesAndSDKs/FidelityFX-SDK", "Kits/FidelityFX/signedbin/", ["amd_fidelityfx_framegeneration_dx12.dll"]),
    "intel/xess": collect("intel/xess", "bin/", ["libxess.dll", "libxess_fg.dll", "libxell.dll"]),
}
Path("runtimes.json").write_text(json.dumps(index, indent=2) + chr(10), encoding="utf-8")
