#!/usr/bin/env bash
# Apply the patch to a clean copy of the matching Avalonia release.
set -euo pipefail
cd "$(dirname "$0")"
pin=544998eebf83ef4682b3201b40118a5554f9a69d
pinroot=Avalonia-$pin
mkdir -p artifacts
work=$(mktemp -d "$PWD/artifacts/avalonia.XXXXXXXX")
if [[ -n ${AVALONIA_REPO:-} ]]; then
    git -C "$AVALONIA_REPO" archive "$pin" build/avalonia.snk licence.md src/Avalonia.Wayland \
        src/tools/DevGenerators src/Shared src/Avalonia.X11 | tar -x -C "$work"
else
    curl -fsSL --retry 3 "https://codeload.github.com/AvaloniaUI/Avalonia/tar.gz/$pin" |
        tar -xz -C "$work" --strip-components=1 "$pinroot/build/avalonia.snk" \
            "$pinroot/licence.md" \
            "$pinroot/src/Avalonia.Wayland" "$pinroot/src/tools/DevGenerators" \
            "$pinroot/src/Shared" "$pinroot/src/Avalonia.X11"
fi
(cd "$work" && patch -s -p1 --fuzz=0 < ../../subsurface.patch)
(cd "$work" && patch -s -p1 --fuzz=0 < ../../shutdown.patch)
printf '%s\n' "$work/src"
