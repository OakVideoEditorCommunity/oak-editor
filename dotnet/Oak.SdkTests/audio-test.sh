#!/usr/bin/env bash
# Use a private PipeWire server with no hardware discovery and one synthetic sink.
set -euo pipefail
# --dual-av takes two full-resolution sources with audio, each at least 30s long.
if [[ ${1:-} == --dual-av ]]; then
    : "${OAK_INPUT_DIR:?Set OAK_INPUT_DIR to the folder containing 1.mov and 2.mov}"
    OAK_INPUT_DIR=$(realpath -e "$OAK_INPUT_DIR")
    export OAK_INPUT_DIR
    test -r "$OAK_INPUT_DIR/1.mov" && test -r "$OAK_INPUT_DIR/2.mov" || exit 1
fi
if [[ ${1:-} == --multitrack ]]; then
    : "${OAK_INPUT_DIR:?Set OAK_INPUT_DIR to the six 30-second UHD streams}"
    OAK_INPUT_DIR=$(realpath -e "$OAK_INPUT_DIR")
    export OAK_INPUT_DIR
    # Reading past EOF repeatedly seeks back into the final GOP. That
    # measures decoder recovery, not continuous multitrack presentation.
    for i in {1..6}; do
        rate=30
        if (( i > 4 )); then rate=60; fi
        src="$OAK_INPUT_DIR/$i.mp4"
        ffprobe -v error -select_streams v:0 -show_entries stream=width,height,avg_frame_rate,duration \
            -of default=noprint_wrappers=1 "$src" | awk -F= -v rate="$rate" '
            { v[$1]=$2 }
            END { exit !(v["width"] == 3840 && v["height"] == 2160 &&
                v["duration"]+0 >= 30 && v["avg_frame_rate"] == rate "/1") }' || {
            echo "Expected at least 30 seconds of 3840x2160 at $rate fps in $src" >&2
            exit 1
        }
    done
fi
cd "$(dirname "$0")"
runtime=$(mktemp -d)
trap 'rm -rf -- "$runtime"' EXIT
export XDG_RUNTIME_DIR="$runtime" PIPEWIRE_RUNTIME_DIR="$runtime" XDG_CONFIG_HOME="$runtime/config"
export XDG_DATA_HOME="$runtime/data" XDG_STATE_HOME="$runtime/state" XDG_CACHE_HOME="$runtime/cache"
export ALSA_CONFIG_PATH="$runtime/asound.conf" PIPEWIRE_REMOTE=pipewire-0
mkdir -p "$XDG_CONFIG_HOME/pipewire/pipewire.conf.d" artifacts
echo 'pcm.!default { type pipewire }' >"$ALSA_CONFIG_PATH"
cat >"$XDG_CONFIG_HOME/pipewire/pipewire.conf.d/test.conf" <<'CONF'
context.objects = [
    { factory = adapter args = {
        factory.name = support.null-audio-sink
        node.name = oak-test
        media.class = Audio/Sink
        audio.position = [ FL FR ]
    } }
]
CONF
ffmpeg -v error -nostdin -f lavfi -i color=red:s=64x32:r=30:d=1 -f lavfi -i 'sine=frequency=440:sample_rate=48000:duration=1' -ac 2 -c:a pcm_s16le -c:v ffv1 -y artifacts/tone.mkv
ffmpeg -v error -nostdin -f lavfi -i 'sine=frequency=880:sample_rate=48000:duration=1' -ac 2 -c:a pcm_s16le -y artifacts/tone.wav
# Do not activate desktop services (portal, wallet) on the temporary bus.
dbus-run-session --config-file="$PWD/../test-bus.conf" -- bash -euo pipefail -s -- "$@" <<'SESSION'
cleanup() {
    for pid in ${kwin:-} ${record:-} ${policy:-} ${server:-}; do
        kill "$pid" 2>/dev/null || true
        wait "$pid" || true
    done
}
trap cleanup EXIT
pipewire >artifacts/pipewire.log 2>&1 &
server=$!
for i in {1..80}; do
    if [[ -S "$XDG_RUNTIME_DIR/pipewire-0" ]]; then break; fi
    sleep .05
