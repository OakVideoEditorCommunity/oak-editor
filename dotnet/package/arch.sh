#!/usr/bin/env bash
# Assemble a local Arch package from a previously tested NativeAOT publish.
set -euo pipefail
export LC_ALL=C.UTF-8
base=$(realpath "$(dirname "$0")")
editor=$(realpath "${1:-$base/../Oak.Editor}")
aot="$editor/artifacts/aot"
out=$(realpath -m "${2:-$base/../artifacts/arch}")
version=${3:-0.6.0.beta.rc1.r$(date -u +%Y%m%d%H%M%S)}
[[ $version =~ ^[0-9][A-Za-z0-9._]*$ ]]
avalonia=$(realpath "${AVALONIA_LICENSE:?Specify licence.md from the pinned Avalonia checkout}")
cd "$base"
mkdir -p "$out"
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
usr="$work/payload/usr"
app=oak-editor
bin="$usr/lib/$app"
licenses="$usr/share/licenses/$app"
files=(oak-editor quercus-worker liboakgpu.so libquercus_engine.so libHarfBuzzSharp.so libSkiaSharp.so)
if [[ -f "$aot/libquercus_speech.so" ]]; then
    files+=(libwhisper.so.1 libquercus_speech.so)
    install -Dm644 "$aot/whisper.LICENSE" "$licenses/whisper.LICENSE"
fi
if [[ -x "$aot/oak-opp-reader" ]]; then files+=(oak-opp-reader); fi
for name in "${files[@]}"; do
    install -Dm755 "$aot/$name" "$bin/$name"
    readelf -h "$bin/$name" | grep -F 'Advanced Micro Devices X86-64' >/dev/null
    libraries=$(env -u LD_LIBRARY_PATH ldd "$bin/$name")
    if grep -Ei 'not found|coreclr|hostfxr|libclrjit|hostpolicy' <<<"$libraries"; then exit 1; fi
done
install -d -m755 "$usr/bin"
ln -s "../lib/$app/oak-editor" "$usr/bin/$app"
desktop-file-validate ../../packaging/oak.desktop
install -Dm644 ../../packaging/oak.desktop "$usr/share/applications/oak.desktop"
install -Dm644 ../../assets/app-icon.png "$usr/share/icons/hicolor/512x512/apps/oak.png"
install -Dm644 ../../LICENSE "$licenses/LICENSE"
install -Dm644 "$avalonia" "$licenses/Avalonia.txt"
cache=${NUGET_PACKAGES:-$HOME/.nuget/packages}
# Resolve notices from the same compiler response and restore as the tested binary.
rsp="$editor/obj/Release/net10.0/linux-x64/native/oak-editor.ilc.rsp"
runtime=$(grep -Eo 'microsoft[.]netcore[.]app[.]runtime[.]nativeaot[.]linux-x64/[0-9.]+' "$rsp" | sort -u)
mapfile -t assets < <(grep -Eo '(skiasharp|harfbuzzsharp)[.]nativeassets[.]linux/[0-9.]+' "$editor/obj/project.assets.json" | sort -u)
[[ -n $runtime && ${#assets[@]} == 2 ]]
for dependency in "$runtime" "${assets[@]}"; do
    for notice in LICENSE THIRD-PARTY-NOTICES; do
        install -Dm644 "$cache/$dependency/$notice".[Tt][Xx][Tt] "$licenses/$dependency/$notice.txt"
    done
done
sed "s/@VERSION@/$version/g" PKGBUILD >"$work/PKGBUILD"
cd "$work"
export PKGDEST="$out" BUILDDIR="$work" PKGEXT=.pkg.tar.zst
makepkg --noconfirm --nosign
package=$(makepkg --packagelist)
bash "$base/check-arch.sh" "$package"
pacman -Qip "$package"
(cd "$out" && sha256sum "$(basename "$package")" >"$(basename "$package").sha256")
