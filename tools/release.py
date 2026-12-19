#!/usr/bin/env python3
"""Publish the Pulsar4X client for each platform and zip it: Pulsar4X-<version>-<rid>.zip.

    python3 tools/release.py                          all four RIDs, version from `git describe`
    python3 tools/release.py --version 0.1.0-alpha.1  explicit version (a leading v is dropped)
    python3 tools/release.py --rids linux-x64         only some RIDs
    python3 tools/release.py --out dist --keep        output folder, keep the publish folders

Needs the .NET 10 SDK and python 3 (standard library only). Every RID can be built on any OS: a self-contained publish only
downloads that platform's runtime pack. The zip is written by this script rather than Compress-Archive or `zip` so the
executable bit of the program and of the native libraries is kept on Linux and macOS whatever machine made the zip.
See Pulsar4X/docs/releasing.md.
"""
import argparse
import os
import shutil
import subprocess
import sys
import time
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SOLUTION_DIR = ROOT / "Pulsar4X"
HOST = SOLUTION_DIR / "Pulsar4X.Client.Host"
ALL_RIDS = ["win-x64", "linux-x64", "osx-arm64", "osx-x64"]
EXE = "Pulsar4X.Client.Host"


def default_version():
    try:
        out = subprocess.run(["git", "describe", "--tags", "--always", "--dirty"], cwd=ROOT, capture_output=True, text=True, check=True).stdout.strip()
        if out.startswith("v"):
            return out[1:]
        return out if out[:1].isdigit() else "0.0.0-" + out  # no tag yet: just a commit id
    except Exception:
        return "0.0.0-dev"


def natives_present(rid):
    libs = SOLUTION_DIR / "Pulsar4X.Client" / "Libs" / rid
    return libs.is_dir() and any(p.is_file() and not p.name.upper().startswith("README") for p in libs.iterdir())


def publish(rid, version, config, target):
    if target.exists():
        shutil.rmtree(target)
    cmd = ["dotnet", "publish", str(HOST), "-c", config, "-r", rid, "--self-contained", "-m:2", f"-p:Version={version}", "-o", str(target), "-nologo", "-v", "q", "-clp:ErrorsOnly"]
    print("+", " ".join(cmd), flush=True)
    subprocess.run(cmd, cwd=SOLUTION_DIR, check=True)


def is_executable(rid, rel):
    if rid.startswith("win"):
        return False
    name = rel.name
    return name in (EXE, "createdump") or name.endswith((".so", ".dylib")) or ".so." in name or ".dylib" in name


def make_zip(rid, version, publish_dir, out_dir):
    top = f"Pulsar4X-{version}-{rid}"
    zip_path = out_dir / f"{top}.zip"
    if zip_path.exists():
        zip_path.unlink()
    stamp = time.gmtime(int(os.environ.get("SOURCE_DATE_EPOCH", time.time())))[:6]
    with zipfile.ZipFile(zip_path, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        def add(arc, data, mode):
            info = zipfile.ZipInfo(f"{top}/{arc}", stamp)
            info.create_system = 3  # unix: the mode below is honoured by unzip, Finder and Linux archive tools
            info.external_attr = (0o100000 | mode) << 16
            info.compress_type = zipfile.ZIP_DEFLATED
            z.writestr(info, data)
        files = sorted(p for p in publish_dir.rglob("*") if p.is_file())
        # Same bytes on every machine: sorted, fixed time stamps, explicit modes.
        for p in files:
            rel = p.relative_to(publish_dir)
            add(rel.as_posix(), p.read_bytes(), 0o755 if is_executable(rid, rel) else 0o644)
        add("README.txt", (ROOT / "tools" / "release" / "PLAYER-README.txt").read_bytes(), 0o644)
        if rid.startswith("linux"):
            add("pulsar4x.desktop", (ROOT / "tools" / "release" / "pulsar4x.desktop").read_bytes(), 0o644)
    return zip_path


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--version", default=None)
    ap.add_argument("--rids", nargs="+", default=ALL_RIDS, choices=ALL_RIDS)
    ap.add_argument("--out", default=str(ROOT / "dist"))
    ap.add_argument("--configuration", default="Release")
    ap.add_argument("--keep", action="store_true", help="keep the publish folders next to the zips")
    args = ap.parse_args()
    version = (args.version or default_version()).lstrip("v")
    out = Path(args.out).resolve()
    out.mkdir(parents=True, exist_ok=True)
    if shutil.which("dotnet") is None:
        sys.exit("dotnet was not found on the PATH (the .NET 10 SDK is needed)")
    # Missing natives: fail if this RID was the only one requested (an explicit
    # `--rids osx-arm64`, or a CI job for one platform). Skip that RID with a
    # notice when several were asked for (the default all-four run), so a
    # broken zip is never written. Libs/osx-* currently hold only a README.
    requested = list(args.rids)
    to_build, skipped = [], []
    for rid in requested:
        if natives_present(rid):
            to_build.append(rid)
            continue
        msg = (f"{rid}: Pulsar4X.Client/Libs/{rid} has no native libraries "
               "(no .dylib/.so/.dll besides a README), so a zip for that RID would not start.")
        if len(requested) == 1:
            sys.exit(msg + " Refusing to build it. Add the natives (see Pulsar4X/docs/native-deps.md) and re-run.")
        skipped.append(msg)
        print("SKIP:", msg, "Skipping this RID.", flush=True)
        if os.environ.get("GITHUB_ACTIONS"):
            print(f"::notice::{msg} Skipping this RID.", flush=True)
    if not to_build:
        sys.exit("No requested RID has native libraries; nothing to package.")
    results = []
    for rid in to_build:
        folder = out / f"publish-{rid}"
        publish(rid, version, args.configuration, folder)
        z = make_zip(rid, version, folder, out)
        if not args.keep:
            shutil.rmtree(folder)
        results.append(z)
        print(f"{z.name}  {z.stat().st_size / 1e6:.1f} MB", flush=True)
    print()
    for w in skipped:
        print("SKIP:", w)
    print(f"{len(results)} zip(s) in {out}")


if __name__ == "__main__":
    main()