done
test -S "$XDG_RUNTIME_DIR/pipewire-0"
wireplumber -p policy >artifacts/wireplumber.log 2>&1 &
policy=$!
sleep .5
pw-dump | python3 -c 'import sys,json
sinks = [n["info"]["props"]["node.name"] for n in json.load(sys.stdin) if n["type"] == "PipeWire:Interface:Node" and n["info"]["props"].get("media.class") == "Audio/Sink"]
if sinks != ["oak-test"]: raise SystemExit(sinks)'
pw-record -P "{ stream.capture.sink = true }" --target oak-test --rate 48000 --channels 2 --format s16 "$XDG_RUNTIME_DIR/monitor.wav" >artifacts/record.log 2>&1 &
record=$!
sleep .3
if [[ ${1:-} == --editor || ${1:-} == --cameras || ${1:-} == --multitrack || ${1:-} == --dual-av ]]; then
    unset DISPLAY WAYLAND_SOCKET SESSION_MANAGER
    export WAYLAND_DISPLAY=oak-playback-test
    kwin_wayland --virtual --width 1600 --height 1000 --output-count 1 --socket "$WAYLAND_DISPLAY" \
        --no-lockscreen --no-global-shortcuts --no-kactivities >artifacts/audio-kwin.log 2>&1 &
    kwin=$!
    for i in {1..100}; do
        if [[ -S "$XDG_RUNTIME_DIR/$WAYLAND_DISPLAY" ]]; then break; fi
        sleep .05
    done
    test -S "$XDG_RUNTIME_DIR/$WAYLAND_DISPLAY"
    if [[ $1 == --dual-av ]]; then
        TRACKS=2 OAK_TEST_DUAL_AV=1 OAK_TEST_OUTPUT=private LC_ALL=en_US.UTF-8 \
            timeout 75 "${2:-../Oak.Editor/artifacts/aot/oak-editor}" --smoke multitrack | tee artifacts/dual-av.log
        grep -qx DUAL_AV_OK artifacts/dual-av.log
        grep -qx OAK_EDITOR_OK artifacts/dual-av.log
        exit 0
    fi
    if [[ $1 == --multitrack ]]; then
        for TRACKS in 2 4; do
            export TRACKS
            OAK_TEST_OUTPUT=private LC_ALL=en_US.UTF-8 timeout 75 "${2:-../Oak.Editor/artifacts/aot/oak-editor}" --smoke multitrack
        done
        exit 0
    fi
    if [[ $1 == --cameras ]]; then
        ffmpeg -v error -nostdin -f lavfi -i color=blue:s=64x32:r=30:d=1 -i artifacts/tone.wav -c:v ffv1 -c:a copy -y artifacts/blue.mkv
        export OAK_CAMERA_LEFT="$PWD/artifacts/tone.mkv" OAK_CAMERA_RIGHT="$PWD/artifacts/blue.mkv"
        OAK_TEST_OUTPUT=private LC_ALL=en_US.UTF-8 timeout 30 "${2:-../Oak.Editor/artifacts/aot/oak-editor}" --smoke cameras >artifacts/camera.log 2>&1 || { tail -20 artifacts/camera.log; exit 1; }
        grep '^CAMERA_PLAYBACK_OK' artifacts/camera.log
        grep '^OAK_EDITOR_OK' artifacts/camera.log
        threshold=39000
    else
        OAK_TEST_OUTPUT=private LC_ALL=en_US.UTF-8 timeout 30 "${2:-../Oak.Editor/artifacts/aot/oak-editor}" --smoke "$PWD/artifacts/tone.mkv" >artifacts/av.log 2>&1 || { tail -20 artifacts/av.log; exit 1; }
        grep '^AV_FEEDBACK' artifacts/av.log
        grep '^PLAYBACK_OK' artifacts/av.log
        grep '^OAK_EDITOR_OK' artifacts/av.log
        threshold=87500
    fi
else
    timeout 15 "${1:-artifacts/aot/Oak.SdkTests}" --peaks artifacts/tone.wav
    OAK_TEST_OUTPUT=private timeout 15 "${1:-artifacts/aot/Oak.SdkTests}" --audio artifacts/tone.mkv
    threshold=8000
fi
sleep .4
kill -INT "$record"
wait "$record" || true
unset record
python3 - "$XDG_RUNTIME_DIR/monitor.wav" "$threshold" <<'PY'
import array,sys,wave
with wave.open(sys.argv[1]) as wav:
    samples = array.array("h", wav.readframes(wav.getnframes()))[::2]
if sum(abs(x)>100 for x in samples) < int(sys.argv[2]):
    raise SystemExit("No sustained audio on monitor")
