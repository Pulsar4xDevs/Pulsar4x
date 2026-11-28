# shellcheck shell=bash
# Shared helpers for the Linux native-deps Docker scripts.
# Sourced after versions.sh. Not executed on its own.

# Clone $2 at exact tag or commit $3 into directory $1 (replaced if present).
checkout_pinned() {
  local dest="$1" url="$2" ref="$3"
  rm -rf "$dest"
  mkdir -p "$dest"
  git -C "$dest" init -q
  git -C "$dest" remote add origin "$url"
  # GitHub serves a tagged or SHA ref with a shallow fetch.
  git -C "$dest" fetch --depth 1 origin "$ref"
  git -C "$dest" checkout --detach --quiet FETCH_HEAD
}

# Copy a built .so as real files (not symlinks). SDL3-CS DllImports "SDL3",
# "SDL3_image" and "SDL3_ttf", which the .NET host on Linux loads as
# libSDL3.so / libSDL3_image.so / libSDL3_ttf.so. The image and ttf libraries
# also have NEEDED libSDL3.so.0 (and their own SONAME *.so.0), so that soname
# must exist next to them. The versioned name (libSDL3.so.0.5.0 etc.) is not
# required. Symlinks are not used: git checkouts on Windows often flatten or
# break them, and these files live in a folder Windows contributors also clone.
#
# $1 = a built file (the real library, or a symlink to it)
# $2 = destination directory (Libs/linux-x64)
# $3 = DllImport name, e.g. libSDL3.so
install_linux_so() {
  local built="$1" dest_dir="$2" dllimport_name="$3"
  local real soname
  real="$(readlink -f "$built")"
  soname="$(readelf -d "$real" | sed -n 's/.*Library soname: \[\(.*\)\].*/\1/p')"
  mkdir -p "$dest_dir"
  # Drop leftover versioned copies from older script runs (libFoo.so.0.X.Y).
  rm -f "$dest_dir/${dllimport_name}".0.*
  cp -f --remove-destination "$real" "$dest_dir/$dllimport_name"
  if [ -n "$soname" ] && [ "$soname" != "$dllimport_name" ]; then
    cp -f --remove-destination "$real" "$dest_dir/$soname"
  fi
}

# Install the pinned .NET SDK tarball into /usr/share/dotnet and put it on PATH.
# Used inside the sniper container (the host SDK is not visible there).
install_dotnet_sdk() {
  local dest="/usr/share/dotnet"
  local tarball="/tmp/dotnet-sdk-${DOTNET_SDK_VERSION}-linux-x64.tar.gz"
  mkdir -p "$dest"
  wget -O "$tarball" "$DOTNET_SDK_TARBALL_URL"
  echo "${DOTNET_SDK_TARBALL_SHA512}  ${tarball}" | sha512sum -c -
  tar -C "$dest" -xzf "$tarball"
  rm -f "$tarball"
  export DOTNET_ROOT="$dest"
  export PATH="$dest:$PATH"
  dotnet --list-sdks
}

# True when the "docker" command is really Podman (podman-docker shim), whose
# `docker --version` prints "podman version X". Rootless Podman maps the
# container root user to the invoking user, so files written into bind mounts
# already belong to the host user. Real Docker leaves them owned by root.
container_engine_is_podman() {
  docker --version 2>&1 | grep -qi podman
}

# Arguments for `docker run` so that files created in bind mounts end up owned
# by the host user. Prints nothing under Podman (see above). Prints
# "-e HOST_UID=.. -e HOST_GID=.." under real Docker; the container script then
# runs `chown_to_host <paths>` before exiting.
container_owner_args() {
  if ! container_engine_is_podman; then
    echo "-e HOST_UID=$(id -u) -e HOST_GID=$(id -g)"
  fi
}

# Inside the container: give files to the host user when HOST_UID is set.
chown_to_host() {
  if [ -n "${HOST_UID:-}" ]; then
    chown -R "${HOST_UID}:${HOST_GID:-$HOST_UID}" "$@"
  fi
}

# Clone only the listed submodules of the repo in $1 at their pinned commits.
# $1 = repo checkout, remaining args = submodule paths.
checkout_submodules() {
  local repo="$1"; shift
  git -C "$repo" submodule update --init --depth 1 -- "$@"
}
