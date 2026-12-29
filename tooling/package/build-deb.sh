#!/bin/bash
# Oak Video Editor - Non-Linear Video Editor
# Copyright (C) 2026 Oak Team
#
# This program is free software: you can redistribute it and/or modify
# it under the terms of the GNU General Public License as published by
# the Free Software Foundation, either version 3 of the License, or
# (at your option) any later version.
#
# This program is distributed in the hope that it will be useful,
# but WITHOUT ANY WARRANTY; without even the implied warranty of
# MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
# GNU General Public License for more details.
#
# You should have received a copy of the GNU General Public License
# along with this program.  If not, see <http://www.gnu.org/licenses/>.

# Build the .deb by hand: stage the NativeAOT editor + resources, compute
# the FULL runtime dependency set with dpkg-shlibdeps (Debian-family names
# of the build distro), and pack with dpkg-deb. Run from the repo root
# after `Oak.Editor/publish.sh`.
#
# Usage: tooling/package/build-deb.sh <version> [<variant>]
#   <variant> marks the build distro in the package version and file name:
#   CD passes "debian" for the general build and "openkylin" for the
#   openKylin builds. The "+" suffix is valid Debian version syntax and
#   sorts above the plain version.
set -euo pipefail
umask 022

VERSION="${1:?usage: build-deb.sh <version> [<variant>]}"
VARIANT="${2:-}"
if [ -n "$VARIANT" ]; then
	DEB_VERSION="${VERSION}+${VARIANT}"
else
	DEB_VERSION="$VERSION"
fi
ARCH="$(dpkg --print-architecture)"
MULTIARCH="$(dpkg-architecture -qDEB_HOST_MULTIARCH)"
STAGING=target/pkg/deb
rm -rf "$STAGING"
mkdir -p "$STAGING/usr/bin" "$STAGING/usr/share/applications" \
	"$STAGING/usr/share/icons/hicolor/512x512/apps" \
	"$STAGING/usr/share/icons/hicolor/scalable/apps" \
	"$STAGING/usr/lib/oak-editor" "$STAGING/usr/share/licenses/oak-editor" \
	"$STAGING/usr/share/doc/oak-editor" "$STAGING/DEBIAN"

install -m755 target/release/oak-editor target/release/quercus-worker \
	"$STAGING/usr/bin/"
install -m755 target/release/libquercus_engine.so "$STAGING/usr/lib/oak-editor/"
install -m755 dotnet/Oak.Editor/artifacts/aot/liboakgpu.so \
	dotnet/Oak.Editor/artifacts/aot/libSkiaSharp.so \
	dotnet/Oak.Editor/artifacts/aot/libHarfBuzzSharp.so \
	"$STAGING/usr/lib/oak-editor/"
if [ -n "${QUERCUS_SPEECH_SO:-}" ]; then
	install -m755 "$QUERCUS_SPEECH_SO" "$STAGING/usr/lib/oak-editor/libquercus_speech.so"
elif [ -f dotnet/Oak.Editor/artifacts/aot/libquercus_speech.so ]; then
	install -m755 dotnet/Oak.Editor/artifacts/aot/libquercus_speech.so \
		"$STAGING/usr/lib/oak-editor/"
fi
STRIP_TARGETS=(
	"$STAGING/usr/bin/quercus-worker"
	"$STAGING/usr/lib/oak-editor/libquercus_engine.so"
	"$STAGING/usr/lib/oak-editor/liboakgpu.so"
)
if [ -f "$STAGING/usr/lib/oak-editor/libquercus_speech.so" ]; then
	STRIP_TARGETS+=("$STAGING/usr/lib/oak-editor/libquercus_speech.so")
fi
strip --strip-unneeded "${STRIP_TARGETS[@]}"
patchelf --set-rpath '$ORIGIN/../lib/oak-editor' \
	"$STAGING/usr/bin/oak-editor" "$STAGING/usr/bin/quercus-worker"
install -m644 LICENSE "$STAGING/usr/share/licenses/oak-editor/LICENSE"
install -m644 quercus-engine/LICENSE "$STAGING/usr/share/licenses/oak-editor/LICENSE-Quercus"
install -m644 LICENSE "$STAGING/usr/share/doc/oak-editor/copyright"
install -m644 packaging/oak.desktop "$STAGING/usr/share/applications/oak.desktop"
if [ -f icons/icon.png ]; then
	install -m644 icons/icon.png "$STAGING/usr/share/icons/hicolor/512x512/apps/oak.png"
elif [ -f assets/app-icon.png ]; then
	install -m644 assets/app-icon.png "$STAGING/usr/share/icons/hicolor/512x512/apps/oak.png"
else
	rmdir "$STAGING/usr/share/icons/hicolor/512x512/apps" 2>/dev/null || true
	# The icon step warns and skips when rsvg-convert is unavailable;
	# the scalable icon still installs.
	echo "warning: icons/icon.png missing; shipping the scalable icon only"
