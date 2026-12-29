#!/usr/bin/env bash
# Reuse the tag's NativeAOT package, never an unversioned download.
set -euo pipefail
id=io.github.OakVideoEditorCommunity.Oak
deb=$(realpath "$1")
tag=${2:?expected vX.Y.Z}
[[ $tag =~ ^v[0-9]+\.[0-9]+\.[0-9]+$ ]]
[[ $(dpkg-deb -f "$deb" Package) == oak-editor && $(dpkg-deb -f "$deb" Architecture) == amd64 ]]
[[ $(dpkg-deb -f "$deb" Version) == "${tag#v}+debian" ]]
test ! -e build
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
dpkg-deb -x "$deb" "$tmp"
# No compiler or SDK is needed when importing the prebuilt release.
flatpak build-init build "$id" org.freedesktop.Platform org.freedesktop.Platform 26.08
cp -a "$tmp/usr/." build/files/
lib=build/files/lib/oak-editor
share=build/files/share
# Use the runtime's graphics stack and ICU. Only these two SONAMEs are absent.
root=${DEBIAN_ROOT:-}
for pair in libplacebo349:libplacebo.so.349 libvpl2:libvpl.so.2; do
    pkg=${pair%:*}
    install -m755 "$root/usr/lib/x86_64-linux-gnu/${pair#*:}" "$lib/"
    install -Dm644 "$root/usr/share/doc/$pkg/copyright" "$share/doc/$pkg/copyright"
done
# shellcheck disable=SC2016
patchelf --set-rpath '$ORIGIN' "$lib/liboakgpu.so"
desktop=$share/applications/$id.desktop
mv "$share/applications/oak.desktop" "$desktop"
install -m755 "$(dirname "$0")/launch.sh" build/files/bin/oak-flatpak
sed -i "/^TryExec=/d;s/^Icon=oak$/Icon=$id/;s/^Exec=oak-editor/Exec=oak-flatpak/" "$desktop"
for icon in "$share"/icons/hicolor/*/apps/oak.*; do
    mv "$icon" "${icon%/*}/$id.${icon##*.}"
done
mkdir -p "$share/metainfo"
sed "s/@VERSION@/${tag#v}/;s/@DATE@/$(date -u +%F)/" \
    "$(dirname "$0")/oak.metainfo.xml.in" > "$share/metainfo/$id.metainfo.xml"
appstream-compose --prefix="$PWD/build/files" --origin=flatpak --basename="$id" "$id"
test -s "$share/app-info/xmls/$id.xml.gz"
flatpak build-finish build --command=oak-flatpak --env=QUERCUS_LIB=/app/lib/oak-editor \
    --share=network --share=ipc --socket=wayland --socket=pulseaudio --device=dri \
    --filesystem=host-os:ro --filesystem='~/.OFX/Plugins:ro' \
    --filesystem=xdg-data/OFX/Plugins:ro --filesystem=xdg-data/olive/ofx/Plugins:ro \
    --filesystem='~/.oak:ro' --filesystem=xdg-data/oak-nativeaot:ro \
    --filesystem=xdg-config/oak:create --filesystem=xdg-config/quercus:create \
    --filesystem=xdg-data/oak:create --filesystem=xdg-data/quercus:create \
    --filesystem=xdg-cache/oak:create --filesystem=xdg-cache/quercus:create \
    --filesystem='~/.local/state/oak:create' --filesystem='~/.local/state/quercus:create' \
    --filesystem=xdg-videos --filesystem=xdg-pictures --filesystem=xdg-music \
    --filesystem=xdg-documents --filesystem=xdg-download --filesystem=/run/media
