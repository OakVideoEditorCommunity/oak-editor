#!/usr/bin/env bash
set -euo pipefail
ffmpeg -v error -nostdin -f lavfi -i 'sine=frequency=440:sample_rate=48000:duration=1' -y artifacts/mono.wav
ffmpeg -v error -nostdin -f lavfi -i 'aevalsrc=0.1*sin(440*2*PI*t)|0.2*sin(880*2*PI*t):s=48000:d=1' -y artifacts/stereo.wav
ffmpeg -nostdin -v error -f lavfi -i color=blue:s=128x72:r=30:d=1 -i artifacts/stereo.wav -c:v ffv1 -c:a copy -y artifacts/av-bin.mkv
ffmpeg -nostdin -v error -f lavfi -i "aevalsrc=0|0|0|0|0|0.2*sin(440*2*PI*t):c=5.1:s=48000:d=1" -y artifacts/surround.wav
# Two recordings of the same sound; the second starts 15 frames later.
ffmpeg -nostdin -v error -f lavfi -i 'aevalsrc=sin(2*PI*440*t)*(0.5+0.4*sin(39.42*floor(t*20)^2)):s=48000:d=10' -y artifacts/sync.wav
for i in 0 1; do
    ffmpeg -nostdin -v error -f lavfi -i color=green:s=96x64:r=30:d=9 -ss "0.$((5*i))" -i artifacts/sync.wav \
        -t 9 -timecode "01:00:00:$(printf %02d $((15*i)))" -c:v mpeg4 -c:a pcm_s16le -y "artifacts/sync$i.mov"
done
# A camera with a silent first microphone must fall back to the live microphone.
ffmpeg -nostdin -v error -i artifacts/sync1.mov -f lavfi -i anullsrc=r=48000:cl=mono -t 9 \
    -map 0:v -map 1:a -map 0:a -c:v copy -c:a pcm_s16le -timecode 01:00:00:15 -y artifacts/dual.mov
# Each recording encodes camera and source second as luma and tone frequency.
for i in 0 1; do
    ffmpeg -nostdin -v error -f lavfi -i "nullsrc=s=96x64:r=30:d=6,geq=lum='40+25*floor(N/30)+15*$i':cb=128:cr=128" \
        -f lavfi -i "aevalsrc=0.25*sin(2*PI*(300+100*floor(t)+50*$i)*t):s=48000:d=6" \
        -c:v ffv1 -c:a pcm_s16le -y "artifacts/angle$i.mkv"
done
rm -f artifacts/graded-camera.mp4 artifacts/log.mp4 artifacts/linear.mp4 artifacts/routed.wav artifacts/before-light.mp4 artifacts/after-light.mp4
timeout 30 "$1" --folder-import "$PWD/artifacts/mono.wav"
timeout 30 "$1" --folder-import "$PWD/artifacts/av-bin.mkv"
timeout 30 "$1" --bin-removal "$PWD/artifacts/av-bin.mkv"
timeout 90 "$1" --bin-routing "$PWD/artifacts/mono.wav" "$PWD/artifacts/stereo.wav" "$PWD/artifacts/routed.wav"
ffmpeg -nostdin -v error -i artifacts/routed.wav -f f32le - | python3 -c '
import array,sys
s=array.array("f",sys.stdin.buffer.read())
assert len(s)==96000 and max(s)>.02 and max(abs(l*.5+r) for l,r in zip(s[::2],s[1::2]))<.0002
print("ROUTED_WAVE_OK")'
python3 - <<'PYLIGHT'
import statistics, subprocess
with open("artifacts/graded-camera.txt") as expected:
    for when, line in zip(("2.25", "3.25"), expected, strict=True):
        raw = subprocess.check_output(["ffmpeg","-nostdin","-v","error","-ss",when,"-i","artifacts/graded-camera.mp4","-frames:v","1","-f","rawvideo","-pix_fmt","rgb24","-"])
        actual = statistics.mean(raw[1::3])
        assert abs(actual - float(line)*255) < 6, (when, actual, line)
        print("CAMERA_GRADE_EXPORT", when, actual)
def green(name):
    raw = subprocess.check_output(["ffmpeg","-nostdin","-v","error","-i","artifacts/"+name+".mp4","-frames:v","1","-f","rawvideo","-pix_fmt","rgb24","-"])
    return statistics.mean(raw[1::3])
before, after = green("before-light"), green("after-light")
linear, log = green("linear"), green("log")
assert linear < before - 20 and log > before + 20
print("GRADE_EXPORT", before, linear, log)
print("LIGHT_EXPORT", before, after)
assert 0 < after < before - 10
PYLIGHT
