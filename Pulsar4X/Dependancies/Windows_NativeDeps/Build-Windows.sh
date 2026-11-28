#!/bin/bash
# Pulsar4X Windows (win-x64) native builder, run on Linux.
#
# Cross-compiles SDL3, SDL_image, SDL_ttf and cimgui for x86_64 Windows with
# llvm-mingw inside a container (podman or docker; the command is "docker"
# either way) at the pins in Dependancies/versions.sh, and writes
#   Pulsar4X.Client/Libs/win-x64/SDL3.dll
#   Pulsar4X.Client/Libs/win-x64/SDL3_image.dll
#   Pulsar4X.Client/Libs/win-x64/SDL3_ttf.dll
#   Pulsar4X.Client/Libs/win-x64/cimgui.dll
# (same names and layout as before). The managed ImGui.NET.dll and
# SDL3-CS.dll are platform neutral and come from the Linux scripts.
#
# The toolchain is pinned by image digest (MINGW_IMAGE). The DLLs use the
# Windows UCRT (Windows 10 and later) and link llvm-mingw's C++ runtime
# statically; freetype and harfbuzz (and plutosvg) are built from the SDL_ttf
# submodules and linked statically into SDL3_ttf.dll. The script fails if any
# DLL imports something other than Windows system DLLs or SDL3.dll.
#
# Then it builds Dependancies/smoke/native-smoke.c for Windows and, unless
# --skip-wine is given, loads all four DLLs under Wine (apt-installed in a
# second container run) and prints SDL_GetVersion / SDL_GetRevision /
# IMG_Version / TTF_Version / igGetVersion.
#
# Usage: Build-Windows.sh [--skip-wine]
# Environment: PULSAR_WIN_OUT=<dir> writes the DLLs there instead of
#   Libs/win-x64 (used for trial builds and CI artifacts).
#
# Runnable from any directory. Maintainers only; see docs/native-deps.md.

set -euo pipefail

SKIP_WINE=0
for arg in "$@"; do
  case "$arg" in
    --skip-wine) SKIP_WINE=1 ;;
    *) echo "unknown argument: $arg" >&2; exit 2 ;;
  esac
done

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=../versions.sh
source "$SCRIPT_DIR/../versions.sh"
# shellcheck source=../common.sh
source "$SCRIPT_DIR/../common.sh"

LIBS_DIR="$(cd "$SCRIPT_DIR/../../Pulsar4X.Client/Libs" && pwd)"
NATIVE_OUT="${PULSAR_WIN_OUT:-$LIBS_DIR/win-x64}"
BUILD_DIR="$SCRIPT_DIR/build-dir"

echo -e "\e[34m=== Windows (win-x64) native build, llvm-mingw ${MINGW_IMAGE_TAG} ===\e[0m"
echo "    SDL ${SDL_REF}"
echo "    SDL_image ${SDL_IMAGE_REF}"
echo "    SDL_ttf ${SDL_TTF_REF}"
echo "    cimgui ${CIMGUI_REF}"
echo "    image: ${MINGW_IMAGE}"
echo "    output: ${NATIVE_OUT}"

mkdir -p "$BUILD_DIR" "$NATIVE_OUT"
NATIVE_OUT="$(cd "$NATIVE_OUT" && pwd)"
cp -f "$SCRIPT_DIR/../versions.sh" "$SCRIPT_DIR/../common.sh" "$BUILD_DIR/"
cp -f "$SCRIPT_DIR/../smoke/native-smoke.c" "$BUILD_DIR/"

# Container body as a file (not bash -c) so comments may contain apostrophes.
cat > "$BUILD_DIR/inner-build.sh" << 'INNER'
#!/bin/bash
set -euo pipefail

source /work/versions.sh
source /work/common.sh

CC=x86_64-w64-mingw32-clang
CXX=x86_64-w64-mingw32-clang++
PREFIX=/work/win-prefix
STAGE=/work/win-stage
rm -rf "$PREFIX" "$STAGE"
mkdir -p "$PREFIX" "$STAGE"

