# Cutting an alpha release

One zip per platform of the runnable client, which players unzip and run with no .NET install:

| Zip | Platform |
|---|---|
| `Pulsar4X-<version>-win-x64.zip` | Windows 10 or later, 64-bit (no Visual C++ redistributable) |
| `Pulsar4X-<version>-linux-x64.zip` | Linux 64-bit |
| `Pulsar4X-<version>-osx-arm64.zip` | macOS, Apple silicon |
| `Pulsar4X-<version>-osx-x64.zip` | macOS, Intel |

Each zip holds one folder `Pulsar4X-<version>-<rid>/` with the program (`Pulsar4X.Client.Host`), the .NET runtime, the
native libraries, `Data/` (the mods), `Resources/`, `README.txt` for players, `LICENSE`, `COPYING`,
`THIRD-PARTY-NOTICES.md` and `LICENSES/`.

## Locally

Needs the .NET 10 SDK (`Pulsar4X/global.json`), python 3 and `git` (for `git describe`). Nothing is fetched at build time; OrbitalMath is the built library in `Pulsar4X/lib/OrbitalMath`. Any OS can build every RID.

```
python3 tools/release.py                           # all four, version from `git describe`
python3 tools/release.py --version 0.1.0-alpha.1   # explicit version
python3 tools/release.py --rids linux-x64 win-x64  # some of them
```

The zips go to `dist/`; do not commit them. To publish one platform by hand:
`dotnet publish Pulsar4X/Pulsar4X.Client.Host -c Release -r linux-x64 --self-contained -p:Version=0.1.0-alpha.1 -o out`.

## With GitHub Actions

`Pulsar4X/docs/release-workflow.yml` builds each zip on a runner of its own platform, smoke-tests it, and attaches all of them
(and `SHA256SUMS.txt`) to a **draft, pre-release** GitHub release. It is not in `.github/workflows` yet: a maintainer copies it to
`.github/workflows/release.yml` (pushing a workflow file needs the `workflow` scope on the token).

1. Make sure `DevBranch` builds and the tests pass.
2. Tag and push: `git tag v0.1.0-alpha.1 && git push origin v0.1.0-alpha.1` (or run the workflow by hand with that tag).
3. Open the draft release on GitHub, download one zip per platform and start it, edit the notes, then publish.

The version in the zip names, the program's `--version` and the assembly is the tag without the `v`.

## How the publish is set up

- **Folder publish, not single-file.** OrbitalMath and the other LGPL libraries stay separate dlls so that they can be replaced.
- **Not trimmed, not ReadyToRun.** The engine, the mod loader and Json.NET use reflection.
- **Natives** are `Pulsar4X.Client/Libs/<rid>/*` (not `README*`), copied flat by `Pulsar4X/build/Natives.targets` for the build or publish
  RID, or this machine's RID for a plain `dotnet build`. An empty or missing folder is skipped. Both `libSDL3.dylib` and
  `libSDL3.0.dylib` (and the same for `_image` and `_ttf`, and the Linux `.so` / `.so.0` pairs) are copied as themselves.
- **Mods:** `GameData` is published as `Data/`. A development build copies the mods to your user folder; a published build uses
  `Data/` next to the program unless `--data <folder>` is given. Saves and settings still go to the user data folder.
- **Linux** is published with invariant globalization, so the game starts without libicu installed
  (`-p:PulsarInvariantGlobalization=false` to turn it off).
- **Icon:** Windows embeds `Resources/pulsaricon.ico` in the exe (`ApplicationIcon`). Linux (and the running window on
  every OS) uses `Resources/pulsaricon.png` via `SDL_SetWindowIcon`. Linux zips also include `pulsar4x.desktop`.
- The settings are in `Pulsar4X/build/Publish.targets`; the zipping (modes, layout) is `tools/release.py`.
- The OrbitalMath licence texts are added to `LICENSES/OrbitalMath/` from `Pulsar4X/lib/OrbitalMath` (with `ORBITALMATH_COMMIT`, which names the source commit).

## Windows

The Windows zip needs **Windows 10 or later**. The native libraries are built against the UCRT, so **no Visual C++
redistributable** is needed. File names are unchanged (`SDL3.dll`, `SDL3_image.dll`, `SDL3_ttf.dll`, `cimgui.dll`).

## macOS

- **The macOS zips are not produced until the macOS native libraries are checked in** (`Libs/osx-arm64` and `Libs/osx-x64`, produced
  by `Dependancies/macOS_NativeDeps/Build-macOS.sh` or CI: `libSDL3.dylib` and `libSDL3.0.dylib` (both real files, not
  symlinks), the same pair for `_image` and `_ttf`, and `cimgui.dylib`). `tools/release.py` will not write a zip that
  cannot start: in an all-RIDs run it skips any RID that has no natives (a notice, not a zip); if that RID was the only
  one requested (`--rids osx-arm64`) it exits with an error. The release workflow does the same for its osx jobs (skip
  with a notice in the all-RIDs matrix, so the Windows and Linux zips can still be drafted). How to build and commit
  the natives is in [native-deps.md](native-deps.md).
- The libraries and the .NET apphost are **ad-hoc signed and not notarised**. macOS quarantine, the `xattr` / right-click
  Open workaround, and notarisation (which needs Jon's Apple Developer account) are described in
  [native-deps.md, "macOS quarantine and notarisation"](native-deps.md#macos-quarantine-and-notarisation). The player
  `README.txt` in the zip has the short `xattr` command.

## Checks before publishing the draft

- `./Pulsar4X.Client.Host --version` (any case) prints `Pulsar4X <version>`.
- `Data/basemod`, the natives, `Pulsar4X.Orbital.dll`, `LICENSE` and `LICENSES/` are in the folder.
- On Linux, `ls -l` shows the program and the `.so` files executable.
- Start the game and begin a new game from the main menu (the workflow only checks that it starts).
