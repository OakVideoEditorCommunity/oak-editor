#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
: "${QUERCUS_INCLUDE:?Set QUERCUS_INCLUDE to the public header directory}"
: "${QUERCUS_LIB:?Set QUERCUS_LIB to the SDK library directory}"
export LD_LIBRARY_PATH="$QUERCUS_LIB${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
mkdir -p artifacts
python3 -B ../Quercus.NET/generate.py "$QUERCUS_INCLUDE/quercus_engine.h" > artifacts/Native.txt
cmp ../Quercus.NET/Native.g.cs artifacts/Native.txt
python3 -B test-exports.py
python3 -B ../Quercus.NET/check-exports.py "$QUERCUS_LIB/libquercus_engine.so"
python3 -B ../Quercus.NET/generate.py "$QUERCUS_INCLUDE/quercus_engine.h" c > artifacts/offsets.c
python3 -B ../Quercus.NET/generate.py "$QUERCUS_INCLUDE/quercus_engine.h" cs > artifacts/Layout.txt
cmp Layout.g.cs artifacts/Layout.txt
cc -std=c11 -Wall -Werror -I"$QUERCUS_INCLUDE" artifacts/offsets.c -o artifacts/offsets
artifacts/offsets > artifacts/offsets.txt
cc -std=c11 -Wall -Werror -I"$QUERCUS_INCLUDE" layout.c -L"$QUERCUS_LIB" -lquercus_engine -o artifacts/layout
artifacts/layout
cc -std=c11 -Wall -Werror -I"$QUERCUS_INCLUDE" snapshot.c -L"$QUERCUS_LIB" -lquercus_engine -o artifacts/snapshot
artifacts/snapshot
dotnet publish -c Release -r linux-x64 -p:PublishAotUsingRuntimePack=true \
    -p:NETCoreSdkRuntimeIdentifier=linux-x64 -o artifacts/aot
artifacts/aot/Oak.SdkTests --layout > artifacts/managed.txt
cmp artifacts/offsets.txt artifacts/managed.txt
fixture="artifacts/解码 🎬.mkv"
ffmpeg -nostdin -v error -f lavfi -i "nullsrc=s=64x32:r=30,format=gbrp10le,geq=r='X+N*24+80':g='Y':b='X'" \
    -frames:v 3 -c:v ffv1 -color_range pc -colorspace rgb -y artifacts/raw.mkv
ffmpeg -nostdin -v error -i artifacts/raw.mkv -c copy -color_primaries bt2020 -color_trc smpte2084 -y "$fixture"
ffmpeg -nostdin -v error -i "$fixture" -stream_loop 1 -i "$fixture" -map 0:v:0 -map 1:v:0 -c copy -y artifacts/multivideo.mkv
timeout 35 artifacts/aot/Oak.SdkTests "$fixture" artifacts/multivideo.mkv
ffmpeg -v error -nostdin -f lavfi -i "nullsrc=s=64x32:r=30,format=gbrp10le,geq=r='X+N*24+480':g='Y':b='X'" \
    -frames:v 3 -c:v ffv1 -color_range pc -colorspace rgb -color_primaries bt2020 -color_trc smpte2084 -y artifacts/other.mkv
ffmpeg -nostdin -v error -f lavfi -i "nullsrc=s=64x32:r=30,format=gbrp,geq=r='X*4':g='96':b='224-X*2'" \
    -frames:v 3 -c:v ffv1 -color_range pc -colorspace rgb -color_primaries bt709 -color_trc bt709 -y artifacts/sdr.mkv
for spec in smpte2084:594 arib-std-b67:767; do
    code=${spec#*:}
    ffmpeg -nostdin -v error -f lavfi -i "nullsrc=s=64x32:r=30,format=gbrp10le,geq=r=$code:g=$code:b=$code" \
        -frames:v 1 -c:v ffv1 -color_range pc -colorspace rgb -y artifacts/neutral.mkv
    ffmpeg -nostdin -v error -i artifacts/neutral.mkv -c copy -color_primaries bt2020 -color_trc "${spec%:*}" -y "artifacts/white$code.mkv"
done
timeout 35 artifacts/aot/Oak.SdkTests --sdr artifacts/sdr.mkv "$fixture" artifacts/white594.mkv artifacts/white767.mkv
timeout 35 artifacts/aot/Oak.SdkTests --angles "$fixture" artifacts/other.mkv
bash bin-routing.sh artifacts/aot/Oak.SdkTests
bash stills.sh artifacts/aot/Oak.SdkTests
make_angle() {
    ffmpeg -nostdin -v error -f lavfi -i "color=$1:s=64x32:r=30:d=1" \
        -f lavfi -i "sine=frequency=$2:sample_rate=48000:duration=1" \
        -ac 2 -c:a pcm_s16le -c:v ffv1 -y "artifacts/$3.mkv"
}
make_angle red 440 tone
make_angle blue 880 blue
timeout 35 artifacts/aot/Oak.SdkTests --track-mixer artifacts/tone.mkv
OAK_TRANSITION_EXPORT="$PWD/artifacts/transition.mp4" timeout 35 artifacts/aot/Oak.SdkTests --afv artifacts/tone.mkv artifacts/blue.mkv
python3 - <<'PYTHON'
import subprocess
rgb = subprocess.check_output(["ffmpeg", "-v", "error", "-i", "artifacts/transition.mp4",
    "-vf", "scale=1:1", "-pix_fmt", "rgb24", "-f", "rawvideo", "-"])
assert len(rgb) == 24 * 3 and min(rgb[36:39]) > 210 and max(rgb[1:3]) < 100, list(rgb)
print("TRANSITION_EXPORT_OK")
PYTHON
if [[ -n ${OAK_TEST_OFX:-} ]]; then
    : "${OFX_PLUGIN_PATH:?Missing test plugin directory}"
    if [[ ${OAK_TEST_OVERLAY:-} == 1 ]]; then
        export QUERCUS_TEST_PLUGIN_INTERACT_MARKER="$PWD/artifacts/overlay.log"
        : > "$QUERCUS_TEST_PLUGIN_INTERACT_MARKER"
    fi
    timeout 45 artifacts/aot/Oak.SdkTests --ofx "$QUERCUS_LIB/quercus-worker"
    if [[ ${OAK_TEST_OVERLAY:-} == 1 ]]; then
        grep -Fx 'pen_down vp=12,120 canon=6,60 pressure=1' artifacts/overlay.log
        grep -Fx 'pen_up vp=16,118 canon=8,59 pressure=0' artifacts/overlay.log
        grep -Fx 'key_up sym=97 str=a' artifacts/overlay.log
        unset QUERCUS_TEST_PLUGIN_INTERACT_MARKER
    fi
fi
if [[ ${OAK_TEST_SHADERTOY:-} == 1 ]]; then
    log=artifacts/shadertoy.log
    QUERCUS_OFX_GL=1 QUERCUS_OFX_GL_TRACE=1 timeout 60 artifacts/aot/Oak.SdkTests \
        --shadertoy "$QUERCUS_LIB/quercus-worker" 2>&1 | tee "$log"
    grep -Fxq '[ofx-gl] EGL compatibility=true' "$log"
    [[ $(grep -Fxc '[ofx-gl] readback complete: net.sf.openfx.Shadertoy' "$log") -ge 2 ]]
    echo SHADERTOY_GL_OK
fi
bash export-test.sh