# Common CMake arguments for the cross-build. Release, no sample programs.
CMAKE_COMMON=(
  -G Ninja
  -DCMAKE_BUILD_TYPE=Release
  -DCMAKE_SYSTEM_NAME=Windows
  -DCMAKE_SYSTEM_PROCESSOR=AMD64
  -DCMAKE_C_COMPILER="$CC"
  -DCMAKE_CXX_COMPILER="$CXX"
  -DCMAKE_RC_COMPILER=x86_64-w64-mingw32-windres
  -DCMAKE_PREFIX_PATH="$PREFIX"
  -DCMAKE_INSTALL_PREFIX="$PREFIX"
  -DBUILD_SHARED_LIBS=ON
  # No link-time timestamp in the PE headers, so a rebuild is byte-identical.
  -DCMAKE_SHARED_LINKER_FLAGS="-Wl,--no-insert-timestamp"
)

echo "=== SDL3 ==="
checkout_pinned /work/SDL "$SDL_REPO" "$SDL_REF"
cmake -S /work/SDL -B /work/SDL/build-win "${CMAKE_COMMON[@]}" \
  -DSDL_TESTS=OFF -DSDL_EXAMPLES=OFF -DSDL_INSTALL_TESTS=OFF
cmake --build /work/SDL/build-win
cmake --install /work/SDL/build-win

echo "=== SDL3_image ==="
# Not vendored: PNG, JPEG, BMP and the other simple formats use the built-in
# stb_image and loaders, which is all the client uses (it loads .png and .bmp).
# AVIF, JXL, TIFF and WebP (and libpng save) are left out, matching the
# small Linux and previous Windows builds.
checkout_pinned /work/SDL_image "$SDL_IMAGE_REPO" "$SDL_IMAGE_REF"
cmake -S /work/SDL_image -B /work/SDL_image/build-win "${CMAKE_COMMON[@]}" \
  -DSDLIMAGE_VENDORED=OFF -DSDLIMAGE_SAMPLES=OFF -DSDLIMAGE_TESTS=OFF \
  -DSDLIMAGE_AVIF=OFF -DSDLIMAGE_JXL=OFF -DSDLIMAGE_TIF=OFF -DSDLIMAGE_WEBP=OFF \
  -DSDLIMAGE_PNG_LIBPNG=OFF -DSDLIMAGE_PNG_SAVE=OFF -DSDLIMAGE_JPG_SAVE=OFF \
  -DSDLIMAGE_BACKEND_STB=ON -DSDLIMAGE_BACKEND_WIC=OFF
cmake --build /work/SDL_image/build-win

echo "=== SDL3_ttf (freetype, harfbuzz, plutosvg vendored, static) ==="
checkout_pinned /work/SDL_ttf "$SDL_TTF_REPO" "$SDL_TTF_REF"
checkout_submodules /work/SDL_ttf \
  external/freetype external/harfbuzz external/plutosvg external/plutovg
cmake -S /work/SDL_ttf -B /work/SDL_ttf/build-win "${CMAKE_COMMON[@]}" \
  -DSDLTTF_VENDORED=ON -DSDLTTF_HARFBUZZ=ON -DSDLTTF_PLUTOSVG=ON \
  -DSDLTTF_SAMPLES=OFF
cmake --build /work/SDL_ttf/build-win

echo "=== cimgui (Dear ImGui core, as for Linux) ==="
checkout_pinned /work/ImGui.NET-nativebuild "$CIMGUI_REPO" "$CIMGUI_REF"
git -C /work/ImGui.NET-nativebuild submodule update --init --recursive
# -static: llvm-mingw's libc++ and libunwind go into cimgui.dll instead of
# libc++.dll / libunwind.dll next to it.
cmake -S /work/ImGui.NET-nativebuild/cimgui -B /work/cimgui-build-win \
  "${CMAKE_COMMON[@]}" -DCMAKE_SHARED_LINKER_FLAGS="-static -Wl,--no-insert-timestamp"
cmake --build /work/cimgui-build-win

echo "=== Collect and strip ==="
find /work/SDL/build-win /work/SDL_image/build-win /work/SDL_ttf/build-win /work/cimgui-build-win \
  -maxdepth 2 -name '*.dll' | sort
