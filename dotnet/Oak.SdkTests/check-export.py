"""Decode the SDK's frozen one-second export and check its contents."""
import array
import json
import pathlib
import subprocess
import sys

base = pathlib.Path(sys.argv[1])
video = str(base) + ".mp4"
audio = str(base) + ".wav"


def probe(file):
    raw = subprocess.check_output(["ffprobe", "-v", "error", "-show_streams", "-of", "json", file])
    return {s["codec_type"]: s for s in json.loads(raw)["streams"]}


def decode(file, *args):
    return subprocess.check_output(["ffmpeg", "-nostdin", "-v", "error", "-i", file, *args, "-"])


if sys.argv[2:] == ["--exchange"]:
    for extension in (".otio.mp4", ".fcpxml.mp4"):
        file = str(base) + extension
        track = probe(file)["video"]
        assert (track["width"], track["height"], track["avg_frame_rate"]) == (640, 360, "30/1")
        size = 640 * 360 * 3
        frames = decode(file, "-pix_fmt", "rgb24", "-f", "rawvideo")
        assert len(frames) == 30 * size
        assert max(frames[:5 * size]) < 20
        for i in range(5, 30):
            r, g, b = frames[i * size:i * size + 3]
            assert r > 190 and max(g, b) < 40, (file, i, r, g, b)
    print("EXCHANGE_CONTENT_OK")
    sys.exit(0)


for suffix, video_codec, audio_codec in [
    ("-Hevc.mp4", "hevc", "aac"), ("-H264Mkv.mkv", "h264", "aac"),
    ("-M4a.m4a", None, "aac"), ("-Flac.flac", None, "flac"),
]:
    file = str(base) + suffix
    streams = probe(file)
    assert streams["audio"]["codec_name"] == audio_codec, streams
    samples = decode(file, "-vn", "-ac", "1", "-ar", "48000", "-f", "s16le")
    assert 47000 <= len(samples) // 2 <= 50000 and any(samples), suffix
    if video_codec:
        assert streams["video"]["codec_name"] == video_codec
        assert len(decode(file, "-an", "-pix_fmt", "rgb24", "-f", "rawvideo")) == 640 * 360 * 3 * 30
    else:
        assert "video" not in streams
print("EXPORT_FORMATS_OK")


# Source frames 6..17. Both streams start at zero in the delivered file.
for suffix, expected in [("-cut.mp4", {"video", "audio"}), ("-mute.mp4", {"video"})]:
    streams = probe(str(base) + suffix)
    assert set(streams) == expected
    assert int(streams["video"]["nb_frames"]) == 12
    for stream in streams.values():
        assert abs(float(stream["start_time"])) < .001, stream
        assert abs(float(stream["duration"]) - .4) < .025, stream

# Read native luma values before RGB conversion. Sample one point per
# constant block so compression artifacts at edges do not inflate the count.
ramp = array.array("H", decode(str(base) + "-ramp.mov", "-an", "-frames:v", "1",
                              "-pix_fmt", "yuv422p10le", "-f", "rawvideo"))
if sys.byteorder == "big":
    ramp.byteswap()
levels = ramp[4096 * 16 + 4:4096 * 17:8]
print("ProRes luma", len(set(levels)), min(levels), max(levels))
assert len(levels) == 512 and len(set(levels)) > 300
assert all(a <= b + 2 for a, b in zip(levels, levels[1:]))
assert levels[-1] - levels[0] > 700

streams = probe(video)
assert streams["video"]["codec_name"] == "h264"
assert streams["audio"]["codec_name"] == "aac"
assert probe(audio)["audio"]["codec_name"] == "pcm_s16le"
assert (streams["video"]["width"], streams["video"]["height"]) == (640, 360)
assert streams["video"]["avg_frame_rate"] == "30/1"
for track in (streams["audio"], probe(audio)["audio"]):
    assert track["sample_rate"] == "48000" and track["channels"] == 2
frame = 640 * 360 * 3
# The caption ends at source frame 15, nine frames after the in point.
cut = decode(str(base) + "-cut.mp4", "-an", "-pix_fmt", "rgb24", "-f", "rawvideo")
assert len(cut) == 12 * frame
for i in range(12):
    green = cut[i * frame + 1:(i + 1) * frame:3]
    assert (sum(g > 180 for g in green) > 60) == (i < 9), ("caption timing", i)
master = str(base) + ".mov"
mov = probe(master)
assert mov["video"]["codec_name"] == "prores"
assert mov["video"]["pix_fmt"] == "yuv422p10le"
assert mov["video"]["avg_frame_rate"] == "30/1"
assert (mov["video"]["width"], mov["video"]["height"]) == (640, 360)
assert mov["audio"]["codec_name"] == "pcm_s16le"
assert mov["audio"]["sample_rate"] == "48000" and mov["audio"]["channels"] == 2
for file in (video, master):
    data = decode(file, "-pix_fmt", "rgb24", "-f", "rawvideo")
    assert len(data) == 30 * frame
    for i in range(30):
        rgb = data[i * frame:(i + 1) * frame]
        assert rgb[0] > 190 and rgb[1] < 40 and rgb[2] < 40
        white = sum(g > 180 for g in rgb[1::3])
        assert (white > 60 if i < 15 or 20 <= i < 25 else white == 0), (i, white)

clean = decode(str(base) + "-clean.mp4", "-pix_fmt", "rgb24", "-f", "rawvideo")
assert len(clean) == 30 * frame
for i in range(30):
    green = clean[i * frame + 1:(i + 1) * frame:3]
    if 20 <= i < 25:
        assert sum(g > 180 for g in green) > 60, ("missing title", i)
    else:
        assert max(green) < 60, ("unexpected caption", i)

proxy_video = str(base) + "-proxy.mp4"
original = decode(proxy_video, "-pix_fmt", "rgb24", "-f", "rawvideo")
assert len(original) == 30 * frame
for i in range(30):
    r, g, b = original[i * frame:i * frame + 3]
    assert r > 190 and max(g, b) < 40, ("proxy leaked into export", i, r, g, b)

for file in (master, video, audio, proxy_video, str(base) + "-proxy.wav"):
    samples = array.array("f", decode(file, "-vn", "-ac", "1", "-ar", "48000", "-f", "f32le"))
    if sys.byteorder == "big":
        samples.byteswap()
    assert 48000 <= len(samples) < 49024 and max(samples) > .04
    crossings = sum(a <= 0 < b for a, b in zip(samples[4800:43200], samples[4801:43201]))
    assert abs(crossings - 352) < 3, crossings
    for start in range(0, 48000, 4800):
        window = samples[start:start + 4800]
        cycles = sum(a <= 0 < b for a, b in zip(window, window[1:]))
        assert abs(cycles - 44) < 3, (file, start, cycles)
assert not list(base.parent.glob(".oak-export-*"))
print("EXPORT_CONTENT_OK")
