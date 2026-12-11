"""Pack verification: inspect manifests and consume from an independent temporary project."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
import zipfile

ROOT = Path(__file__).resolve().parents[1]
feed = Path(sys.argv[1]).resolve()
version = sys.argv[2]
ids = ("InterceptorTGUI.Core", "InterceptorTGUI.Sdk", "InterceptorTGUI.Sdk.DependencyInjection")
expected = {
    ids[0]: set(),
    ids[1]: {ids[0]},
    ids[2]: {ids[1], "Microsoft.Extensions.Http"},
}
for package in ids:
    with zipfile.ZipFile(feed / f"{package}.{version}.nupkg") as archive:
        manifest = next(n for n in archive.namelist() if n.endswith(".nuspec"))
        root = ET.fromstring(archive.read(manifest))
        for node in root.iter():
            node.tag = node.tag.split("}")[-1]
        metadata = root.find("metadata")
        assert metadata.findtext("id") == package
        assert metadata.findtext("version") == version
        deps = {d.attrib["id"]: d.attrib["version"] for d in metadata.findall(".//dependency")}
        assert set(deps) == expected[package], (package, deps)
        for dependency, dependency_version in deps.items():
            if dependency.startswith("InterceptorTGUI."):
                # NuGet may serialize a minimum version as a bare version or range.
                assert dependency_version == version or dependency_version.startswith("[" + version), deps
        assert "SDK.md" in archive.namelist()
        dlls = [n for n in archive.namelist() if n.startswith("lib/") and n.endswith(".dll")]
        assert len(dlls) == 1 and dlls[0].startswith("lib/net10.0/"), dlls

with tempfile.TemporaryDirectory(prefix="interceptor-nuget-consumer-") as directory:
    work = Path(directory)
    shutil.copyfile(ROOT / "tests/package-consumer/Program.cs", work / "Program.cs")
    (work / "Consumer.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup>
<ItemGroup><PackageReference Include="{ids[2]}" Version="{version}" /></ItemGroup>
</Project>""", encoding="utf-8")
    config = ET.Element("configuration")
    sources = ET.SubElement(config, "packageSources")
    ET.SubElement(sources, "clear")
    ET.SubElement(sources, "add", key="interceptor-local", value=str(feed))
    ET.SubElement(sources, "add", key="nuget.org", value="https://api.nuget.org/v3/index.json")
    mapping = ET.SubElement(config, "packageSourceMapping")
    ET.SubElement(ET.SubElement(mapping, "packageSource", key="interceptor-local"), "package", pattern="InterceptorTGUI.*")
    ET.SubElement(ET.SubElement(mapping, "packageSource", key="nuget.org"), "package", pattern="*")
    ET.ElementTree(config).write(work / "NuGet.Config", encoding="utf-8", xml_declaration=True)
    env = dict(os.environ, NUGET_PACKAGES=str(work / "packages"))
    def run(*args):
        subprocess.run(["dotnet", *args], cwd=work, env=env, check=True)
    run("restore", "Consumer.csproj", "--configfile", str(work / "NuGet.Config"))
    run("run", "--project", "Consumer.csproj", "-c", "Release", "--no-restore")
    assets = json.loads((work / "obj/project.assets.json").read_text())
    libs = assets["libraries"]
    assert all(f"{package}/{version}" in libs for package in ids), list(libs)
    assert not any(v.get("type") == "project" for v in libs.values()), list(libs)
    assert not any("Interceptor.Modules" in k for k in libs), list(libs)
print("PASS package manifests and transitive local-feed restore without project references")