cp -f /work/SDL/build-win/SDL3.dll "$STAGE/SDL3.dll"
cp -f /work/SDL_image/build-win/SDL3_image.dll "$STAGE/SDL3_image.dll"
cp -f /work/SDL_ttf/build-win/SDL3_ttf.dll "$STAGE/SDL3_ttf.dll"
cp -f /work/cimgui-build-win/cimgui.dll "$STAGE/cimgui.dll"
llvm-strip --strip-unneeded "$STAGE"/*.dll

echo "=== Dependency check (system DLLs plus SDL3.dll only) ==="
SYSTEM_DLL_RE='^(kernel32|user32|gdi32|advapi32|shell32|ole32|oleaut32|imm32|setupapi|winmm|version|rpcrt4|usp10|shlwapi|cfgmgr32|hid|combase|ucrtbase|msvcrt|ntdll|ws2_32|bcrypt|dwmapi|comdlg32|comctl32|uxtheme|api-ms-win-[a-z0-9-]+)\.dll$'
SIBLING_DLL_RE='^sdl3\.dll$'
bad=0
for dll in "$STAGE"/*.dll; do
  echo "--- $(basename "$dll")"
  llvm-objdump -p "$dll" | grep -E "DLL Name:|Machine|Magic" | sort -u || true
  imports="$(llvm-objdump -p "$dll" | sed -n 's/^[[:space:]]*DLL Name: //p' | sort -u)"
  for imp in $imports; do
    lc="$(echo "$imp" | tr 'A-Z' 'a-z')"
    if echo "$lc" | grep -Eq "$SYSTEM_DLL_RE"; then continue; fi
    if echo "$lc" | grep -Eq "$SIBLING_DLL_RE" && [ "$(basename "$dll")" != "SDL3.dll" ]; then continue; fi
    echo "UNEXPECTED IMPORT in $(basename "$dll"): $imp" >&2
    bad=1
  done
done
if [ "$bad" -ne 0 ]; then
  echo "Dependency check failed: DLL imports something that is not a system DLL or SDL3.dll" >&2
  exit 1
fi

echo "=== Build the smoke test (static, so it needs nothing either) ==="
$CC -O1 -static -o "$STAGE/native-smoke.exe" /work/native-smoke.c

cp -f "$STAGE"/SDL3.dll "$STAGE"/SDL3_image.dll "$STAGE"/SDL3_ttf.dll "$STAGE"/cimgui.dll /output/
mkdir -p /work/smoke-out
cp -f "$STAGE/native-smoke.exe" /work/smoke-out/
chown_to_host /output /work
echo "=== Windows builds finished successfully ==="
ls -la /output
INNER
chmod +x "$BUILD_DIR/inner-build.sh"

docker pull "$MINGW_IMAGE"

# shellcheck disable=SC2046  # container_owner_args prints separate words on purpose
docker run --rm \
  $(container_owner_args) \
  -v "$BUILD_DIR:/work" \
  -v "$NATIVE_OUT:/output" \
  "$MINGW_IMAGE" /bin/bash /work/inner-build.sh

if [ "$SKIP_WINE" -eq 1 ]; then
  echo "Wine smoke test skipped (--skip-wine)."
else
  echo -e "\e[34m=== Wine load smoke test ===\e[0m"
  cat > "$BUILD_DIR/inner-wine.sh" << 'INNER'
#!/bin/bash
set -euo pipefail
export DEBIAN_FRONTEND=noninteractive
apt-get update -qq
apt-get install -y -qq --no-install-recommends wine64 >/dev/null
WINE=/usr/lib/wine/wine64
export WINEPREFIX=/tmp/wineprefix WINEDEBUG=-all WINEARCH=win64
mkdir -p /tmp/smoke
cp -f /output/SDL3.dll /output/SDL3_image.dll /output/SDL3_ttf.dll /output/cimgui.dll /tmp/smoke/
cp -f /work/smoke-out/native-smoke.exe /tmp/smoke/
cd /tmp/smoke
# Dependent DLLs (SDL3.dll for image and ttf) must be found next to the DLL.
"$WINE" ./native-smoke.exe 'Z:\tmp\smoke' win 2>&1 | sed 's/\r$//'
test "${PIPESTATUS[0]}" -eq 0
INNER
  chmod +x "$BUILD_DIR/inner-wine.sh"
  docker run --rm \
    -v "$BUILD_DIR:/work" \
    -v "$NATIVE_OUT:/output:ro" \
    "$MINGW_IMAGE" /bin/bash /work/inner-wine.sh
fi

echo -e "\e[34mWindows build complete.\e[0m"
echo "  ${NATIVE_OUT}/SDL3.dll  SDL3_image.dll  SDL3_ttf.dll  cimgui.dll"
