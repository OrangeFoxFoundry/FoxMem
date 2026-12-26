"""Fetch the pinned llama-server build, check where it came from and stage the files FoxMem needs."""

from datetime import datetime, timedelta, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import urllib.request
import zipfile

REPOSITORY = "ggml-org/llama.cpp"
WORKFLOW = f"{REPOSITORY}/.github/workflows/release-publish.yml"
# Gives other people time to spot a bad build before FoxMem ships it.
MINIMUM_AGE = timedelta(days=14)
MAXIMUM_SIZE = 200 * 1024**2

# llama.cpp ships other tools in the same archive, including a network RPC server. FoxMem needs none of them.
FILES = ["llama-server.exe", "llama-server-impl.dll", "llama-common.dll", "llama.dll", "mtmd.dll",
         "ggml.dll", "ggml-base.dll", "ggml-vulkan.dll", "libomp.dll"]
PROCESSORS = re.compile(r"ggml-cpu-[a-z0-9]+\.dll")
LICENCES = {"llama.cpp", "cpp-httplib", "jsonhpp", "BoringSSL", "LLVM OpenMP"}
# Every option that LocalServices and LlamaServer pass. An unknown one stops llama-server starting.
OPTIONS = ["--model", "--alias", "--host", "--port", "--embedding", "--pooling", "--device", "--n-gpu-layers",
           "--ctx-size", "--batch-size", "--ubatch-size", "--parallel", "--threads", "--list-devices", "--fit",
           "LLAMA_ARG_LOAD_MODE"]


def check_hash(data, expected):
    if hashlib.sha256(data).hexdigest() != expected:
        raise ValueError("The llama.cpp archive does not match the pinned SHA-256.")


def check_age(report, now):
    """Use the signed log time, because a release date can be edited."""
    times = [datetime.fromisoformat(stamp["timestamp"])
             for entry in json.loads(report) for stamp in entry["verificationResult"]["verifiedTimestamps"]]
    if not times:
        raise ValueError("The llama.cpp build record has no verified time.")
    if now - max(times) < MINIMUM_AGE:
        raise ValueError(f"This llama.cpp build is less than {MINIMUM_AGE.days} days old. Pin an older one.")


def select(names):
    """Pick the files to ship by exact name, so nothing new slips in with an update."""
    missing = set(FILES) - set(names)
    processors = [name for name in names if PROCESSORS.fullmatch(name)]
    if missing or "ggml-cpu-x64.dll" not in processors:
        raise ValueError(f"The llama.cpp archive is missing files: {sorted(missing) or 'ggml-cpu-x64.dll'}")
    return sorted(FILES + processors)


def read_licences(binary):
    """llama.exe embeds the licence of everything it is built from. The archive has no separate copy of most."""
    found = {match[1].decode(): match[2].decode().strip()
             for match in re.finditer(rb"License for ([^\n\0]{1,60})\n=+\n\n([^\0]+)", binary)}
    if missing := LICENCES - found.keys():
        raise ValueError(f"Missing llama.cpp licence texts: {sorted(missing)}")
    return found


def add_engine(stage, work):
    pin = json.loads(Path(__file__).with_name("llama.json").read_bytes())
    name = f"llama-{pin['build']}-bin-win-vulkan-x64.zip"
    archive = work / name
    url = f"https://github.com/{REPOSITORY}/releases/download/{pin['build']}/{name}"
    with urllib.request.urlopen(url, timeout=60) as response:
        data = response.read(MAXIMUM_SIZE + 1)
    check_hash(data, pin["sha256"])
    archive.write_bytes(data)

    # The hash proves this is the file that was pinned. This proves llama.cpp's own workflow built it.
    report = subprocess.run(
        ["gh", "attestation", "verify", archive, "--repo", REPOSITORY, "--signer-workflow", WORKFLOW,
         "--source-ref", "refs/heads/master", "--deny-self-hosted-runners", "--format", "json"],
        check=True, timeout=120, stdout=subprocess.PIPE).stdout
    check_age(report, datetime.now(timezone.utc))

    engine = stage / "Engine"
    engine.mkdir()
    with zipfile.ZipFile(archive) as source:
        for item in select(source.namelist()):
            (engine / item).write_bytes(source.read(item))
        licences = read_licences(source.read("llama.exe"))

    text = [f"llama.cpp {pin['release']} ({pin['build']})", f"https://github.com/{REPOSITORY}", ""]
    for title, licence in sorted(licences.items()):
        text.extend([title, "=" * len(title), "", licence, ""])
    (stage / "Notices" / "llama.cpp-LICENSES.txt").write_text("\n".join(text), encoding="utf-8")

    if os.name == "nt":
        server = engine / "llama-server.exe"
        # This also fails if a file it needs was left out.
        help_text = subprocess.run([server, "--help"], check=True, timeout=60, capture_output=True).stdout.decode()
        if unknown := [option for option in OPTIONS if not re.search(rf"{option}(?![\w-])", help_text)]:
            raise ValueError(f"This llama-server build does not support {unknown}.")
        subprocess.run([server, "--list-devices"], check=True, timeout=60, capture_output=True)
