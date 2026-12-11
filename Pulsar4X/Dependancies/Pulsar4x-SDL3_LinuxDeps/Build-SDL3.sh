#!/bin/bash
# Pulsar4X SDL3 Linux native builder
#
# Builds SDL3, SDL_image, SDL_ttf and the SDL3-CS C# wrapper at the pins in
# Dependancies/versions.sh, and writes:
#   Pulsar4X.Client/Libs/linux-x64/libSDL3.so, libSDL3.so.0
#   Pulsar4X.Client/Libs/linux-x64/libSDL3_image.so, libSDL3_image.so.0
#   Pulsar4X.Client/Libs/linux-x64/libSDL3_ttf.so, libSDL3_ttf.so.0
#   Pulsar4X.Client/Libs/SDL3-CS.dll
#
# Why Docker / Steam Runtime sniper: public NuGet SDL3 natives need glibc
# 2.38 (ppy.SDL3-CS is 2.34) and fail on Ubuntu 22.04 and Debian 12.
# Building in sniper keeps the glibc floor at 2.29 so those distros (and the
# Steam runtime) can load the libraries. A newcomer does not run this script;
# the binaries are checked in. Maintainers run it only when deliberately
# updating SDL. See Pulsar4X/docs/native-deps.md.
#
# Runnable from any directory (paths are resolved from this script's location,
# not from the working directory). Requires Docker.
#
# The .NET 8 SDK in the container cannot build C# 14 / net10, so the script
# rewrites TargetFrameworks and LangVersion on SDL3-CS before compiling.
# Windows and macOS: Windows_NativeDeps/Build-Windows.sh and macOS_NativeDeps/Build-macOS.sh.

set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=../versions.sh
source "$SCRIPT_DIR/../versions.sh"
# shellcheck source=../common.sh
source "$SCRIPT_DIR/../common.sh"

LIBS_DIR="$(cd "$SCRIPT_DIR/../../Pulsar4X.Client/Libs" && pwd)"
NATIVE_OUT="$LIBS_DIR/linux-x64"
MANAGED_OUT="$LIBS_DIR"
BUILD_DIR="$SCRIPT_DIR/build-dir"

echo -e "\e[34m=== Starting SDL3 build in Steam Runtime SDK (${SNIPER_IMAGE_TAG}) ===\e[0m"
echo "    SDL ${SDL_REF}"
echo "    SDL_image ${SDL_IMAGE_REF}"
echo "    SDL_ttf ${SDL_TTF_REF}"
echo "    SDL3-CS ${SDL3_CS_REF}"
echo "    image: ${SNIPER_IMAGE}"

mkdir -p "$BUILD_DIR" "$NATIVE_OUT" "$MANAGED_OUT"

cp -f "$SCRIPT_DIR/../versions.sh" "$SCRIPT_DIR/../common.sh" "$BUILD_DIR/"

# The container body is a file, not a bash -c string, so comments can
# contain apostrophes. It is written into the gitignored build-dir.
cat > "$BUILD_DIR/inner-build.sh" << 'INNER'
#!/bin/bash
set -euo pipefail
set -x
source /work/versions.sh
source /work/common.sh

# archive.debian.org over HTTP can fail (HTTP 500 / intercepting proxies)
# while HTTPS works. Rewrite before apt update. Harmless when HTTP already works.
find /etc/apt -name "*.list" -exec sed -i "s|http://archive.debian.org|https://archive.debian.org|g" {} +
apt update
apt install -y build-essential cmake git pkg-config wget \
  libgl1-mesa-dev libgles2-mesa-dev libegl1-mesa-dev \
  libx11-dev libxi-dev libxrandr-dev libxinerama-dev \
  libxcursor-dev libxext-dev libwayland-dev libxkbcommon-dev \
  libjpeg-dev libpng-dev libwebp-dev libtiff-dev \
  libfreetype6-dev libharfbuzz-dev

# Microsoft apt packages now use zstd-compressed .debs, which the sniper
# dpkg (Debian 11) cannot unpack. Install a pinned official linux-x64
# SDK tarball instead.
install_dotnet_sdk

mkdir -p /output/linux-x64
# Drop a managed DLL left in linux-x64 by an older script, and versioned
# soname copies (libSDL3.so.0.5.0 etc.) that we no longer ship.
rm -f /output/linux-x64/SDL3-CS.dll \
      /output/linux-x64/libSDL3.so.0.* \
      /output/linux-x64/libSDL3_image.so.0.* \
      /output/linux-x64/libSDL3_ttf.so.0.*

