"""Publish the three Windows executables and build one stable Velopack release."""

import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
import zipfile

from engine import add_engine

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
PACKAGE = "OrangeFoxFoundry.FoxMem"
DESKTOP = ROOT / "src/FoxMem.Desktop"


def run(*args, timeout=900):
    subprocess.run(args, cwd=ROOT, check=True, timeout=timeout)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def add_notices(stage):
    shutil.copy(ROOT / "LICENSE", stage / "LICENSE.txt")
    notices = stage / "Notices"
    notices.mkdir()
    for item in HERE.glob("*.txt"):
        shutil.copy(item, notices)

    packages = {}
    for deps in stage.rglob("FoxMem*.deps.json"):
        for name, info in json.loads(deps.read_bytes())["libraries"].items():
            if info["type"] != "project":
                identifier, version = name.removeprefix("runtimepack.").split("/")
                packages[identifier, version] = None

    cache = json.loads((DESKTOP / "obj/project.assets.json").read_bytes())["packageFolders"]
    lines = ["FoxMem for Windows", "Bootstrap 5.3.3 and Popper are included in the web assets.", ""]
    for identifier, version in sorted(packages):
        relative = Path(identifier.lower(), version.lower())
        folder = next(Path(root) / relative for root in cache if (Path(root) / relative).is_dir())
        meta = ET.parse(next(folder.glob("*.nuspec"))).find("{*}metadata")
        licence = meta.findtext("{*}license", default="See package notices")
        lines.extend([f"{identifier} {version} ({licence})", meta.findtext("{*}copyright", default=""),
                      f"https://www.nuget.org/packages/{identifier}/{version}", ""])
        for item in folder.iterdir():
            if item.is_file() and item.stem.lower() in {
                    "license", "license-mit", "licence", "third-party-notices", "notice"}:
                shutil.copy(item, notices / f"{identifier}-{item.name}")

    (notices / "Dependencies.txt").write_text("\n".join(lines), encoding="utf-8")


def verify(releases, version):
    feed = releases / "releases.win.json"
    setup = releases / f"{PACKAGE}-win-Setup.exe"
    package = releases / f"{PACKAGE}-{version}-full.nupkg"
    asset, = json.loads(feed.read_bytes())["Assets"]
    if (asset["PackageId"] != PACKAGE or asset["Type"] != "Full" or asset["Version"] != version
            or asset["FileName"] != package.name or asset["Size"] != package.stat().st_size
            or asset["SHA256"].lower() != digest(package)):
        raise ValueError("The release feed does not match the package.")
    with zipfile.ZipFile(package) as archive:
        required = ["FoxMem.exe", "FoxMem.Launcher.dll", "Velopack.dll", "Api/FoxMem.Api.exe", "Web/FoxMem.Web.exe",
                    "Api/FoxMem.ModelManagement.dll", "Web/FoxMem.ModelManagement.dll", "Web/wwwroot/models.css",
                    "Api/e_sqlite3.dll", "Web/wwwroot/app.css", "Web/wwwroot/_framework/blazor.web.js",
                    "Engine/llama-server.exe", "Engine/ggml-vulkan.dll", "Notices/llama.cpp-LICENSES.txt",
                    "LICENSE.txt", "Notices/Dependencies.txt", "Notices/Markdig-LICENSE.txt",
                    "Notices/Velopack-LICENSE.txt",
                    "Api/Anthropic.dll", "Notices/Anthropic-LICENSE", "Notices/Anthropic-LICENSE-MIT"]
        for folder in ("", "Api/", "Web/"):
            required.extend(folder + file for file in ["coreclr.dll", "hostfxr.dll"])
        for file in required:
            archive.getinfo("lib/app/" + file)
        for name in archive.namelist():
            if name.lower().endswith((".pdb", ".dpapi", ".gguf", ".gguf.part", ".db", ".sqlite", ".local.json", ".pfx", ".key")):
                raise ValueError("Unexpected file in the installer package.")
        if archive.testzip() is not None:
            raise ValueError("The Windows package is corrupt.")
    return setup, package, feed


def build(version):
    if not re.fullmatch(r"(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){2}", version):
        raise ValueError("Use a stable three-part version such as 0.1.0")
    if version == "0.0.0" or max(map(int, version.split("."))) > 65534:
        raise ValueError("Invalid Windows version.")

    output = ROOT / "artifacts" / "windows" / version
    if output.exists():
        raise FileExistsError(f"Move the previous build out of {output} before rebuilding.")
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output.parent, prefix="pack-") as temp:
        work = Path(temp)
        stage = work / "app"
        tools = work / "tools"
        releases = work / "releases"
        reference = ET.parse(DESKTOP / "FoxMem.Desktop.csproj").find(".//PackageReference[@Include='Velopack']")
        run("dotnet", "tool", "install", "vpk", "--version", reference.attrib["Version"], "--tool-path", tools)
        for name, subdir in [("Desktop", ""), ("Api", "Api"), ("Web", "Web")]:
            project = ROOT / f"src/FoxMem.{name}/FoxMem.{name}.csproj"
            run("dotnet", "publish", project, "-c", "Release", "-r", "win-x64", "--self-contained", "true",
                "-m:1", "-p:EnableSourceLink=false", f"-p:Version={version}", "-p:NuGetAuditMode=all",
                "-warnaserror:NU1903,NU1904", "-p:DebugType=None", "-o", stage / subdir)
        add_notices(stage)
        add_engine(stage, work)
        if os.name == "nt":
            run(stage / "FoxMem.exe", "--smoke-test", timeout=180)

        command = [tools / "vpk.exe"] if os.name == "nt" else [tools / "vpk", "[win]"]
        run(*command, "pack", "--packId", PACKAGE, "--packTitle", "FoxMem", "--packAuthors", "Orange Fox Foundry",
            "--packVersion", version, "--packDir", stage, "--outputDir", releases, "--mainExe", "FoxMem.exe",
            "--runtime", "win-x64", "--channel", "win", "--delta", "None",
            # llama-server needs this. Setup gets it from Microsoft if the computer does not have it.
            "--framework", "vcredist145-x64", "--icon", DESKTOP / "FoxMem.ico")

        assets = verify(releases, version)
        final = work / "verified"
        final.mkdir()
        checksums = []
        for item in assets:
            checksums.append(f"{digest(item)}  {item.name}\n")
            shutil.move(item, final / item.name)
        (final / "SHA256SUMS.txt").write_text("".join(checksums), encoding="ascii", newline="\n")
        final.rename(output)
    print(f"Verified release assets in {output}")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit("Usage: python packaging/windows/build.py 0.1.0")
    build(sys.argv[1])
