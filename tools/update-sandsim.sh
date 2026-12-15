#!/usr/bin/env bash
# Update the packaged SandSim damage engine plugin in Pulsar4X/lib/SandSim and commit it.
#
#   tools/update-sandsim.sh                        latest main of https://github.com/AdaSoren/Pulsar4X.Damage.SandSim
#   tools/update-sandsim.sh <commit|branch|tag>    that revision instead (a commit sha, or a name looked up on origin first)
#   tools/update-sandsim.sh --from <path|url>      clone from your own Pulsar4X.Damage.SandSim checkout (or another URL) instead of GitHub;
#                                                  only commits in it count, uncommitted edits are not packaged
#   tools/update-sandsim.sh -n ...                 package and copy, but do not commit (leave the files for inspection)
#
# It clones (or fetches) into a temporary folder, checks out the revision, runs that repository's tools/package.sh (a Release build
# with the SDK that Pulsar4X/global.json asks for, plus the committed prebuilt linux-x64 and win-x64 C cores: no C compiler is
# needed here), replaces the contents of Pulsar4X/lib/SandSim with the resulting dist/Pulsar4X.Damage.SandSim folder (the plugin
# dlls, Data/, runtimes/<rid>/native/, licences, PLUGIN_COMMIT and NATIVE_BUILD_INFO), then git adds that folder and commits it as
# "Update SandSim to <shortsha>: <subject>". Nothing is pushed. It refuses if Pulsar4X has other staged changes, and only the
# lib/SandSim folder goes into the commit. Needs git, the .NET 10 SDK and (for the restore) NuGet access. The "packaged:" time line of
# PLUGIN_COMMIT is dropped so that the same revision gives the same folder (the dlls are not deterministic builds, so running it
# again may still change them).
#
# The build copies lib/SandSim to damage-engines/sandsim/ (Pulsar4X/build/SandSim.props); to try a plugin build without this, set
# SandSimPath in the git-ignored Pulsar4X/external.local.props (see Directory.Build.props).
#
# Environment: DOTNET (dotnet executable, default: dotnet)
set -euo pipefail

DEFAULT_URL="https://github.com/AdaSoren/Pulsar4X.Damage.SandSim"
DOTNET="${DOTNET:-dotnet}"
repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
dest="$repo_root/Pulsar4X/lib/SandSim"
source_arg="$DEFAULT_URL"
ref=""
commit_it=1

while [ $# -gt 0 ]; do
    case "$1" in
        --from) [ $# -ge 2 ] || { echo "--from needs a path or URL" >&2; exit 2; }; source_arg="$2"; shift 2 ;;
        -n|--no-commit) commit_it=0; shift ;;
        -h|--help) sed -n '2,22p' "$0" | sed 's/^# \{0,1\}//'; exit 0 ;;
        -*) echo "unknown option $1 (see -h)" >&2; exit 2 ;;
        *) [ -z "$ref" ] || { echo "only one revision may be given" >&2; exit 2; }; ref="$1"; shift ;;
    esac
done

if [ -d "$source_arg" ]; then source_arg="$(cd "$source_arg" && pwd)"; fi

cd "$repo_root"
if [ "$commit_it" = 1 ]; then
    if ! git diff --cached --quiet; then
        echo "Pulsar4X has staged changes. Commit or unstage them first; this script makes a commit of its own." >&2
        exit 1
    fi
fi

work="$(mktemp -d "${TMPDIR:-/tmp}/update-sandsim.XXXXXX")"
trap 'rm -rf "$work"' EXIT
# global.json beside the clone, so dotnet build in it picks the SDK Pulsar4X asks for.
cp "$repo_root/Pulsar4X/global.json" "$work/global.json"
src="$work/SandSim"

echo "Cloning $source_arg ..."
git clone --quiet --no-checkout "$source_arg" "$src"
if [ -z "$ref" ]; then
    sha="$(git -C "$src" rev-parse --verify --quiet origin/HEAD^{commit} || true)"
    [ -n "$sha" ] || sha="$(git -C "$src" rev-parse --verify --quiet origin/main^{commit} || true)"
else
    sha="$(git -C "$src" rev-parse --verify --quiet "origin/$ref^{commit}" || git -C "$src" rev-parse --verify --quiet "$ref^{commit}" || true)"
fi
[ -n "$sha" ] || { echo "Could not find ${ref:-the default branch} in $source_arg." >&2; exit 1; }
git -C "$src" checkout --quiet --detach "$sha"
short="$(git -C "$src" rev-parse --short=7 "$sha")"
subject="$(git -C "$src" log -1 --format=%s "$sha")"

# The URL named in PLUGIN_COMMIT: the real remote, not a temporary path (package.sh names the GitHub repository itself).
url="$source_arg"
if [ -d "$source_arg" ]; then url="$(git -C "$source_arg" remote get-url origin 2>/dev/null || echo "$DEFAULT_URL")"; fi
url="${url%.git}"
git -C "$src" remote set-url origin "$url"

echo "Packaging $short ($subject) ..."
# package.sh runs plain dotnet, so a DOTNET other than the one on PATH goes first on PATH.
(cd "$src" && if [ "$DOTNET" != dotnet ]; then PATH="$(dirname "$(command -v "$DOTNET")"):$PATH"; fi; tools/package.sh)
dist="$src/dist/Pulsar4X.Damage.SandSim"
for f in Pulsar4X.Damage.SandSim.dll SandSim.Core.dll Data/pulsar-sandsim.json runtimes/linux-x64/native/libsandsim_c.so \
         runtimes/linux-x64/native/libgomp.so.1 runtimes/win-x64/native/sandsim_c.dll PLUGIN_COMMIT; do
    [ -f "$dist/$f" ] || { echo "The package is missing $f." >&2; exit 1; }
done

mkdir -p "$dest"
find "$dest" -mindepth 1 -delete
cp -a "$dist/." "$dest/"
sed -i '/^packaged:/d' "$dest/PLUGIN_COMMIT"

if [ "$commit_it" = 0 ]; then
    echo "Copied SandSim $short into Pulsar4X/lib/SandSim (not committed)."
    exit 0
fi
git add -A -f -- "$dest"
if git diff --cached --quiet -- "$dest"; then
    echo "Pulsar4X/lib/SandSim already holds SandSim $short. Nothing to commit."
    exit 0
fi
git commit --quiet -m "Update SandSim to $short: $subject" -- "$dest"
echo "Committed: $(git log -1 --oneline)"
