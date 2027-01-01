"""Compare the released Windows runtime packs with Microsoft's supported security baseline."""
import json
from pathlib import Path
import re
import sys
import urllib.request
from zipfile import ZipFile

PACKS = {
    "Microsoft.NETCore.App.Runtime.win-x64": "runtime",
    "Microsoft.AspNetCore.App.Runtime.win-x64": "aspnetcore-runtime",
}
METADATA = "https://builds.dotnet.microsoft.com/dotnet/release-metadata"


def version(value):
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", value):
        raise ValueError(f"Expected a stable three-component version, got {value!r}")
    return tuple(map(int, value.split(".")))


def read_metadata(url):
    with urllib.request.urlopen(url, timeout=30) as response:
        return json.load(response)


def bundled_versions(archive):
    with ZipFile(archive) as package:
        dependencies = json.loads(package.read("sss/app/Sss.Web.deps.json"))["libraries"]
    for pack, component in PACKS.items():
        prefix = f"runtimepack.{pack}/"
        packed, = (key.removeprefix(prefix) for key in dependencies if key.startswith(prefix))
        yield component, packed


def review(archive, metadata=read_metadata):
    channels = {item["channel-version"]: item for item in metadata(f"{METADATA}/releases-index.json")["releases-index"]}
    catalogs = {}
    failed = False
    for component, packed in bundled_versions(archive):
        installed = version(packed)
        channel = f"{installed[0]}.{installed[1]}"
        if channels[channel]["support-phase"] not in ("active", "maintenance"):
            print(f"{component} {packed}: .NET {channel} is outside stable support.")
            failed = True
            continue
        if channel not in catalogs:
            catalogs[channel] = metadata(f"{METADATA}/{channel}/releases.json")["releases"]
        available = [(version(row[component]["version"]), row["security"]) for row in catalogs[channel]
                     if component in row and re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", row[component]["version"])]
        latest = max(v for v, _ in available)
        security = max((v for v, fixed in available if fixed), default=None)
        display = lambda v: ".".join(map(str, v))
        print(f"{component} {packed}; latest stable {display(latest)}; "
              f"latest security release {display(security) if security else 'none listed'}.")
        if security and installed < security:
            failed = True
    return failed


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit("Usage: python3 scripts/Check-BundledRuntime.py <released-win-x64.zip>")
    sys.exit(int(review(Path(sys.argv[1]))))
