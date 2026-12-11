# shellcheck shell=bash disable=SC2034
# Pulsar4X native dependency pins.
# Sourced by Build-Imgui.sh and Build-SDL3.sh. This is the one place to bump
# versions. See Pulsar4X/docs/native-deps.md for the maintainer procedure.
#
# These scripts build inside the Steam Linux Runtime "sniper" SDK container so
# the resulting natives run on older glibc (the checked-in cimgui.so and
# libSDL3.so need GLIBC_2.29). Public NuGet natives need glibc 2.38 and fail
# on Ubuntu 22.04 (2.35) and Debian 12 (2.36). Do not replace this with a
# public runtime package without checking the glibc floor.
#
# Pins below match the checked-in Linux binaries and the checked-in SDL3-CS
# 3.4.2 wrapper where that is possible. The binaries themselves are not
# rebuilt by this change. Known mismatch (flagged, not fixed here):
#   Linux libSDL3.so        = SDL 3.5.0-32cf5fe (dev snapshot, 16 Mar 2026)
#   Linux libSDL3_image.so  = 3.5.0 (unreleased main, 15 Mar 2026)
#   Linux libSDL3_ttf.so    = 3.3.0 (unreleased main, 15 Mar 2026)
#   SDL3-CS.dll             = wrapper 3.4.2.x (commit below; targets SDL 3.4.2)
#   win-x64 and osx-*      = built from the same SDL / image / ttf commits below
#                            (Windows_NativeDeps/Build-Windows.sh,
#                            macOS_NativeDeps/Build-macOS.sh).
# Bumping SDL means rebuilding Linux, Windows and macOS from this one file.

# ---------------------------------------------------------------------------
# Steam Linux Runtime sniper SDK
# Tag 3.0.20261021.266025 is what the "latest" tag resolved to on 2026-11-28.
# (A newer tag, 3.0.20261110.268881, existed and was "beta" that day; not used.)
# The digest is authoritative: a retagged name cannot drift.
# The checked-in natives were built against an unrecorded ":latest" around
# 2026-03-16 (a dated tag from that day is 3.0.20260316.216289).
# ---------------------------------------------------------------------------
SNIPER_IMAGE_NAME="registry.gitlab.steamos.cloud/steamrt/sniper/sdk"
SNIPER_IMAGE_TAG="3.0.20261021.266025"
SNIPER_IMAGE_DIGEST="sha256:bb30053d3cd19d35c76ae69b2790dbaa1430448006f8240cb6d7e723f2d1940e"
SNIPER_IMAGE="${SNIPER_IMAGE_NAME}@${SNIPER_IMAGE_DIGEST}"

# ---------------------------------------------------------------------------
# ImGui (behindcurtain3 fork of ImGui.NET / ImGui.NET-nativebuild)
# Tags already used by the previous script and by the checked-in
# ImGui.NET.dll (1.92.7.1) and cimgui.so / cimgui.dll (Dear ImGui 1.92.7).
# ---------------------------------------------------------------------------
CIMGUI_REPO="https://github.com/behindcurtain3/ImGui.NET-nativebuild.git"
CIMGUI_REF="v1.92.7"
IMGUI_NET_REPO="https://github.com/behindcurtain3/ImGui.NET.git"
IMGUI_NET_REF="v1.92.7"

# ---------------------------------------------------------------------------
# SDL3 natives: edwardgushchin forks of libsdl-org (same SHAs as upstream
# at these commits). SHAs, not branches: "main" is what produced the
# unpinned 3.5.0 snapshot in the tree.
# ---------------------------------------------------------------------------
SDL_REPO="https://github.com/edwardgushchin/SDL.git"
# libSDL3.so revision string is "3.5.0-32cf5fe". Official/fork commit:
SDL_REF="32cf5fe93dc035fa7351a21e60c989e1567eb705"

