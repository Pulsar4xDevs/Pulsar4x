#!/bin/bash
# Pulsar4X macOS native builder. Run it on a Mac or a macOS CI runner.
#
# Builds SDL3, SDL_image, SDL_ttf and cimgui at the pins in
# Dependancies/versions.sh, once per architecture, and writes
#   Pulsar4X.Client/Libs/osx-arm64/   (Apple silicon)
#   Pulsar4X.Client/Libs/osx-x64/     (Intel)
# each with these real files (no symlinks):
#   libSDL3.dylib       libSDL3.0.dylib
#   libSDL3_image.dylib libSDL3_image.0.dylib
#   libSDL3_ttf.dylib   libSDL3_ttf.0.dylib
#   cimgui.dylib
# The managed ImGui.NET.dll and SDL3-CS.dll are platform neutral and come
# from the Linux scripts.
#
# Install names: every library gets the id @rpath/<soname> (libSDL3.0.dylib,
# libSDL3_image.0.dylib, libSDL3_ttf.0.dylib, cimgui.dylib) and an LC_RPATH of
# @loader_path. SDL3_image and SDL3_ttf refer to @rpath/libSDL3.0.dylib, so
# they find SDL3 in their own folder (the executable folder after a build or
# publish) and need no rpath edits afterwards. Both libSDL3.dylib and
# libSDL3.0.dylib carry the id @rpath/libSDL3.0.dylib, so a client that
# loads libSDL3.dylib (the DllImport name) and then SDL3_image shares one SDL.
# The smoke test checks that only one SDL image ends up loaded.
#
# Freetype and harfbuzz (and plutosvg) are built from the SDL_ttf submodules
# and linked statically into libSDL3_ttf. SDL_image uses the system ImageIO
# framework for PNG and JPEG (no third-party image libraries). After the
# build the script fails if any library depends on anything other than
# /usr/lib, /System/Library or @rpath/libSDL3.0.dylib.
#
# Each file is ad-hoc code signed (required on Apple silicon after
# install_name_tool). It is not notarised; see Pulsar4X/docs/native-deps.md
# for the quarantine note.
#
# Usage: Build-macOS.sh [--arch arm64|x64|both] [--skip-smoke]
#   default: --arch both
# Environment: PULSAR_MAC_OUT=<dir> writes osx-arm64/ and osx-x64/ below that
#   directory instead of Pulsar4X.Client/Libs (trial builds, CI artifacts).
# Needs: Xcode command line tools, cmake, git. Runs on the stock macOS bash
# (3.2); ninja is used when installed.
#
# This script was written on Linux and could not be run there. Only
# `bash -n` and shellcheck were run on it. See docs/native-deps.md.

set -euo pipefail

ARCH_ARG="both"
SKIP_SMOKE=0
while [ $# -gt 0 ]; do
  case "$1" in
    --arch) ARCH_ARG="${2:-}"; shift 2 ;;
    --skip-smoke) SKIP_SMOKE=1; shift ;;
    *) echo "unknown argument: $1" >&2; exit 2 ;;
  esac
done
case "$ARCH_ARG" in
  arm64|x64|both) ;;
  *) echo "--arch must be arm64, x64 or both" >&2; exit 2 ;;
esac

if [ "$(uname -s)" != "Darwin" ]; then
  echo "Build-macOS.sh must run on macOS (it needs Xcode clang, otool, codesign)." >&2
  exit 1
fi

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=../versions.sh
source "$SCRIPT_DIR/../versions.sh"
# shellcheck source=../common.sh
source "$SCRIPT_DIR/../common.sh"

LIBS_DIR="$(cd "$SCRIPT_DIR/../../Pulsar4X.Client/Libs" && pwd)"
OUT_BASE="${PULSAR_MAC_OUT:-$LIBS_DIR}"
BUILD_DIR="$SCRIPT_DIR/build-dir"
SMOKE_SRC="$SCRIPT_DIR/../smoke/native-smoke.c"
JOBS="$(sysctl -n hw.ncpu)"

GENERATOR_ARGS=()
if command -v ninja >/dev/null 2>&1; then
  GENERATOR_ARGS=(-G Ninja)
fi

mkdir -p "$BUILD_DIR" "$OUT_BASE"

# Fetch the sources once (shared by both architectures).
SRC="$BUILD_DIR/src"
mkdir -p "$SRC"
echo "=== Fetching pinned sources ==="
checkout_pinned "$SRC/SDL" "$SDL_REPO" "$SDL_REF"
checkout_pinned "$SRC/SDL_image" "$SDL_IMAGE_REPO" "$SDL_IMAGE_REF"
checkout_pinned "$SRC/SDL_ttf" "$SDL_TTF_REPO" "$SDL_TTF_REF"
checkout_submodules "$SRC/SDL_ttf" \
  external/freetype external/harfbuzz external/plutosvg external/plutovg
