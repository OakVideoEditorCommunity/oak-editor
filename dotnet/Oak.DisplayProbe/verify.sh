#!/usr/bin/env bash
# Linux x64 only. This script never changes monitor settings.
set -euo pipefail
cd "$(dirname "$0")"
app=artifacts/aot/Oak.DisplayProbe
dotnet publish -c Release -r linux-x64 -p:PublishAotUsingRuntimePack=true \
    -p:NETCoreSdkRuntimeIdentifier=linux-x64 -p:RestoreLockedMode=true -o artifacts/aot
./build-wayland.sh
if ldd "$app" | grep -E 'coreclr|hostfxr|hostpolicy|clrjit'; then
    echo 'Unexpected .NET runtime dependency' >&2
    exit 1
fi
"$app" check "$@"
ffmpeg -v error -f lavfi -i "nullsrc=s=1024x32:r=1,format=gbrp10le,geq=r='X':g='X':b='X'" \
    -frames:v 1 -c:v ffv1 -color_range pc -color_trc smpte2084 -color_primaries bt2020 \
    -colorspace rgb -y artifacts/ramp.mkv
"$app" decode artifacts/ramp.mkv > artifacts/decoded.xr30
"$app" frame pq > artifacts/pq.xr30
cmp artifacts/decoded.xr30 artifacts/pq.xr30
echo 'PASS: Quercus decoded all 1024 RGB codes'
if [[ ${OAK_TEST_WAYLAND:-0} != 1 ]]; then
    echo 'SKIP: Wayland window and presentation (opt in with OAK_TEST_WAYLAND=1)'
    exit 0
fi
timeout 10 "$app" window
timeout 10 "$app" chrome > artifacts/ui.bgra
for mode in srgb p3 pq hlg; do
    if [[ $mode == pq ]]; then
        frame=artifacts/decoded.xr30
    else
        frame=artifacts/$mode.xr30
        "$app" frame "$mode" > "$frame"
    fi
    timeout 5 artifacts/present "$mode" < "$frame"
    cat "$frame" artifacts/ui.bgra | timeout 5 artifacts/present "$mode" embedded
done
