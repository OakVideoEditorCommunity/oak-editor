#!/usr/bin/env bash
# Managed Release instrumentation. NativeAOT smoke checks run separately.
set -euo pipefail
: "${QUERCUS_LIB:?Set QUERCUS_LIB to the migration build}"
: "${Src:?Set Src to the prepared Avalonia source directory}"
QUERCUS_LIB=$(realpath -e "$QUERCUS_LIB")
Src=$(realpath -e "$Src")
export QUERCUS_LIB Src
cd "$(dirname "$0")"
export DOTNET_ROLL_FORWARD=Major LD_LIBRARY_PATH="$QUERCUS_LIB${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
ulimit -c 0
unset OAK_TEST_ALTERNATE_LOCALE OAK_CLOSE_STRESS
out="$PWD/artifacts/coverage"
mkdir -p "$out"
for stage in unit sdk display export openfx cameras afv audio windows alternate input playback total; do
    rm -f -- "$out/$stage.json" "$out/$stage.cobertura.xml"
done
bin=bin/Release/net10.0/linux-x64
sdk="Oak.SdkTests/$bin/Oak.SdkTests"
editor="Oak.Editor/$bin/oak-editor"
fixture="Oak.SdkTests/artifacts/解码 🎬.mkv"
for media in "$fixture" Oak.SdkTests/artifacts/{multivideo,other,tone,blue}.mkv; do
    test -s "$media" || { echo 'Run Oak.SdkTests/verify.sh first'; exit 1; }
done
dotnet build Oak.UnitTests -c Release --no-restore
dotnet build Oak.SdkTests -c Release -r linux-x64 --no-restore
dotnet build Oak.Editor -c Release -r linux-x64 -p:Src="$Src" --no-restore
install -m 755 Oak.Editor/artifacts/aot/liboakgpu.so "Oak.Editor/$bin/"
if [[ ${OAK_TEST_OPP:-} == 1 ]]; then install -m 755 "${OAK_OPP_READER:?Missing extension broker}" "Oak.Editor/$bin/"; fi
previous=()
measure() {
    local name=$1 assembly=$2 target=$3 args=$4
    shift 4
    dotnet tool run coverlet "$assembly.dll" --target "$target" --targetargs "$args" \
        --include-test-assembly --include '[Oak.Application]*' --include '[Quercus.NET]*' \
        --include '[oak-editor]*' --exclude-by-file '**/WorkspaceChecks.cs' \
        --format json --format cobertura --output "$out/$name" "${previous[@]}" "$@"
    test -s "$out/$name.json" && test -s "$out/$name.cobertura.xml" || exit 1
    previous=(--merge-with "$out/$name.json")
}
measure unit Oak.UnitTests/bin/Release/net10.0/Oak.UnitTests dotnet 'test Oak.UnitTests -c Release --no-build'
measure sdk "$sdk" "$sdk" "\"$fixture\" Oak.SdkTests/artifacts/multivideo.mkv"
if [[ -n ${OAK_TEST_ADOBE_ICC:-} ]]; then
    measure display "$sdk" "$sdk" "--icc-adobe \"$OAK_TEST_ADOBE_ICC\""
fi
if [[ -n ${OAK_TEST_OFX:-} ]]; then
    : "${OFX_PLUGIN_PATH:?Missing test plugin directory}"
    install -m 755 "$QUERCUS_LIB/quercus-worker" "Oak.Editor/$bin/"
    measure openfx "$sdk" "$sdk" "--ofx \"$QUERCUS_LIB/quercus-worker\""
fi
measure cameras "$sdk" "$sdk" "--angles \"$fixture\" Oak.SdkTests/artifacts/other.mkv"
measure afv "$sdk" "$sdk" "--afv Oak.SdkTests/artifacts/tone.mkv Oak.SdkTests/artifacts/blue.mkv"
measure export "$sdk" bash "Oak.SdkTests/export-test.sh $bin/Oak.SdkTests"
measure audio "$sdk" bash "Oak.SdkTests/audio-test.sh $bin/Oak.SdkTests"
measure windows "$editor" bash "Oak.Editor/smoke.sh \"../$fixture\" $bin/oak-editor"
OAK_TEST_ALTERNATE_LOCALE=1 measure alternate "$editor" bash "Oak.Editor/smoke.sh \"../$fixture\" $bin/oak-editor"
measure input "$editor" bash "Oak.Editor/input-test.sh $bin/oak-editor"
measure playback "$editor" bash "Oak.SdkTests/audio-test.sh --editor ../$editor"
measure total "$editor" bash "Oak.SdkTests/audio-test.sh --cameras ../$editor" --threshold 80 --threshold-type branch --threshold-stat Total
