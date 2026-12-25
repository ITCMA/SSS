"""Include notices from the exact runtime packs named by a self-contained Windows publish."""
import json
import os
from pathlib import Path
import shutil
import sys

root = Path(sys.argv[1])
packages = Path(os.environ.get("NUGET_PACKAGES") or Path.home() / ".nuget/packages")
libraries = json.loads((root / "app/Sss.Web.deps.json").read_text(encoding="utf-8-sig"))["libraries"]
for runtime in ("Microsoft.NETCore.App", "Microsoft.AspNetCore.App"):
    name = runtime + ".Runtime.win-x64"
    version, = [key.split("/")[1] for key in libraries if key.startswith("runtimepack." + name + "/")]
    source = packages / name.lower() / version
    target = root / "docs" / "licenses" / (runtime + "-" + version)
    target.mkdir(parents=True, exist_ok=True)
    for notice in ("LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT"):
        path, = [p for p in source.iterdir() if p.name.upper() == notice]
        shutil.copyfile(path, target / notice)
