# Updating ImGui and SDL3 natives

Newcomers do not do any of this. `git clone` and `dotnet build` is enough:
ImGui.NET, SDL3-CS and the native libraries are checked in under
`Pulsar4X.Client/Libs` (managed DLLs at the top level, natives in
`linux-x64` and `win-x64`). `osx-arm64` and `osx-x64` exist but hold only a
README until someone runs the macOS script or workflow (see below).

The natives are rebuilt only when a maintainer deliberately updates ImGui or
SDL3. One script per platform, all reading the same pins in
`Pulsar4X/Dependancies/versions.sh`:

| Platform | Script | Runs on | Needs |
|---|---|---|---|
| linux-x64 | `Imgui_LinuxDeps/Build-Imgui.sh`, `Pulsar4x-SDL3_LinuxDeps/Build-SDL3.sh` | Linux | Docker or Podman |
| win-x64 | `Windows_NativeDeps/Build-Windows.sh` | Linux (cross-build) | Docker or Podman |
| osx-arm64, osx-x64 | `macOS_NativeDeps/Build-macOS.sh` | a Mac or macOS runner | Xcode command line tools, cmake, git |

They are not run by a normal build or by CI on push. Use
`docs/native-deps-workflow.yml` for a manual CI rebuild.

## Why the Steam Runtime (sniper) container

The scripts build inside `registry.gitlab.steamos.cloud/steamrt/sniper/sdk`
so the resulting `.so` files have a **glibc 2.29** floor (the checked-in
`cimgui.so` and `libSDL3.so` need `GLIBC_2.29`). Public NuGet natives for
the same libraries need **glibc 2.38** (ppy.SDL3-CS is 2.34) and fail to
load on Ubuntu 22.04 (glibc 2.35) and Debian 12 (glibc 2.36). That is why
these libraries were taken off NuGet and built in sniper, and why a
maintainer update should keep using that container rather than a host or
CI image with a newer glibc.

The sniper image is pinned by digest in `Pulsar4X/Dependancies/versions.sh`.
`libSDL3_ttf.so` still needs the system's `libharfbuzz.so.0` and
`libfreetype.so.6` at run time.

## Maintainer procedure

All pins live in **`Pulsar4X/Dependancies/versions.sh`**. Bump them there;
do not hard-code versions in the scripts.

1. Edit `versions.sh`. Change only the refs you intend to update (ImGui tags,
   SDL / SDL_image / SDL_ttf / SDL3-CS commits, or the sniper image digest).
   Keep the wrapper and the natives consistent with each other; see the
   mismatch note in that file.
2. On a Linux machine with Docker:
   - ImGui: `Pulsar4X/Dependancies/Imgui_LinuxDeps/Build-Imgui.sh`
   - SDL: `Pulsar4X/Dependancies/Pulsar4x-SDL3_LinuxDeps/Build-SDL3.sh`

   Both can be run from any directory. They write managed DLLs to
   `Pulsar4X.Client/Libs/` and natives to `Pulsar4X.Client/Libs/linux-x64/`.
   Scratch files go in each script's `build-dir/` (gitignored).
3. Confirm the output layout: `ImGui.NET.dll` and `SDL3-CS.dll` at the top
   of `Libs/`, not under `linux-x64/`; natives as
   `cimgui.so`, `libSDL3.so` + `libSDL3.so.0`, and the same pair for
   `_image` and `_ttf`. The versioned names (`libSDL3.so.0.5.0` and so on)
   are not shipped: SDL3-CS DllImports `SDL3` (loaded as `libSDL3.so`) and
   the image/ttf libraries also need the SONAME `libSDL3.so.0`. The two
   names are real files, not symlinks, so a Windows checkout of the repo
   still has both.
