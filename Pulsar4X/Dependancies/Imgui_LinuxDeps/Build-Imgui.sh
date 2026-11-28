#!/bin/bash
# Pulsar4X ImGui Linux native builder
#
# Builds cimgui (native) from behindcurtain3/ImGui.NET-nativebuild and
# ImGui.NET (C# wrapper) from behindcurtain3/ImGui.NET, at the pins in
# Dependancies/versions.sh, and writes:
#   Pulsar4X.Client/Libs/linux-x64/cimgui.so
#   Pulsar4X.Client/Libs/ImGui.NET.dll
#
# Why Docker / Steam Runtime sniper: public NuGet cimgui natives need glibc
# 2.38 and fail on Ubuntu 22.04 and Debian 12. Building in sniper keeps the
# glibc floor at 2.29 so those distros (and the Steam runtime) can load the
# library. A newcomer does not run this script; the binaries are checked in.
# Maintainers run it only when deliberately updating ImGui. See
# Pulsar4X/docs/native-deps.md.
#
# Runnable from any directory. Requires Docker.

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

echo -e "\e[34m=== Starting ImGui build in Steam Runtime SDK (${SNIPER_IMAGE_TAG}) ===\e[0m"
echo "    cimgui/ImGui.NET pin: ${CIMGUI_REF} / ${IMGUI_NET_REF}"
echo "    image: ${SNIPER_IMAGE}"

mkdir -p "$BUILD_DIR" "$NATIVE_OUT" "$MANAGED_OUT"

# Copy pins and helpers into the build dir so the container can source them.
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
  libfreetype6-dev libharfbuzz-dev

# Microsoft apt packages now use zstd-compressed .debs, which the sniper
# dpkg (Debian 11) cannot unpack. Install a pinned official linux-x64
# SDK tarball instead.
install_dotnet_sdk

cd /work

echo -e "\e[34m=== Build cimgui native from ImGui.NET-nativebuild ===\e[0m"
checkout_pinned /work/ImGui.NET-nativebuild "$CIMGUI_REPO" "$CIMGUI_REF"
git -C /work/ImGui.NET-nativebuild submodule update --init --recursive

cd /work/ImGui.NET-nativebuild/cimgui
mkdir -p build && cd build
cmake .. -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=ON \
         -DIMGUI_IMPL_SDL=ON -DIMGUI_IMPL_OPENGL3=ON
make -j"$(nproc)"

echo "cimgui build outputs:"
ls -la .
mkdir -p /output/linux-x64
# SONAME is cimgui.so, which is also the DllImport name used by ImGui.NET.
# Do not leave a managed DLL in linux-x64 from an older script run.
rm -f /output/linux-x64/ImGui.NET.dll /output/linux-x64/cimgui.so*
install_linux_so ./cimgui.so /output/linux-x64 cimgui.so

echo -e "\e[34m=== Build ImGui.NET .dll ===\e[0m"
checkout_pinned /work/ImGui.NET "$IMGUI_NET_REPO" "$IMGUI_NET_REF"
cd /work/ImGui.NET
dotnet build src/ImGui.NET/ImGui.NET.csproj -c Release --no-self-contained \
  --nologo -v minimal --property:WarningLevel=0

# The fork targets net8.0 (among others); pick the net8.0 output.
DLL="$(find /work/ImGui.NET -path "*/bin/Release/*net8.0/ImGui.NET.dll" | head -n 1)"
if [ -z "$DLL" ]; then
  echo "ImGui.NET.dll not found under bin/Release" >&2
  find /work/ImGui.NET/bin -type f | head
  exit 1
fi
echo "ImGui.NET.dll from $DLL"
cp -f --remove-destination "$DLL" /output/ImGui.NET.dll

echo -e "\e[34m=== ImGui builds finished successfully ===\e[0m"
ls -la /output/ImGui.NET.dll /output/linux-x64/cimgui.so
INNER
chmod +x "$BUILD_DIR/inner-build.sh"

docker pull "$SNIPER_IMAGE"

docker run --rm \
  -v "$BUILD_DIR:/work" \
  -v "$LIBS_DIR:/output" \
  "$SNIPER_IMAGE" /bin/bash /work/inner-build.sh

echo -e "\e[34mImGui build complete.\e[0m"
echo "  ${NATIVE_OUT}/cimgui.so"
echo "  ${MANAGED_OUT}/ImGui.NET.dll"
echo "  A normal Pulsar4X build copies the native into the client output folder."

