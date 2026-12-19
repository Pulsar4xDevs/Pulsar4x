#!/usr/bin/env bash
# Update the packaged DamageSim3D damage engine plugin in Pulsar4X/lib/DamageSim3D and commit it.
#
#   tools/update-damagesim3d.sh                        main of the plugin repository (see "Where from" below)
#   tools/update-damagesim3d.sh <commit|branch|tag>    that revision instead (a commit sha, or a name looked up on origin first)
#   tools/update-damagesim3d.sh --from <path|url>      clone from that Pulsar4X.Damage.DamageSim3D checkout (or URL);
#                                                      only commits in it count, uncommitted edits are not packaged
#   tools/update-damagesim3d.sh -n ...                 package and copy, but do not commit (leave the files for inspection)
#
# Where from: the plugin repository has no public remote yet, so without --from the script uses the checkout beside this one,
# ../Pulsar4x-Damage-DamageSim3D, when it exists.
#
# It clones into a temporary folder, checks out the revision, runs that repository's tools/package.sh (a Release build with the
# SDK that Pulsar4X/global.json asks for; DamageSim3D is pure managed, there are no native libraries), replaces the contents of
# Pulsar4X/lib/DamageSim3D with the resulting dist/Pulsar4X.Damage.DamageSim3D folder (the plugin dll, DamageSim3D.Core.dll,
# README.md and PLUGIN_COMMIT), then git adds that folder and commits it as "Update DamageSim3D to <shortsha>: <subject>". Nothing
# is pushed. It refuses if Pulsar4X has other staged changes, and only the lib/DamageSim3D folder goes into the commit. Needs git,
# the .NET 10 SDK and (for the restore) NuGet access. The "packaged:" time line of PLUGIN_COMMIT is dropped so that the same revision
# gives the same folder.
#
# The build copies lib/DamageSim3D to damage-engines/damagesim3d/ (Pulsar4X/build/DamageSim3D.props); to try a plugin build without
# this, set DamageSim3DPath in the git-ignored Pulsar4X/external.local.props (see Directory.Build.props).
#
# Environment: DOTNET (dotnet executable, default: dotnet)
set -euo pipefail

DOTNET="${DOTNET:-dotnet}"
repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
dest="$repo_root/Pulsar4X/lib/DamageSim3D"
source_arg=""
ref=""
commit_it=1

while [ $# -gt 0 ]; do
    case "$1" in
        --from) [ $# -ge 2 ] || { echo "--from needs a path or URL" >&2; exit 2; }; source_arg="$2"; shift 2 ;;
        -n|--no-commit) commit_it=0; shift ;;
        -h|--help) sed -n '2,25p' "$0" | sed 's/^# \{0,1\}//'; exit 0 ;;
        -*) echo "unknown option $1 (see -h)" >&2; exit 2 ;;
        *) [ -z "$ref" ] || { echo "only one revision may be given" >&2; exit 2; }; ref="$1"; shift ;;
    esac
done

if [ -z "$source_arg" ]; then
    source_arg="$repo_root/../Pulsar4x-Damage-DamageSim3D"
    [ -d "$source_arg" ] || { echo "No plugin checkout at $source_arg: pass --from <path|url>." >&2; exit 2; }
fi
if [ -d "$source_arg" ]; then source_arg="$(cd "$source_arg" && pwd)"; fi

cd "$repo_root"
if [ "$commit_it" = 1 ]; then
    if ! git diff --cached --quiet; then
        echo "Pulsar4X has staged changes. Commit or unstage them first; this script makes a commit of its own." >&2
        exit 1
    fi
fi

work="$(mktemp -d "${TMPDIR:-/tmp}/update-damagesim3d.XXXXXX")"
trap 'rm -rf "$work"' EXIT
# global.json beside the clone, so dotnet build in it picks the SDK Pulsar4X asks for.
cp "$repo_root/Pulsar4X/global.json" "$work/global.json"
src="$work/DamageSim3D"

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

echo "Packaging $short ($subject) ..."
# package.sh runs plain dotnet, so a DOTNET other than the one on PATH goes first on PATH.
(cd "$src" && if [ "$DOTNET" != dotnet ]; then PATH="$(dirname "$(command -v "$DOTNET")"):$PATH"; fi; tools/package.sh)
dist="$src/dist/Pulsar4X.Damage.DamageSim3D"
for f in Pulsar4X.Damage.DamageSim3D.dll DamageSim3D.Core.dll PLUGIN_COMMIT; do
    [ -f "$dist/$f" ] || { echo "The package is missing $f." >&2; exit 1; }
done

mkdir -p "$dest"
find "$dest" -mindepth 1 -delete
cp -a "$dist/." "$dest/"
sed -i '/^packaged:/d' "$dest/PLUGIN_COMMIT"

if [ "$commit_it" = 0 ]; then
    echo "Copied DamageSim3D $short into Pulsar4X/lib/DamageSim3D (not committed)."
    exit 0
fi
git add -A -f -- "$dest"
if git diff --cached --quiet -- "$dest"; then
    echo "Pulsar4X/lib/DamageSim3D already holds DamageSim3D $short. Nothing to commit."
    exit 0
fi
git commit --quiet -m "Update DamageSim3D to $short: $subject" -- "$dest"
echo "Committed: $(git log -1 --oneline)"
