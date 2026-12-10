#!/usr/bin/env bash
# Update the built OrbitalMath library in Pulsar4X/lib/OrbitalMath and commit it.
#
#   tools/update-orbitalmath.sh                        latest main of https://github.com/Pulsar4xDevs/OrbitalMath
#   tools/update-orbitalmath.sh <commit|branch|tag>    that revision instead (a commit sha, or a name looked up on origin first)
#   tools/update-orbitalmath.sh --from <path|url>      clone from your own OrbitalMath checkout (or another URL) instead of GitHub;
#                                                      only commits in it count, uncommitted edits are not built
#   tools/update-orbitalmath.sh -n ...                 build and copy, but do not commit (leave the files for inspection)
#
# It clones (or fetches) into a temporary folder, checks out the revision, builds Pulsar4X.Orbital.csproj in Release with
# the SDK that Pulsar4X/global.json asks for (deterministic, the source files embedded in the .pdb so a debugger shows
# them without a checkout), replaces the contents of Pulsar4X/lib/OrbitalMath with the dll, pdb, xml docs, licence texts
# and an ORBITALMATH_COMMIT file, then `git add`s that folder and commits it as
# "Update OrbitalMath to <shortsha>: <subject>". Nothing is pushed. It refuses if Pulsar4X has other staged changes, and
# only the lib/OrbitalMath folder goes into the commit. Needs git, the .NET 10 SDK and (for the restore) NuGet access.
# Running it again for the same revision changes nothing and makes no commit.
#
# Environment: DOTNET (dotnet executable, default: dotnet)
set -euo pipefail

DEFAULT_URL="https://github.com/Pulsar4xDevs/OrbitalMath"
DOTNET="${DOTNET:-dotnet}"
repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
dest="$repo_root/Pulsar4X/lib/OrbitalMath"
source_arg="$DEFAULT_URL"
ref=""
commit_it=1

while [ $# -gt 0 ]; do
    case "$1" in
        --from) [ $# -ge 2 ] || { echo "--from needs a path or URL" >&2; exit 2; }; source_arg="$2"; shift 2 ;;
        -n|--no-commit) commit_it=0; shift ;;
        -h|--help) sed -n '2,19p' "$0" | sed 's/^# \{0,1\}//'; exit 0 ;;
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

work="$(mktemp -d "${TMPDIR:-/tmp}/update-orbitalmath.XXXXXX")"
trap 'rm -rf "$work"' EXIT
# global.json beside the clone, so `dotnet build` in it picks the SDK Pulsar4X asks for.
cp "$repo_root/Pulsar4X/global.json" "$work/global.json"
src="$work/OrbitalMath"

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

# The URL written into ORBITALMATH_COMMIT: the real remote, not a temporary path.
url="$source_arg"
if [ -d "$source_arg" ]; then url="$(git -C "$source_arg" remote get-url origin 2>/dev/null || echo "$DEFAULT_URL")"; fi
url="${url%.git}"
# SourceLink in the pdb is built from the clone's origin, so name the real repository: the same revision then gives the same
# dll and pdb whether it was cloned from GitHub or from your own checkout.
git -C "$src" remote set-url origin "$url"

echo "Building $short ($subject) in Release ..."
(
    cd "$src"
    "$DOTNET" build Pulsar4X.Orbital/Pulsar4X.Orbital.csproj -c Release -nologo -v:q -clp:ErrorsOnly \
        -p:Deterministic=true -p:ContinuousIntegrationBuild=true \
        -p:DebugType=portable -p:DebugSymbols=true -p:EmbedAllSources=true \
        -p:GenerateDocumentationFile=true -p:NoWarn=CS1591%3BCS1573%3BCS1572%3BCS1587
)
# The output folder is named after the revision's TargetFramework (net8.0 for older revisions, net10.0 for newer ones).
outs=("$src"/Pulsar4X.Orbital/bin/Release/net*)
[ "${#outs[@]}" = 1 ] && [ -d "${outs[0]}" ] || { echo "Expected one bin/Release/net* folder, found: ${outs[*]}" >&2; exit 1; }
out="${outs[0]}"
for f in Pulsar4X.Orbital.dll Pulsar4X.Orbital.pdb Pulsar4X.Orbital.xml; do
    [ -f "$out/$f" ] || { echo "The build did not produce $f." >&2; exit 1; }
done

mkdir -p "$dest"
find "$dest" -mindepth 1 -delete
cp "$out/Pulsar4X.Orbital.dll" "$out/Pulsar4X.Orbital.pdb" "$out/Pulsar4X.Orbital.xml" "$dest/"
cp "$src/LICENSE" "$src/COPYING" "$src/COPYING.LESSER" "$dest/"
mkdir -p "$dest/LICENSES"
cp "$src"/LICENSES/* "$dest/LICENSES/"
{
    echo "repo: $url"
    echo "commit: $sha"
    echo "subject: $subject"
    echo "built: Release, Deterministic, source embedded in the pdb, by tools/update-orbitalmath.sh"
} > "$dest/ORBITALMATH_COMMIT"

if [ "$commit_it" = 0 ]; then
    echo "Copied OrbitalMath $short into Pulsar4X/lib/OrbitalMath (not committed)."
    exit 0
fi
git add -A -f -- "$dest"
if git diff --cached --quiet -- "$dest"; then
    echo "Pulsar4X/lib/OrbitalMath already holds OrbitalMath $short. Nothing to commit."
    exit 0
fi
git commit --quiet -m "Update OrbitalMath to $short: $subject" -- "$dest"
echo "Committed: $(git log -1 --oneline)"
