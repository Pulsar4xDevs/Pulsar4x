# Updating ImGui and SDL3 natives

Newcomers do not do any of this. `git clone` and `dotnet build` is enough:
ImGui.NET, SDL3-CS and the native libraries are checked in under
`Pulsar4X/Pulsar4X.Client/Libs` (managed DLLs at the top level, natives in
`linux-x64` and `win-x64`). There are no macOS natives.

The Linux natives are rebuilt only when a maintainer deliberately updates
ImGui or SDL3, using the Docker scripts in `Pulsar4X/Dependancies`. They are
not run by a normal build or by CI.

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

   After the client build, `Pulsar4X.Client.Host/bin/Debug/net8.0/` (or the
   matching Configuration) should contain `cimgui.so`, `libSDL3.so`,
   `libSDL3.so.0`, and the image/ttf pair. Play-test the client on Linux if
   natives changed.
5. Commit the pin change and the new binaries together. Rollback is reverting
   that commit.

### Windows

There is **no Windows build script** yet. `Libs/win-x64/` (`cimgui.dll`,
`SDL3.dll`, `SDL3_image.dll`, `SDL3_ttf.dll`) is updated by hand. The
checked-in `SDL3.dll` is release 3.2.20, which does not match the Linux
3.5.0 snapshot or the 3.4.2 wrapper; a future SDL bump should update
Windows at the same time and be tested on Windows. There are no macOS
natives.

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
