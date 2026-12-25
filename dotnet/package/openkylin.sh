#!/usr/bin/env bash
# Assemble an amd64 package from the verified Linux payload and openKylin builds.
set -euo pipefail
umask 022
archive=$(realpath "${1:?tested oak-editor Arch package}")
runtime=$(realpath "${2:?directory containing openKylin engine, worker, GPU and speech bridge}")
out=${3:-$PWD}
mkdir -p "$out"
version=${4:-0.6.0~beta.rc1.r$(date -u +%Y%m%d%H%M%S)+openkylin3}
dpkg --validate-version "$version"
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
mkdir -p "$work/pkg/DEBIAN"
pkg=$work/pkg
tar xf "$archive" -C "$pkg" usr
dst=$pkg/usr/lib/oak-editor
test -x "$pkg/usr/bin/oak-editor"
test -f "$pkg/usr/share/applications/oak.desktop"
# The distro supplies Whisper and GGML, including the loadable CPU backends.
rm -f "$dst/libwhisper.so.1" "$pkg/usr/share/licenses/oak-editor/whisper.LICENSE"
install -m755 "$runtime"/{libquercus_engine.so,quercus-worker,liboakgpu.so,libquercus_speech.so} "$dst/"
install -m755 dotnet/Oak.Editor/artifacts/aot/{libSkiaSharp.so,libHarfBuzzSharp.so} "$dst/"
strip --strip-unneeded "$dst"/{quercus-worker,libquercus_engine.so,liboakgpu.so,libquercus_speech.so}
install -Dm644 "$pkg/usr/share/licenses/oak-editor/LICENSE" "$pkg/usr/share/doc/oak-editor/copyright"
cat >"$pkg/DEBIAN/control" <<CONTROL
Package: oak-editor
Version: $version
Architecture: amd64
Section: video
Priority: optional
Maintainer: Oak Team <oak@lists.openkylin.top>
Homepage: https://www.oakvideoeditor.org/
Conflicts: oak-editor-nativeaot
Replaces: oak-editor-nativeaot
Installed-Size: $(du -sk "$pkg/usr" | cut -f1)
Depends: libwhisper1, libggml0, libc6 (>= 2.43), libasound2t64, libsndio7.0, libplacebo338, libicu78, libpipewire-0.3-0t64 | libpipewire-0.3-0, libx11-6, libbz2-1.0, libnuma1, libva-drm2, libva2, libvdpau1, libdrm2, libxkbcommon0, libegl1, libgl1, libvulkan1, libwayland-client0, libwayland-cursor0, libwayland-egl1, libfontconfig1, libfreetype6, liblzma5, zlib1g, libdbus-1-3, libgcc-s1, libstdc++6, libssl3t64, ca-certificates
Recommends: libggml0-backend-vulkan, mesa-vulkan-drivers | vulkan-icd, xdg-desktop-portal, ffmpeg
Description: Oak Video Editor
 Non-linear video editor with Quercus and local speech recognition.
CONTROL
(cd "$pkg" && find usr -type f -print0 | sort -z | xargs -0 md5sum >DEBIAN/md5sums)
deb=oak-editor_${version}_amd64.deb
chmod 755 "$pkg"
dpkg-deb --root-owner-group -Zxz -z1 -b "$pkg" "$out/$deb"
(cd "$out" && sha256sum "$deb" >"$deb.sha256")