fi
install -m644 Oak_Icon.svg "$STAGING/usr/share/icons/hicolor/scalable/apps/oak.svg"

# vcpkg's libva/libva-drm are shared libraries that FFmpeg links
# dynamically. openKylin carries an older libva than FFmpeg 8 expects
# (vaMapBuffer2; Debian 13's 2.22 is new enough), so ship vcpkg's copies
# next to the app and give
# the executables a relative RUNPATH (`$ORIGIN`) — a system libva can then
# not shadow them. `VCPKG_LIB` is the vcpkg_installed/<triplet>/lib dir
# (CD passes it; a local build without it just skips the bundle).
if [ -n "${VCPKG_LIB:-}" ]; then
	mkdir -p "$STAGING/usr/lib/oak-editor"
	bundled=0
	for so in "$VCPKG_LIB"/libva*.so.* "$VCPKG_LIB"/libdrm*.so.*; do
		[ -f "$so" ] || continue
		install -m755 "$so" "$STAGING/usr/lib/oak-editor/"
		bundled=1
	done
	if [ "$bundled" = 1 ]; then
		for bin in "$STAGING"/usr/bin/*; do
			patchelf --set-rpath '$ORIGIN/../lib/oak-editor' "$bin"
		done
	fi
fi

# The full shlib dependency set (FFmpeg/OCIO are statically linked, so
# mostly base-OS packages appear). dpkg-shlibdeps only runs inside a
# Debian source tree, so give it a synthetic one;
# `--ignore-missing-info` skips libraries no distro package provides
# (those are the vcpkg copies bundled above).
DEPS_DIR=target/pkg/deb-deps
rm -rf "$DEPS_DIR"
mkdir -p "$DEPS_DIR/debian"
cat > "$DEPS_DIR/debian/control" <<'EOF'
Source: oak-editor
Section: video
Priority: optional
Maintainer: Oak Team
Standards-Version: 4.6.0

Package: oak-editor
Architecture: any
Description: Oak Video Editor
EOF
STAGING_ABS="$PWD/$STAGING"
DEPS=$(cd "$DEPS_DIR" && dpkg-shlibdeps -O --ignore-missing-info \
	"$STAGING_ABS"/usr/bin/* "$STAGING_ABS"/usr/lib/oak-editor/*.so \
	| sed -n 's/^shlibs:Depends=//p')
EXTRA_DEPS=(
	ca-certificates
	libegl1
	libgl1
	libwayland-cursor0
	libwayland-egl1
	libxkbcommon0
	libx11-6
	"libglib2.0-0t64 | libglib2.0-0"
	"libssl3t64 | libssl3"
)
if ICU_SO=$(readlink -f "/usr/lib/$MULTIARCH/libicuuc.so" 2>/dev/null) && [ -f "$ICU_SO" ]; then
	if ICU_PKG=$(dpkg-query -S "$ICU_SO" 2>/dev/null | head -1 | cut -d: -f1) && [ -n "$ICU_PKG" ]; then
		EXTRA_DEPS+=("$ICU_PKG")
	fi
fi
for dep in "${EXTRA_DEPS[@]}"; do
	pkg_name="${dep%% *}"
	case ", $DEPS," in
		*", $pkg_name,"*|*", $pkg_name ("*|*", $pkg_name|"*) ;;
		*) DEPS="${DEPS:+$DEPS, }$dep" ;;
	esac
done
echo "declared deps: $DEPS"

INSTALLED_SIZE="$(du -sk "$STAGING/usr" | cut -f1)"
cat > "$STAGING/DEBIAN/control" <<EOF
Package: oak-editor
Version: $DEB_VERSION
Section: video
Priority: optional
Architecture: $ARCH
Maintainer: Oak Team <oak@lists.openkylin.top>
Homepage: https://www.oakvideoeditor.org/
Conflicts: oak-editor-nativeaot
Replaces: oak-editor-nativeaot
Installed-Size: $INSTALLED_SIZE
Depends: $DEPS
Recommends: libggml0-backend-vulkan, mesa-vulkan-drivers | vulkan-icd, xdg-desktop-portal, ffmpeg
Description: Oak Video Editor — a free, open-source non-linear video editor
 Oak is a NativeAOT non-linear video editor with an OpenFX plug-in host,
 proxy editing, multicam and hardware decoding.
EOF

(cd "$STAGING" && find usr -type f -print0 | sort -z | xargs -0 md5sum > DEBIAN/md5sums)
chmod 755 "$STAGING"
dpkg-deb --root-owner-group --build "$STAGING" "target/release/oak-editor_${DEB_VERSION}_${ARCH}.deb"
echo "built target/release/oak-editor_${DEB_VERSION}_${ARCH}.deb"