4. Build and run the focused tests (`export PATH=$HOME/.dotnet:$PATH
   DOTNET_ROOT=$HOME/.dotnet` if the SDK is installed that way):

   ```
   cd Pulsar4X
   dotnet build Pulsar4X.sln -m:2
   dotnet test Pulsar4X.Tests/Pulsar4X.Tests.csproj --no-build -m:2
   ```

   After the client build, `Pulsar4X.Client.Host/bin/Debug/net10.0/` (or the
   matching Configuration) should contain `cimgui.so`, `libSDL3.so`,
   `libSDL3.so.0`, and the image/ttf pair. Play-test the client on Linux if
   natives changed.
5. Commit the pin change and the new binaries together. Rollback is reverting
   that commit.

### Windows (win-x64)

`Pulsar4X/Dependancies/Windows_NativeDeps/Build-Windows.sh [--skip-wine]`
cross-builds `SDL3.dll`, `SDL3_image.dll`, `SDL3_ttf.dll` and `cimgui.dll`
on Linux in a container, into `Libs/win-x64/` with the same file names as
before. Set `PULSAR_WIN_OUT=<dir>` to write somewhere else (a trial build).

- Toolchain: llvm-mingw (`MINGW_IMAGE` in `versions.sh`, pinned by image
  digest), target `x86_64-w64-mingw32`, Windows UCRT runtime (Windows 10 or
  later; no Visual C++ redistributable needed). The command is `docker`; it
  is Podman through the podman-docker shim too, and files in the output
  folder end up owned by you with either engine.
- SDL3, SDL_image and SDL_ttf are built at the same `SDL_REF`,
  `SDL_IMAGE_REF` and `SDL_TTF_REF` as Linux and macOS. SDL_image uses its
  built-in stb_image loaders (PNG, JPEG, BMP and the other simple formats the
  client needs; no AVIF, JXL, TIFF or WebP). `cimgui.dll` is Dear ImGui core
  at `CIMGUI_REF`, with the C++ runtime linked in statically.
- **freetype and harfbuzz are vendored and linked statically** into
  `SDL3_ttf.dll` (from the SDL_ttf submodules, with plutosvg and plutovg), so
  there are no separate freetype or harfbuzz DLLs.
- Dependency check: the script runs `llvm-objdump -p` on every DLL and fails
  unless it imports only Windows system DLLs (`kernel32`, `user32`,
  `api-ms-win-crt-*` and so on) and, for image and ttf, `SDL3.dll`.
- Smoke test: it builds `Dependancies/smoke/native-smoke.c` for Windows and
  loads all four DLLs under **Wine** in a second container (Ubuntu's `wine64`
  from apt, not pinned): `LoadLibrary` of each, then it prints
  `SDL_GetVersion`, `SDL_GetRevision`, `IMG_Version`, `TTF_Version`, the
  freetype and harfbuzz versions and `igGetVersion`, and decodes a PNG through
  SDL_image. This proves the DLLs load and run; it does not replace playing the
  client on Windows. `--skip-wine` skips this step.

### macOS (osx-arm64, osx-x64)

`Pulsar4X/Dependancies/macOS_NativeDeps/Build-macOS.sh [--arch arm64|x64|both]
[--skip-smoke]` runs on a Mac (or a macOS CI runner) and builds each
architecture separately with `CMAKE_OSX_ARCHITECTURES` and
`CMAKE_OSX_DEPLOYMENT_TARGET` (`MACOS_DEPLOYMENT_TARGET`, 11.0, in
`versions.sh`). Output: `Libs/osx-arm64/` and `Libs/osx-x64/` (or
`$PULSAR_MAC_OUT/<rid>/`) with these real files, no symlinks:
`libSDL3.dylib` + `libSDL3.0.dylib`, `libSDL3_image.dylib` +
`libSDL3_image.0.dylib`, `libSDL3_ttf.dylib` + `libSDL3_ttf.0.dylib`,
`cimgui.dylib`.

