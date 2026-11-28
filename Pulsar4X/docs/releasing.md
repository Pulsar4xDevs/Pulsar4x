# Cutting an alpha release

One zip per platform of the runnable client, which players unzip and run with no .NET install:

| Zip | Platform |
|---|---|
| `Pulsar4X-<version>-win-x64.zip` | Windows 64-bit |
| `Pulsar4X-<version>-linux-x64.zip` | Linux 64-bit |
| `Pulsar4X-<version>-osx-arm64.zip` | macOS, Apple silicon |
| `Pulsar4X-<version>-osx-x64.zip` | macOS, Intel |

Each zip holds one folder `Pulsar4X-<version>-<rid>/` with the program (`Pulsar4X.Client.Host`), the .NET runtime, the
native libraries, `Data/` (the mods), `Resources/`, `README.txt` for players, `LICENSE`, `COPYING`,
`THIRD-PARTY-NOTICES.md` and `LICENSES/`.

## Locally

Needs the .NET 8 SDK, python 3 and `git` (the build clones OrbitalMath on first use). Any OS can build every RID.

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
  RID, or this machine's RID for a plain `dotnet build`. An empty or missing folder is skipped.
- **Mods:** `GameData` is published as `Data/`. A development build copies the mods to your user folder; a published build uses
  `Data/` next to the program unless `--data <folder>` is given. Saves and settings still go to the user data folder.
- **Linux** is published with invariant globalization, so the game starts without libicu installed
  (`-p:PulsarInvariantGlobalization=false` to turn it off).
- The settings are in `Pulsar4X/build/Publish.targets`; the zipping (modes, layout) is `tools/release.py`.
- The OrbitalMath licence texts are added to `LICENSES/OrbitalMath/` from the clone the build fetched.

## macOS

- **The macOS zips do not run until the macOS native libraries are checked in** (`Libs/osx-arm64` and `Libs/osx-x64`:
  `libSDL3`, `libSDL3_image`, `libSDL3_ttf` and `cimgui` as `.dylib`). Until then the script and the workflow print a warning and still
  produce the zips.
- The build is **not signed or notarised** (the .NET apphost is ad-hoc signed for arm64 only). macOS blocks it the first time:
  `xattr -dr com.apple.quarantine <unzipped folder>`, or right-click the program, Open. `README.txt` in the zip says so.
  Notarising needs an Apple Developer account (99 USD a year) and a decision from Jon.

## Checks before publishing the draft

- `./Pulsar4X.Client.Host --version` prints `Pulsar4X <version>`.
- `Data/basemod`, the natives, `Pulsar4X.Orbital.dll`, `LICENSE` and `LICENSES/` are in the folder.
- On Linux, `ls -l` shows the program and the `.so` files executable.
- Start the game and begin a new game from the main menu (the workflow only checks that it starts).
