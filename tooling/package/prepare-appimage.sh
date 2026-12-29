#!/usr/bin/env bash
# Run in the Bookworm build container before publishing the Wayland helper.
# Bookworm's libplacebo 208 lacks pl_vulkan_release_ex. Build the required
# ABI here so neither a newer glibc nor a distro-specific shaderc is needed.
set -euo pipefail
[[ $(getconf GNU_LIBC_VERSION) == 'glibc 2.36' && $(dpkg --print-architecture) == amd64 ]]
prefix="$PWD/target/appimage-deps"
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
cd "$work"
curl -fsSL --retry 4 https://deb.debian.org/debian/pool/main/libp/libplacebo/libplacebo_7.349.0.orig.tar.gz -o src.tar.gz
echo '79120e685a1836344b51b13b6a5661622486a84e4d4a35f6c8d01679a20fbc86  src.tar.gz' | sha256sum -c -
tar -xzf src.tar.gz --strip-components=1
meson setup build --prefix="$prefix" --libdir=lib --buildtype=release --wrap-mode=nodownload \
    -Dvulkan=enabled -Dopengl=disabled -Dglslang=enabled -Dshaderc=disabled \
    -Dxxhash=disabled -Dunwind=disabled -Ddemos=false -Dtests=false
ninja -C build install
install -Dm644 LICENSE "$prefix/share/doc/libplacebo/copyright"