if int(sys.argv[2]) > 8000:
    # Count zero crossings in 50 ms windows. Require both the linked
    # sequence (440 Hz) and the audio-only source (880 Hz) on the sink.
    windows = [samples[i:i+2400] for i in range(0, len(samples), 2400)]
    cycles = [sum(a <= 0 < b for a,b in zip(w, w[1:])) for w in windows]
    if any(n > 0 for n in cycles[-4:]):
        raise SystemExit("Audio tail after shutdown")
    if int(sys.argv[2]) == 39000:
        def matches(window, hz):
            # Half a window of 880 Hz also has 22 crossings. Require the
            # expected period as well as a sustained tone across the window.
            edges = [i for i,(a,b) in enumerate(zip(window, window[1:])) if a <= 0 < b]
            return abs(len(edges) - hz // 20) <= 1 and all(
                abs((b - a) - 48000 / hz) <= 1.5 for a,b in zip(edges, edges[1:]))

        import math
        def tone(hz, n):
            return [round(3000 * math.sin(2 * math.pi * hz * i / 48000)) for i in range(n)]
        for hz in (440, 880):
            if not matches(tone(hz, 2400), hz) or matches(tone(hz, 2400), 1320 - hz):
                raise SystemExit("Tone classification regression")
        half = tone(880, 1200)
        if matches(half + [0]*1200, 440) or matches([0]*1200 + half, 440):
            raise SystemExit("Partial high tone misclassified as a low tone")
        low = [i for i,w in enumerate(windows) if matches(w, 440)]
        high = [i for i,w in enumerate(windows) if matches(w, 880)]
        if len(low) < 4 or len(high) < 8 or max(low) >= min(high):
            raise SystemExit(f"Missing AFV transition: {cycles}")
        print(f"PASS: camera audio followed switch, 440 Hz windows={len(low)}, 880 Hz windows={len(high)}")
        sys.exit(0)
    first = next(i for i,n in enumerate(cycles) if 21 <= n <= 23)
    if not any(cycles[i:i+3] == [0,0,0] for i in range(first+1, first+10)):
        raise SystemExit(f"Missing pause after source playback: {cycles}")
    # The second 880 Hz burst switches to the 440 Hz sequence with
    # >0.4 s queued. The third is interrupted by an actual window close.
    from itertools import groupby
    import re
    bursts = [len(list(group)) for tone,group in groupby(cycles, lambda n: 43 <= n <= 45) if tone]
    bursts = [n for n in bursts if n >= 2]
    if len(bursts) != 3 or bursts[0] < 15 or max(bursts[1:]) > 7:
        raise SystemExit(f"Unexpected WAV bursts: {bursts} ({cycles})")
    close = int(re.search(r"^CLOSE_FRAME=(\d+)", open("artifacts/av.log").read(), re.M)[1])
    print(f"WAV windows={bursts} close frame={close} (50 ms windows)")
    for frequency in (440, 880):
        if sum(abs(n - frequency / 20) <= 1 for n in cycles) < 15:
            raise SystemExit(f"Missing sustained {frequency} Hz playback: {cycles}")
print("PASS: private output captured on PipeWire monitor")
PY
if [[ $threshold == 8000 ]]; then
    (sleep .35; pw-play --target oak-test artifacts/tone.wav) &
    player=$!
    OAK_TEST_OUTPUT=private PIPEWIRE_PROPS='{ stream.capture.sink = true target.object = oak-test }' \
        timeout 10 "${1:-artifacts/aot/Oak.SdkTests}" --capture "$XDG_RUNTIME_DIR/take.wav"
    wait "$player"
    python3 - "$XDG_RUNTIME_DIR/take.wav" <<'PY'
import array, sys, wave
with wave.open(sys.argv[1]) as w:
    assert w.getnchannels() == 1 and w.getsampwidth() == 2
    data = array.array("h", w.readframes(w.getnframes()))
    size = w.getframerate() // 10
    tones = [sum(a <= 0 < b for a, b in zip(data[i:i+size], data[i+1:i+size+1]))
             for i in range(0, len(data), size)]
    assert sum(87 <= n <= 89 for n in tones) >= 7, tones
PY
fi
if [[ $threshold == 87500 && ${OAK_TEST_UHD:-0} == 1 ]]; then
    ffmpeg -v error -nostdin -f lavfi -i testsrc2=s=3840x2160:r=30:d=1 -i artifacts/tone.wav \
        -c:v libx264 -preset ultrafast -threads 4 -crf 15 -c:a copy -y "$XDG_RUNTIME_DIR/uhd.mkv"
    OAK_TEST_OUTPUT=private OAK_UHD="$XDG_RUNTIME_DIR/uhd.mkv" timeout 90 \
        "${2:-../Oak.Editor/artifacts/aot/oak-editor}" --smoke uhd >artifacts/uhd.log 2>&1 || { tail -25 artifacts/uhd.log; exit 1; }
    grep '^UHD_RECOVERY_OK' artifacts/uhd.log
fi
SESSION
