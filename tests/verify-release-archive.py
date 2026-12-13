"""Verify the actual release ZIP against its checksum and manifest, including SDK versions."""
import hashlib
import json
from pathlib import Path, PurePosixPath
import sys
import zipfile

archive = Path(sys.argv[1])
version = sys.argv[2]
assert archive.name == f"InterceptorTGUI-{version}-win-x64.zip"
checksum = Path(str(archive) + ".sha256").read_text().split()
with archive.open("rb") as stream:
    assert checksum == [hashlib.file_digest(stream, "sha256").hexdigest(), archive.name]
with zipfile.ZipFile(archive) as z:
    names = {}
    for item in z.infolist():
        name = item.filename.replace(chr(92), "/").rstrip("/")
        path = PurePosixPath(name)
        assert not path.is_absolute() and ".." not in path.parts and ":" not in name, name
        if not item.is_dir() and not item.filename.endswith(chr(92)):
            assert name.casefold() not in names, name
            names[name.casefold()] = item.filename
    manifest = json.loads(z.read(names["release-manifest.json"]))
    assert manifest["format"] == 1 and manifest["runtime"] == "win-x64" and manifest["version"] == version
    entries = {entry["path"].casefold(): entry["sha256"] for entry in manifest["files"]}
    assert len(entries) == len(manifest["files"])
    assert set(entries) == set(names) - {"release-manifest.json"}
    for path, digest in entries.items():
        with z.open(names[path]) as stream:
            assert hashlib.file_digest(stream, "sha256").hexdigest() == digest, path
    for name in ("InterceptorTGUI.exe", "recorder/Interceptor.Recorder.exe", "update.ps1",
                 "tools/start.ps1", "tools/setup.ps1", "tools/tray.ps1", "tools/instance.ps1", "UPDATES.md", "ACTIONS.md", "GAMES.md",
                 "replay-gps.json", "replay-research.json"):
        assert name.casefold() in entries, name
    for package in ("InterceptorTGUI.Core", "InterceptorTGUI.Sdk", "InterceptorTGUI.Sdk.DependencyInjection"):
        assert f"sdk/{package}.{version}.nupkg".casefold() in entries, package
print("PASS release archive: version, checksum, complete manifest, bundled SDK")
