#!/usr/bin/env bash
set -euo pipefail
base=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
root=$(realpath "$base/../../..")
if (( $# < 1 || $# > 3 )); then
    printf 'usage: %s REV [SOURCE_TREE] [WORK_DIR]\n' "$0" >&2
    exit 2
fi
rev=$1
src=$(realpath "${2:-$root}")
work=$(realpath "${3:-$PWD}")
version=${DISPLAY_VERSION:-0.7.0-beta}
pe_version=${PE_VERSION:-0.7.0.0}
[[ $pe_version =~ ^[0-9]+(\.[0-9]+){3}$ ]]
if [[ -n ${OAK_OPP_READER:-} && ! -f $OAK_OPP_READER ]]; then
    printf 'error: OAK_OPP_READER does not exist: %s\n' "$OAK_OPP_READER" >&2
    exit 1
fi
cd "$work"
export TMPDIR="$work"
export NSISDIR="${NSISDIR:-$work/nsis/usr/share/nsis}"
makensis=${MAKENSIS:-$work/nsis/usr/bin/makensis}
nsis_path() {
    if command -v cygpath >/dev/null 2>&1; then cygpath -w "$1"; else printf '%s\n' "$1"; fi
}
test -f "$src/dotnet/artifacts/desktop/oak-editor.exe"
stage=$(mktemp -d "$work/stage.XXXXXX")
trap 'rm -rf -- "$stage"' EXIT
magick "$src/assets/app-icon.png" -define icon:auto-resize=256,128,64,48,32,16 oak.ico
cp oak.ico "$stage/"
sha256sum -c "$src/ffmpeg.sha256"
cp ff/*/bin/{*.dll,ffmpeg.exe,ffprobe.exe} "$stage/"
cp ff/*/LICENSE.txt "$stage/LICENSE-FFmpeg.txt"
cp "$src"/LICENSE "$stage/LICENSE-Oak.txt"
cp "$src"/quercus-engine/LICENSE "$stage/LICENSE-Quercus.txt"
for f in "$src"/dotnet/artifacts/desktop/*; do
    [[ -f "$f" ]] || continue
    case "${f##*/}" in
        *.[Pp][Dd][Bb]) continue ;;
    esac
    cp "$f" "$stage/"
done
# Only stage explicitly supplied, architecture-matched runtime distributions.
python3 "$root/tooling/package/check-llvm.py" "${OAK_LLVM_RUNTIME:?LLVM 23 runtime required}"
cp "$OAK_LLVM_RUNTIME/LLVM-C.dll" "$stage/"
cp "$OAK_LLVM_RUNTIME/LICENSE.txt" "$stage/LICENSE-LLVM.txt"
if [[ -n ${OAK_DXC_RUNTIME:-} ]]; then
    cp "$OAK_DXC_RUNTIME"/{dxcompiler,dxil}.dll "$stage/"
    cp "$OAK_DXC_RUNTIME/LICENSE.txt" "$stage/LICENSE-DXC.txt"
fi
if [[ -n ${OAK_OPP_READER:-} ]]; then
    cp "$OAK_OPP_READER" "$stage/oak-opp-reader.exe"
elif [[ ! -f "$stage/oak-opp-reader.exe" ]]; then
    printf 'warning: oak-opp-reader.exe was not provided; OPP extensions will be unavailable.\n' >&2
fi
if compgen -G "$stage/*.pdb" >/dev/null || compgen -G "$stage/*.PDB" >/dev/null; then
    printf 'error: debug symbols (.pdb) must not be packaged into the Windows installer\n' >&2
    exit 1
fi
printf 'Oak %s\r\nhttps://github.com/OakVideoEditorCommunity/oak-editor\r\nhttps://github.com/OakVideoEditorCommunity/quercus-engine\r\nhttps://github.com/BtbN/FFmpeg-Builds\r\n' "$rev" >"$stage/Build.txt"
(for f in "$stage"/*; do printf 'Delete "$INSTDIR\\%s"\n' "${f##*/}"; done) >delete.nsh
name="oak-editor-$version-$rev-win-x64-Setup.exe"
out="$work/$name"
"$makensis" -V2 "-DREV=$rev" "-DVERSION=$pe_version" "-DDISPLAY_VERSION=$version" "-DOUTPUT=$(nsis_path "$out")" \
    "-DSTAGE=$(nsis_path "$stage")" "-DICON=$(nsis_path "$work/oak.ico")" \
    "-DDELETE_LIST=$(nsis_path "$work/delete.nsh")" "$base/oak.nsi"
(cd "$work" && sha256sum "$name" >"$name.sha256")
ls -lh "$out"