- Install names: each library gets the id `@rpath/<name>.0.dylib`
  (`@rpath/cimgui.dylib` for cimgui) and an `LC_RPATH` of `@loader_path`.
  `libSDL3_image` and `libSDL3_ttf` refer to `@rpath/libSDL3.0.dylib`, so they
  find SDL3 in their own folder. The client's output or publish folder needs no
  `install_name_tool` or rpath edits. The `.dylib` and `.0.dylib` copies carry
  the same id, so loading `libSDL3.dylib` first still satisfies image and ttf
  (one SDL, not two); the smoke test fails if two SDL images get loaded.
- freetype and harfbuzz (and plutosvg) are vendored and linked statically
  into `libSDL3_ttf`. SDL_image uses the system ImageIO framework. The script
  fails if any library depends on anything but `/usr/lib`, `/System/Library`
  or `@rpath/libSDL3.0.dylib`.
- Each file is ad-hoc code signed (`codesign --sign -`), which Apple silicon
  requires after `install_name_tool`. It then builds and runs
  `native-smoke.c` (the other architecture needs Rosetta, otherwise that smoke
  test is skipped with a message).
- **Not verified**: the script was written on Linux and has only had
  `bash -n` and shellcheck. Nobody has run it, so the first run on a Mac may
  need fixes. It does not use osxcross.

#### macOS quarantine and notarisation

The macOS libraries are ad-hoc signed and **not notarised**. Files that come
from a browser download, a zip artifact from GitHub, or AirDrop carry the
quarantine attribute, and Gatekeeper will refuse to load them ("cannot be
opened because the developer cannot be verified"). After downloading the
natives or a published build, clear it with:

    xattr -dr com.apple.quarantine <folder>

A normal `git clone` and `dotnet build` does not set quarantine. Notarising
(signing with a Developer ID certificate and submitting to Apple) needs an
Apple Developer account (paid); that would be Jon's, and nothing here uses it.

### GitHub Actions

`docs/native-deps-workflow.yml` is a `workflow_dispatch`-only workflow. It is
kept in `docs/` so that it does nothing until a maintainer opts in:

1. Copy it to `.github/workflows/native-deps.yml` in the repository (a
   maintainer with workflow rights does this; it is not in the tree).
2. On GitHub: Actions, "Native libraries (manual)", Run workflow. Tick `linux`
   to also rebuild `linux-x64` in the sniper container.
3. Jobs: `windows-x64` (Ubuntu runner, the Windows script, Wine smoke test),
   `windows-x64-native-smoke` (the same DLLs loaded on a real Windows runner),
   `macos` (matrix: `macos-15` for osx-arm64, `macos-15-intel` for osx-x64,
   each with the smoke test) and optional `linux-x64`.
4. Download the artifacts (`win-x64`, `osx-arm64`, `osx-x64`, `linux-x64`),
   extract them into `Libs/<rid>/` (clear quarantine on a Mac first), and
   commit them with the pin change. Actions and runner images are pinned
   (actions by commit SHA).

### Apt and the .NET SDK inside the container

The sniper image's apt sources list `http://archive.debian.org`. On some
networks that HTTP endpoint returns 500 while HTTPS works; the scripts
rewrite those URLs to `https://` before `apt update`.

The scripts do not `apt install dotnet-sdk-8.0`. Microsoft's current
Debian packages use zstd-compressed `.deb` members, which sniper's dpkg
(Debian 11) cannot unpack. Instead they download the official linux-x64
SDK tarball pinned in `versions.sh` (`DOTNET_SDK_VERSION` and its SHA-512)
and unpack it under `/usr/share/dotnet`.

Build-dependency packages installed with apt (`libwayland-dev` and so on)
are still unpinned; only the sniper image digest and the SDK tarball are.

These scripts were verified on 2026-11-28 under rootless Podman 5.4.2 with
the `podman-docker` shim (`docker --version` reports `podman version 5.4.2`).
No extra flags (`--userns=keep-id`, volume `:Z`) were needed on that host;
file ownership on bind-mounted `build-dir/` stayed with the invoking user.
Real Docker should behave as before: the scripts do not switch on the
container engine.