SDL_IMAGE_REPO="https://github.com/edwardgushchin/SDL_image.git"
# No 3.5.0 tag exists (latest official release tag is release-3.4.8). This
# is the tip of main on 2026-03-15, the window in which the Linux natives
# were built; CMakeLists reports MAJOR.MINOR.MICRO 3.5.0, matching
# libSDL3_image.so.0.5.0. Not independently fingerprint-verified.
SDL_IMAGE_REF="98ed433a6c27345ea4ac2c498ba50879d5f92778"

SDL_TTF_REPO="https://github.com/edwardgushchin/SDL_ttf.git"
# No 3.3.0 tag exists (latest official release tag is release-3.2.2). Tip of
# main on 2026-03-15; CMakeLists reports 3.3.0, matching
# libSDL3_ttf.so.0.3.0. Not independently fingerprint-verified.
SDL_TTF_REF="a49130e3ecc0ad5a4aad12083e9aeab57ac34dbd"

# ---------------------------------------------------------------------------
# SDL3-CS (C# wrapper). Checked-in DLL describes itself as "a C# wrapper
# for SDL 3.4.2.x", version 3.4.2.0. That is NuGet SDL3-CS 3.4.2 (published
# 2026-03-17), repository commit below. There is no v3.4.2 git tag (tags
# start at v3.4.10.1). The SDK in the container is .NET 8 / C# 12, so the
# build script still rewrites TargetFrameworks and LangVersion.
# ---------------------------------------------------------------------------
SDL3_CS_REPO="https://github.com/edwardgushchin/SDL3-CS.git"
SDL3_CS_REF="45c4585e29b8c529154ae7b9c1fe05b2a490b23f"
SDL3_CS_CSPROJ="SDL3-CS/SDL3-CS.csproj"
SDL3_CS_TARGET_FRAMEWORK="net8.0"
SDL3_CS_LANG_VERSION="12"

# ---------------------------------------------------------------------------
# .NET 8 SDK, installed from the official linux-x64 tarball inside the
# container. The Microsoft debian/12 apt packages now use zstd-compressed
# .debs, which sniper's dpkg (Debian 11) cannot unpack. This is also a
# pinned SDK, so the managed DLL build does not float with apt.
# ---------------------------------------------------------------------------
DOTNET_SDK_VERSION="8.0.427"
DOTNET_SDK_TARBALL_URL="https://builds.dotnet.microsoft.com/dotnet/Sdk/${DOTNET_SDK_VERSION}/dotnet-sdk-${DOTNET_SDK_VERSION}-linux-x64.tar.gz"
DOTNET_SDK_TARBALL_SHA512="85725692f465f5024b9b42a159a29d9f73e8c57ad9e8bfe1e7028a505d18031d68931e8aa3f9de44145b08170dde897c8a78e1aa18d4219698b6891af7095d39"

# ---------------------------------------------------------------------------
# Windows cross-build toolchain (Build-Windows.sh): llvm-mingw in a container,
# targeting x86_64-w64-mingw32 with the UCRT runtime. llvm-mingw 20261117
# (clang 23.1.6, Ubuntu 24.04 based). The digest is the multi-arch index
# digest of that tag on 2026-11-28; it is authoritative.
# ---------------------------------------------------------------------------
MINGW_IMAGE_NAME="docker.io/mstorsjo/llvm-mingw"
MINGW_IMAGE_TAG="20261117"
MINGW_IMAGE_DIGEST="sha256:7b8c46ceb9a469e9fd93678d59294bf3a8e518f1fb5f92555eb1f7bf1bf695d7"
MINGW_IMAGE="${MINGW_IMAGE_NAME}@${MINGW_IMAGE_DIGEST}"

# ---------------------------------------------------------------------------
# macOS build (Build-macOS.sh): earliest macOS the natives run on. SDL 3 itself
# requires 10.13 on x86_64 and 11.0 on arm64; 11.0 for both keeps one rule.
# ---------------------------------------------------------------------------
MACOS_DEPLOYMENT_TARGET="11.0"