echo -e "\e[34m=== Build SDL3 native ===\e[0m"
checkout_pinned /work/SDL "$SDL_REPO" "$SDL_REF"
mkdir /work/SDL/build && cd /work/SDL/build
cmake .. -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=ON
make -j"$(nproc)"
install_linux_so ./libSDL3.so /output/linux-x64 libSDL3.so

export PKG_CONFIG_PATH="/work/SDL/build${PKG_CONFIG_PATH:+:$PKG_CONFIG_PATH}"

echo -e "\e[34m=== Build SDL_image ===\e[0m"
checkout_pinned /work/SDL_image "$SDL_IMAGE_REPO" "$SDL_IMAGE_REF"
mkdir /work/SDL_image/build && cd /work/SDL_image/build
cmake .. -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=ON
make -j"$(nproc)"
install_linux_so ./libSDL3_image.so /output/linux-x64 libSDL3_image.so

echo -e "\e[34m=== Build SDL_ttf ===\e[0m"
checkout_pinned /work/SDL_ttf "$SDL_TTF_REPO" "$SDL_TTF_REF"
mkdir /work/SDL_ttf/build && cd /work/SDL_ttf/build
cmake .. -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=ON
make -j"$(nproc)"
install_linux_so ./libSDL3_ttf.so /output/linux-x64 libSDL3_ttf.so

echo -e "\e[34m=== Build SDL3-CS .dll ===\e[0m"
checkout_pinned /work/SDL3-CS "$SDL3_CS_REPO" "$SDL3_CS_REF"
cd /work
MAIN_CSPROJ="/work/SDL3-CS/${SDL3_CS_CSPROJ}"

sed -i "s/<TargetFrameworks>.*<\/TargetFrameworks>/<TargetFrameworks>${SDL3_CS_TARGET_FRAMEWORK}<\/TargetFrameworks>/" "$MAIN_CSPROJ"
sed -i "s/<LangVersion>.*<\/LangVersion>/<LangVersion>${SDL3_CS_LANG_VERSION}<\/LangVersion>/" "$MAIN_CSPROJ"
echo "=== After patching ==="
grep -E "TargetFrameworks|LangVersion" "$MAIN_CSPROJ"

dotnet build "$MAIN_CSPROJ" -c Release --no-self-contained

DLL="/work/SDL3-CS/$(dirname "$SDL3_CS_CSPROJ")/bin/Release/${SDL3_CS_TARGET_FRAMEWORK}/SDL3-CS.dll"
if [ ! -f "$DLL" ]; then
  echo "SDL3-CS.dll not at $DLL, searching..." >&2
  find /work/SDL3-CS -name "SDL3-CS.dll" | head
  DLL="$(find /work/SDL3-CS -path "*/bin/Release/*${SDL3_CS_TARGET_FRAMEWORK}/SDL3-CS.dll" | head -n 1)"
fi
cp -f --remove-destination "$DLL" /output/SDL3-CS.dll

echo -e "\e[34m=== SDL3 builds finished successfully ===\e[0m"
ls -la /output/SDL3-CS.dll /output/linux-x64/libSDL3.so* /output/linux-x64/libSDL3_image.so* /output/linux-x64/libSDL3_ttf.so*
INNER
chmod +x "$BUILD_DIR/inner-build.sh"

docker pull "$SNIPER_IMAGE"

docker run --rm \
  -v "$BUILD_DIR:/work" \
  -v "$LIBS_DIR:/output" \
  "$SNIPER_IMAGE" /bin/bash /work/inner-build.sh

echo -e "\e[34mSDL3 build complete.\e[0m"
echo "  ${NATIVE_OUT}/libSDL3.so  ${NATIVE_OUT}/libSDL3.so.0"
echo "  ${NATIVE_OUT}/libSDL3_image.so  ${NATIVE_OUT}/libSDL3_image.so.0"
echo "  ${NATIVE_OUT}/libSDL3_ttf.so  ${NATIVE_OUT}/libSDL3_ttf.so.0"
echo "  ${MANAGED_OUT}/SDL3-CS.dll"
echo "  A normal Pulsar4X build copies the natives into the client output folder."