checkout_pinned "$SRC/ImGui.NET-nativebuild" "$CIMGUI_REPO" "$CIMGUI_REF"
git -C "$SRC/ImGui.NET-nativebuild" submodule update --init --recursive

# Fail when a library depends on anything but system libraries, SDL3 via
# @rpath, or itself. $1 = file.
check_mac_deps() {
  local f="$1" own dep bad=0
  own="$(otool -D "$f" | tail -n 1)"
  while IFS= read -r dep; do
    case "$dep" in
      /usr/lib/*|/System/Library/*|@rpath/libSDL3.0.dylib) ;;
      *)
        if [ "$dep" != "$own" ]; then
          echo "UNEXPECTED DEPENDENCY in $(basename "$f"): $dep" >&2
          bad=1
        fi
        ;;
    esac
  done < <(otool -L "$f" | tail -n +2 | awk '{print $1}')
  return "$bad"
}

# Give $1 the id @rpath/<id>, make its SDL3 reference @rpath/libSDL3.0.dylib
# and add the @loader_path rpath.
fix_install_names() {
  local f="$1" id="$2" dep
  install_name_tool -id "@rpath/$id" "$f"
  while IFS= read -r dep; do
    case "$dep" in
      *libSDL3.0.dylib|*libSDL3.dylib)
        if [ "$dep" != "@rpath/libSDL3.0.dylib" ] && [ "$id" != "libSDL3.0.dylib" ]; then
          install_name_tool -change "$dep" "@rpath/libSDL3.0.dylib" "$f"
        fi
        ;;
    esac
  done < <(otool -L "$f" | tail -n +2 | awk '{print $1}')
  # Remove build-tree rpaths (SKIP_RPATH should leave none) so only
  # @loader_path remains.
  local rp
  while IFS= read -r rp; do
    if [ "$rp" != "@loader_path" ]; then
      install_name_tool -delete_rpath "$rp" "$f"
    fi
  done < <(otool -l "$f" | awk '/cmd LC_RPATH/ {r=1} r && $1=="path" {print $2; r=0}')
  if ! otool -l "$f" | grep -A2 LC_RPATH | grep -q '@loader_path'; then
    install_name_tool -add_rpath "@loader_path" "$f"
  fi
}

build_arch() {
  local rid="$1" cmake_arch="$2"
  local work="$BUILD_DIR/$rid"
  local prefix="$work/prefix"
  local out="$OUT_BASE/$rid"
  local common=(
    -DCMAKE_BUILD_TYPE=Release
    -DCMAKE_OSX_ARCHITECTURES="$cmake_arch"
    -DCMAKE_OSX_DEPLOYMENT_TARGET="$MACOS_DEPLOYMENT_TARGET"
    -DCMAKE_PREFIX_PATH="$prefix"
    -DCMAKE_INSTALL_PREFIX="$prefix"
    -DBUILD_SHARED_LIBS=ON
    -DCMAKE_SKIP_RPATH=ON
  )
  echo -e "\033[34m=== macOS $rid ($cmake_arch, deployment target $MACOS_DEPLOYMENT_TARGET) ===\033[0m"
  rm -rf "$work"
  mkdir -p "$prefix" "$work/stage"

  echo "--- SDL3"
  cmake -S "$SRC/SDL" -B "$work/SDL" ${GENERATOR_ARGS[@]+"${GENERATOR_ARGS[@]}"} "${common[@]}" \
    -DSDL_TESTS=OFF -DSDL_EXAMPLES=OFF -DSDL_INSTALL_TESTS=OFF
  cmake --build "$work/SDL" --parallel "$JOBS"
  cmake --install "$work/SDL"

  echo "--- SDL3_image (ImageIO, nothing vendored)"
  cmake -S "$SRC/SDL_image" -B "$work/SDL_image" ${GENERATOR_ARGS[@]+"${GENERATOR_ARGS[@]}"} "${common[@]}" \
    -DSDLIMAGE_VENDORED=OFF -DSDLIMAGE_SAMPLES=OFF -DSDLIMAGE_TESTS=OFF \
    -DSDLIMAGE_AVIF=OFF -DSDLIMAGE_JXL=OFF -DSDLIMAGE_TIF=OFF -DSDLIMAGE_WEBP=OFF \
    -DSDLIMAGE_PNG_LIBPNG=OFF -DSDLIMAGE_PNG_SAVE=OFF -DSDLIMAGE_JPG_SAVE=OFF
  cmake --build "$work/SDL_image" --parallel "$JOBS"

  echo "--- SDL3_ttf (freetype, harfbuzz, plutosvg vendored, static)"
  cmake -S "$SRC/SDL_ttf" -B "$work/SDL_ttf" ${GENERATOR_ARGS[@]+"${GENERATOR_ARGS[@]}"} "${common[@]}" \
    -DSDLTTF_VENDORED=ON -DSDLTTF_HARFBUZZ=ON -DSDLTTF_PLUTOSVG=ON -DSDLTTF_SAMPLES=OFF
  cmake --build "$work/SDL_ttf" --parallel "$JOBS"

  echo "--- cimgui"
  cmake -S "$SRC/ImGui.NET-nativebuild/cimgui" -B "$work/cimgui" ${GENERATOR_ARGS[@]+"${GENERATOR_ARGS[@]}"} "${common[@]}"
  cmake --build "$work/cimgui" --parallel "$JOBS"

  echo "--- Collect (real files, not symlinks), fix install names, sign"
  local stage="$work/stage"
  # cp -L follows the symlinks CMake leaves (libSDL3.dylib -> libSDL3.0.dylib -> ...).
  find "$work/SDL" "$work/SDL_image" "$work/SDL_ttf" "$work/cimgui" -maxdepth 1 -name '*.dylib' | sort
  cp -fL "$work/SDL/libSDL3.0.dylib" "$stage/libSDL3.0.dylib"
  cp -fL "$work/SDL_image/libSDL3_image.0.dylib" "$stage/libSDL3_image.0.dylib"
  cp -fL "$work/SDL_ttf/libSDL3_ttf.0.dylib" "$stage/libSDL3_ttf.0.dylib"
  cp -fL "$work/cimgui/cimgui.dylib" "$stage/cimgui.dylib"
  strip -x "$stage"/*.dylib

  fix_install_names "$stage/libSDL3.0.dylib" libSDL3.0.dylib
  fix_install_names "$stage/libSDL3_image.0.dylib" libSDL3_image.0.dylib
  fix_install_names "$stage/libSDL3_ttf.0.dylib" libSDL3_ttf.0.dylib
  fix_install_names "$stage/cimgui.dylib" cimgui.dylib

  # The DllImport names are separate real files with the same ids.
  cp -f "$stage/libSDL3.0.dylib" "$stage/libSDL3.dylib"
  cp -f "$stage/libSDL3_image.0.dylib" "$stage/libSDL3_image.dylib"
  cp -f "$stage/libSDL3_ttf.0.dylib" "$stage/libSDL3_ttf.dylib"

  local f
  for f in "$stage"/*.dylib; do
    codesign --force --sign - "$f"
  done

  echo "--- Verify architecture, deployment target, install names, dependencies"
  for f in "$stage"/*.dylib; do
    echo "== $(basename "$f")"
    echo "   archs: $(lipo -archs "$f")"
    if [ "$(lipo -archs "$f")" != "$cmake_arch" ]; then
      echo "wrong architecture in $f" >&2
      exit 1
    fi
    echo "   id: $(otool -D "$f" | tail -n 1)"
    otool -L "$f" | tail -n +2 | sed 's/^/   dep: /'
    otool -l "$f" | grep -A2 LC_RPATH | grep path | sed 's/^/   rpath: /'
    vtool -show-build "$f" 2>/dev/null | grep -E 'platform|minos' | sed 's/^/   /' || true
    check_mac_deps "$f"
  done

  mkdir -p "$out"
  rm -f "$out"/*.dylib
  cp -f "$stage"/*.dylib "$out/"
  echo "Wrote $out:"
  ls -la "$out"
}

smoke_arch() {
  local rid="$1" cmake_arch="$2" out="$OUT_BASE/$1"
  local exe="$BUILD_DIR/$rid/native-smoke"
  clang -O1 -arch "$cmake_arch" -mmacosx-version-min="$MACOS_DEPLOYMENT_TARGET" \
    -o "$exe" "$SMOKE_SRC"
  echo "--- Smoke test $rid"
  if [ "$cmake_arch" = "$(uname -m)" ]; then
    "$exe" "$out" osx
  elif [ "$cmake_arch" = "x86_64" ] && arch -x86_64 /usr/bin/true 2>/dev/null; then
    arch -x86_64 "$exe" "$out" osx
  else
    echo "Cannot run $cmake_arch binaries on this machine; smoke test skipped for $rid."
  fi
}

if [ "$ARCH_ARG" = "arm64" ] || [ "$ARCH_ARG" = "both" ]; then
  build_arch osx-arm64 arm64
  if [ "$SKIP_SMOKE" -eq 0 ]; then smoke_arch osx-arm64 arm64; fi
fi
if [ "$ARCH_ARG" = "x64" ] || [ "$ARCH_ARG" = "both" ]; then
  build_arch osx-x64 x86_64
  if [ "$SKIP_SMOKE" -eq 0 ]; then smoke_arch osx-x64 x86_64; fi
fi

echo -e "\033[34mmacOS build complete.\033[0m"
