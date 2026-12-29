#!/usr/bin/env bash
# Build a type 2 AppImage from the same NativeAOT payload shipped in Debian 13.
# Usage: tooling/package/build-appimage.sh target/release/oak-editor_*+debian_amd64.deb
set -euo pipefail
umask 022
deb=$(realpath "${1:?path to the Debian amd64 package}")
[[ $(dpkg-deb -f "$deb" Package) == oak-editor && $(dpkg-deb -f "$deb" Architecture) == amd64 ]]
version=$(dpkg-deb -f "$deb" Version)
[[ $version == *+debian && $(dpkg --print-architecture) == amd64 ]]
out=$(dirname "$deb")/Oak-${version%+debian}-x86_64.AppImage
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
app=$work/Oak.AppDir
dpkg-deb -x "$deb" "$app"
lib=$app/usr/lib/oak-editor
doc=$app/usr/share/doc

# Ship versioned multimedia libraries and ICU. Leave glibc, display and audio
# servers, Vulkan loader and GPU drivers with the host.
for so in libplacebo.so.349 liblcms2.so.2 libvpl.so.2 libva{,-drm}.so.2 libicu{data,uc,i18n}.so.76; do
    install -m644 "/usr/lib/x86_64-linux-gnu/$so" "$lib/"
done
for pkg in libplacebo349 liblcms2-2 libvpl2 libva2 libva-drm2 libicu76; do
    install -Dm644 "/usr/share/doc/$pkg/copyright" "$doc/$pkg/copyright"
done

# TryExec would hide a portable application on hosts without a system Oak.
sed -i '/^TryExec=/d' "$app/usr/share/applications/oak.desktop"
cp "$app/usr/share/applications/oak.desktop" "$app/oak.desktop"
desktop-file-validate "$app/oak.desktop"
cp "$app/usr/share/icons/hicolor/512x512/apps/oak.png" "$app/oak.png"
ln -s oak.png "$app/.DirIcon"
cat >"$app/AppRun" <<'RUN'
#!/bin/sh
set -eu
root=$(CDPATH= cd -P -- "${0%/*}" && pwd)
export QUERCUS_LIB="$root/usr/lib/oak-editor"
export LD_LIBRARY_PATH="$QUERCUS_LIB${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
exec "$root/usr/bin/oak-editor" "$@"
RUN
chmod 755 "$app/AppRun"

# Pin the runtime and its license even when using a local download cache.
fetch() {
    local name=$1 url=$2 digest=$3
    if [[ -n ${APPIMAGE_RUNTIME_DIR:-} ]]; then
        cp "$APPIMAGE_RUNTIME_DIR/$name" "$work/$name"
    else
        curl -fsSL --retry 4 "$url" -o "$work/$name"
    fi
    echo "$digest  $work/$name" | sha256sum -c -
}
fetch runtime https://github.com/AppImage/type2-runtime/releases/download/20251108/runtime-x86_64 \
    2fca8b443c92510f1483a883f60061ad09b46b978b2631c807cd873a47ec260d
fetch LICENSE-runtime https://raw.githubusercontent.com/AppImage/type2-runtime/20251108/LICENSE \
    aa154fc9070614bbe7921f89db11efd1dba7a1f3a41685958110e2230f9c0ca1
install -Dm644 "$work/LICENSE-runtime" "$doc/appimage-runtime/copyright"
mksquashfs "$app" "$work/root.squashfs" -all-root -noappend -no-progress -comp zstd -b 1M
image=$work/Oak.AppImage
cat "$work/runtime" "$work/root.squashfs" >"$image"
chmod 755 "$image"

# No FUSE or compositor needed on container runners. Exercise the packaged
# launcher and engine, and check the GPU helper and worker separately.
(
    cd "$work"
    "$image" --appimage-extract >/dev/null
    export HOME="$work/home" XDG_CONFIG_HOME="$work/home/config"
    mkdir -p "$XDG_CONFIG_HOME"
    for file in squashfs-root/usr/bin/* squashfs-root/usr/lib/oak-editor/*.so; do
        LD_LIBRARY_PATH="$PWD/squashfs-root/usr/lib/oak-editor" ldd "$file" >deps
        if grep 'not found' deps; then echo "Missing dependency in $file" >&2; exit 1; fi
    done
    timeout 60 "$image" --appimage-extract-and-run --sqlite-location >/dev/null
)
install -m755 "$image" "$out"
sha256sum "$out"
