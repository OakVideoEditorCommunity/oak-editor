#!/usr/bin/env bash
# Build a type 2 AppImage from a private Debian 12 staging package.
# Usage: tooling/package/build-appimage.sh target/release/oak-editor_*+appimage_amd64.deb
set -euo pipefail
umask 022
deb=$(realpath "${1:?path to the Debian amd64 package}")
[[ $(dpkg-deb -f "$deb" Package) == oak-editor && $(dpkg-deb -f "$deb" Architecture) == amd64 ]]
version=$(dpkg-deb -f "$deb" Version)
[[ $version == *+appimage && $(dpkg --print-architecture) == amd64 ]]
out=$(dirname "$deb")/Oak-${version%+appimage}-x86_64.AppImage
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
app=$work/Oak.AppDir
dpkg-deb -x "$deb" "$app"
lib=$app/usr/lib/oak-editor
doc=$app/usr/share/doc
tooling/package/stage-llvm.sh "$lib" "$doc"

# Ship versioned multimedia libraries and ICU. Leave glibc, display and audio
# servers, Vulkan loader and GPU drivers with the host.
deps="$PWD/target/appimage-deps"
install -m644 "$deps/lib/libplacebo.so.349" "$lib/"
install -Dm644 "$deps/share/doc/libplacebo/copyright" "$doc/libplacebo/copyright"
for so in liblcms2.so.2 libvpl.so.2 libva{,-drm}.so.2 libicu{data,uc,i18n}.so.72; do
    install -m644 "/usr/lib/x86_64-linux-gnu/$so" "$lib/"
done
for pkg in glslang-dev spirv-tools liblcms2-2 libvpl2 libva2 libva-drm2 libicu72; do
    install -Dm644 "/usr/share/doc/$pkg/copyright" "$doc/$pkg/copyright"
done

# Scope private dependencies to Oak. Exporting LD_LIBRARY_PATH breaks
# system ffmpeg when its libva-x11 needs a newer libva than the bundled one.
for file in "$lib"/*.so*; do
    # shellcheck disable=SC2016 # The dynamic linker expands $ORIGIN.
    patchelf --set-rpath '$ORIGIN' "$file"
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
    unset LD_LIBRARY_PATH
    cd "$work"
    "$image" --appimage-extract >/dev/null
    export HOME="$work/home" XDG_CONFIG_HOME="$work/home/config"
    mkdir -p "$XDG_CONFIG_HOME"
    for file in squashfs-root/usr/bin/* squashfs-root/usr/lib/oak-editor/*.so*; do
        # Check every ELF, including libraries loaded lazily by NativeAOT.
        readelf -W --version-info "$file" >versions
        highest=$(grep -oE 'GLIBC_[0-9.]+' versions | sort -Vu | tail -1 || true)
        if [[ -n $highest ]] && dpkg --compare-versions "${highest#GLIBC_}" gt 2.36; then
            echo "$file requires $highest (maximum GLIBC_2.36)" >&2
            exit 1
        fi
        ldd "$file" >deps
        if grep 'not found' deps; then echo "Missing dependency in $file" >&2; exit 1; fi
    done
    timeout 60 "$image" --appimage-extract-and-run --sqlite-location >/dev/null
)
install -m755 "$image" "$out"
sha256sum "$out"
