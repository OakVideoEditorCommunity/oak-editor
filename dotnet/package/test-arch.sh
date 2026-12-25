#!/usr/bin/env bash
# Verify our own local build without installing it or exposing the .NET SDK.
set -euo pipefail
package=$(realpath "${1:?Arch package}")
media=$(realpath "${2:?test video from Oak.SdkTests/verify.sh}")
cd "$(dirname "$0")"
# Extract on the user data volume. Only expose the disposable directory
# inside the sandbox, even when /home and /tmp are hidden by tmpfs.
cache=${XDG_CACHE_HOME:-}
[[ "$cache" == /* ]] || cache="$HOME/.cache"
cache="$cache/oak"
mkdir -p "$cache"
cache=$(realpath -e "$cache")
work=$(mktemp -d "$cache/oak-package.XXXXXXXX")
trap 'rm -rf -- "$work"' EXIT
root="$work/root"
mkdir -p "$root" "$work/editor/artifacts" "$work/home"
bash ./check-arch.sh "$package"
bsdtar -xf "$package" -C "$root"
app=oak-editor
bin="$root/usr/lib/$app"
test -f "$root/usr/share/icons/hicolor/512x512/apps/oak.png"
if [[ ${OAK_REQUIRE_SPEECH:-0} == 1 ]]; then
    test -x "$bin/libquercus_speech.so"
    test -x "$bin/libwhisper.so.1"
    test -f "$root/usr/share/licenses/oak-editor/whisper.LICENSE"
fi
desktop="$root/usr/share/applications/oak.desktop"
grep -qx "Exec=$app" "$desktop"
grep -qx "Icon=oak" "$desktop"
test ! -e "$root/usr/share/applications/oak-editor-nativeaot.desktop"
test "$(realpath "$root/usr/bin/$app")" = "$bin/oak-editor"
test -z "$(find "$root/usr" -type f \( -iname '*.dll' -o -iname '*.pdb' -o -iname '*.dbg' -o -iname '*.runtimeconfig.json' \) -print -quit)"
test -z "$(find "$root/usr/bin" -mindepth 1 ! -name "$app" -print -quit)"
cp "$media" "$(dirname "$media")/other.mkv" "$(dirname "$media")/tone.mkv" "$work/"
media="$work/$(basename "$media")"
cp ../Oak.Editor/smoke.sh "$work/editor/"
if [[ -x "$bin/oak-opp-reader" ]]; then
    cp ../Oak.Editor/read-plugin.py "$work/editor/"
    export OAK_TEST_OPP=1
else
    unset OAK_TEST_OPP
fi
cp ../test-bus.conf "$work/"
unset LD_LIBRARY_PATH DOTNET_ROOT DOTNET_CLI_HOME NUGET_PACKAGES
unset OAK_TEST_ALTERNATE_LOCALE OAK_CLOSE_STRESS OAK_LAYOUT_CAPTURE OAK_TEST_OFX OAK_TEST_OVERLAY OAK_TEST_OUTPUT
sandbox=/tmp/oak-package
export HOME="$sandbox/home" QUERCUS_LIB="$sandbox/root/usr/lib/$app" TMPDIR="$sandbox"
bwrap --die-with-parent --unshare-net --ro-bind / / --dev-bind /dev /dev \
    --proc /proc --tmpfs /usr/share/dotnet --tmpfs /home --tmpfs /tmp \
    --bind "$work" "$sandbox" --chdir "$sandbox/editor" -- /bin/bash -ec '
        if command -v dotnet; then exit 1; fi
        bash smoke.sh "$1" "$2"
    ' _ "$sandbox/$(basename "$media")" "$sandbox/root/usr/bin/$app"
echo ARCH_PACKAGE_OK
