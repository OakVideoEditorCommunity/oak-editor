#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
: "${QUERCUS_LIB:?Set QUERCUS_LIB to the migration SDK library directory}"
lib="$QUERCUS_LIB/libquercus_engine.so"
test -r "$lib"
python3 -B ../Quercus.NET/check-exports.py "$lib"
src=${Src:-$(../WaylandBackend/prepare.sh)}
rid=${RID:-linux-x64}
lock=packages.lock.json
if [[ $rid != linux-x64 ]]; then lock="packages.$rid.lock.json"; fi
dotnet publish -c Release -r "$rid" -o artifacts/aot \
    -p:PublishAotUsingRuntimePack=true -p:NETCoreSdkRuntimeIdentifier="$rid" \
    -p:RestoreLockedMode=true -p:NuGetLockFilePath="$lock" -p:Src="$src"
install -m 755 "$lib" artifacts/aot/libquercus_engine.so
install -m 755 "$QUERCUS_LIB/quercus-worker" artifacts/aot/quercus-worker
sh -x ../Oak.WaylandProbe/build-gpu.sh
install -m 755 ../Oak.WaylandProbe/artifacts/aot/liboakgpu.so artifacts/aot/liboakgpu.so
if [[ -n ${OAK_OPP_READER:-} ]]; then
    install -m 755 "$OAK_OPP_READER" artifacts/aot/oak-opp-reader
else
    rm -f artifacts/aot/oak-opp-reader
fi
speech=${QUERCUS_SPEECH_LIB:-$QUERCUS_LIB}
if [[ -f "$speech/libquercus_speech.so" ]]; then
    install -m755 "$speech/libquercus_speech.so" "$speech/libwhisper.so.1" artifacts/aot/
    install -m644 "$speech/whisper.LICENSE" artifacts/aot/
else
    rm -f artifacts/aot/{libquercus_speech.so,libwhisper.so.1,whisper.LICENSE}
fi
