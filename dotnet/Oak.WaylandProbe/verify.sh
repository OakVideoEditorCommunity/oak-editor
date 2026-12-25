#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
export Src=${Src:-$(../WaylandBackend/prepare.sh)}
test -f "$Src/Avalonia.Wayland/WaylandSubsurfaceControl.cs"
dotnet publish -c Release -r linux-x64 -p:PublishAotUsingRuntimePack=true \
    -p:NETCoreSdkRuntimeIdentifier=linux-x64 -p:Src="$Src" -p:RestoreLockedMode=true -o artifacts/aot
./build-plane.sh
if [[ ${OAK_ISOLATED:-0} == 1 ]]; then export OAK_TEST_WAYLAND=0; fi
../Oak.DisplayProbe/verify.sh "$@"
cd ../Oak.DisplayProbe/artifacts
./aot/Oak.DisplayProbe frame p3 > p3.xr30
probe=../../Oak.WaylandProbe/artifacts
if [[ ${OAK_ISOLATED:-0} == 1 ]]; then
    exec "$probe/../isolated.sh" planes
fi
WAYLAND_DEBUG=client timeout 12 "$probe/aot/Oak.WaylandProbe" 2>"$probe/protocol.log" | tee "$probe/client.log"
"$probe/../check-planes.sh" "$probe"
