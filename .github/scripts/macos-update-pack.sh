#!/bin/sh
# Makes the files with which an installed macOS copy updates itself (Velopack, docs/release.md). The version decides
# the package id <id> and the channel <channel>:
#   a prerelease (X.Y.Z-label): Context-<rid> and develop-<rid>
#   a proper release (X.Y.Z):   Context-stable-<rid> and stable-<rid>
# Usage:
#   sh macos-update-pack.sh parts <rid> <version> <publish-dir> <parts-dir>
#     Packs an unsigned bundle of <publish-dir> with vpk, only to get the updater's own files, and keeps those in
#     <parts-dir>: Contents/MacOS/UpdateMac, Contents/Resources/sq.version and the link Contents/MacOS/sq.version.
#   sh macos-update-pack.sh add <rid> <version> <parts-dir> <Context.app>
#     Copies these files into a bundle that is not signed yet. Never calls vpk: this command runs in the signing step.
#   sh macos-update-pack.sh pack <rid> <version> <Context.app> <out-dir>
#     Packs the signed bundle, from a copy without the files above (vpk adds them itself and refuses a bundle that has
#     them), and writes <id>-<version>-<channel>-full.nupkg and releases.<channel>.json to <out-dir>.
# Each architecture has its own package id and channel, so a copy never finds another architecture's build. Releases
# have their own id too: on macOS the updater keeps downloaded packages in one folder per id and installs the highest
# version there without looking at the channel, so with one id a release copy could get a develop build.
# A wrong or missing argument exits 1 before anything is created; a failed step exits non-zero. The arguments are only
# ever passed on as data, never evaluated.
# vpk and ditto are called by absolute path, never by name from PATH: VPK (default ~/.dotnet/tools/vpk, where
# `dotnet tool install --global` puts it) and DITTO (default /usr/bin/ditto). The tests set each one to its stub.
set -eu
# ASCII-only bracket ranges in the SemVer grep, whatever the runner locale.
LC_ALL=C
export LC_ALL

DITTO="${DITTO:-/usr/bin/ditto}"

refuse() {
  echo "macos-update-pack.sh: $1" >&2
  exit 1
}

if [ "$#" -ne 5 ] || [ -z "$1" ] || [ -z "$2" ] || [ -z "$3" ] || [ -z "$4" ] || [ -z "$5" ]; then
  refuse "usage: macos-update-pack.sh parts|add|pack <rid> <version> <from> <to>"
fi

command="$1"
rid="$2"
version="$3"
from="$4"
to="$5"
nl='
'

case "$command" in
  parts | add | pack) ;;
  *) refuse "the command must be parts, add or pack" ;;
esac

case "$rid" in
  osx-arm64 | osx-x64) ;;
  *) refuse "the runtime must be osx-arm64 or osx-x64" ;;
esac

case "$version" in
  *"$nl"*) refuse "the version holds a line break" ;;
esac
semver='^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?$'
if ! printf '%s\n' "$version" | grep -Eq "$semver"; then
  refuse "the version is not SemVer (X.Y.Z or X.Y.Z-label)"
fi

case "$version" in
  *-*)
    id="Context-$rid"
    channel="develop-$rid"
    ;;
  *)
    id="Context-stable-$rid"
    channel="stable-$rid"
    ;;
esac

# vpk pack for this architecture: <bundle> <output folder>. vpk always writes its own portable zip as well (it takes
# --noPortable only without --noInst); parts reads it, pack leaves it behind.
run_vpk() {
  "${VPK:-$HOME/.dotnet/tools/vpk}" pack --skip-updates --packId "$id" --packVersion "$version" --packDir "$1" \
    --mainExe Context.Desktop --packTitle Context --runtime "$rid" --channel "$channel" --delta None --noInst \
    --outputDir "$2"
}

# The updater's files below <folder>/Contents are all there.
has_parts() {
  [ -f "$1/Contents/MacOS/UpdateMac" ] && [ -f "$1/Contents/Resources/sq.version" ] &&
    [ -f "$1/Contents/MacOS/sq.version" ]
}

if [ "$command" = add ]; then
  has_parts "$from" || refuse "no updater files in the parts folder"
  [ -f "$to/Contents/MacOS/Context.Desktop" ] || refuse "no Contents/MacOS/Context.Desktop in the bundle"
  # -R keeps the link, -p the modes.
  cp -pR "$from/Contents/." "$to/Contents/"
  exit 0
fi

if [ "$command" = parts ]; then
  [ ! -e "$to" ] || refuse "the parts folder is already there"
else
  has_parts "$from" || refuse "the bundle has no updater files"
fi

work="$(mktemp -d "${TMPDIR:-/tmp}/macos-update-pack.XXXXXX")"
trap 'rm -rf "$work"' EXIT

if [ "$command" = parts ]; then
  sh "$(dirname "$0")/macos-app.sh" "$from" "$version" "$work/app"
  run_vpk "$work/app/Context.app" "$work/out"
  mkdir "$work/portable"
  "$DITTO" -x -k "$work/out/$id-$channel-Portable.zip" "$work/portable"
  has_parts "$work/portable/Context.app" || refuse "vpk made no updater files"
  mkdir -p "$to/Contents/MacOS" "$to/Contents/Resources"
  cp -pR "$work/portable/Context.app/Contents/MacOS/UpdateMac" "$work/portable/Context.app/Contents/MacOS/sq.version" \
    "$to/Contents/MacOS/"
  cp -pR "$work/portable/Context.app/Contents/Resources/sq.version" "$to/Contents/Resources/"
  exit 0
fi

cp -pR "$from" "$work/Context.app"
rm "$work/Context.app/Contents/MacOS/UpdateMac" "$work/Context.app/Contents/MacOS/sq.version" \
  "$work/Context.app/Contents/Resources/sq.version"
run_vpk "$work/Context.app" "$work/out"
package="$id-$version-$channel-full.nupkg"
feed="releases.$channel.json"
if [ ! -s "$work/out/$package" ] || [ ! -s "$work/out/$feed" ]; then
  refuse "vpk made no package or feed"
fi
mkdir -p "$to"
mv "$work/out/$package" "$work/out/$feed" "$to/"
