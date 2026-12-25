"""Exercise import, track editing and replacement of open files on Windows."""
from pathlib import Path
import os
import subprocess
import sys
import tempfile

program = Path(sys.argv[1]).resolve(strict=True) / "oak-editor.exe"
with tempfile.TemporaryDirectory() as directory:
    root = Path(directory)
    tone = root / "tone.mkv"
    silent = root / "silent.mkv"
    subprocess.run(["ffmpeg", "-nostdin", "-v", "error", "-f", "lavfi", "-i",
                    "color=red:s=64x32:r=30:d=1", "-f", "lavfi", "-i",
                    "sine=frequency=440:sample_rate=48000:duration=1",
                    "-ac", "2", "-c:a", "pcm_s16le", "-c:v", "ffv1", tone],
                   timeout=30, check=True)
    subprocess.run(["ffmpeg", "-nostdin", "-v", "error", "-i", tone, "-an",
                    "-c:v", "copy", silent], timeout=30, check=True)
    env = dict(os.environ, OAK_LINKED_MEDIA=str(tone), OAK_CAMERA_LEFT=str(silent),
               XDG_CACHE_HOME=str(root / "cache"), DOTNET_ROOT=str(root / "no-runtime"),
               TEMP=directory, TMP=directory)
    run = subprocess.run([program, "--smoke", "tracks"], env=env, timeout=120,
                         stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    sys.stdout.buffer.write(run.stdout)
    run.check_returncode()
    for marker in (b"AUDIO_PANEL_OK", b"PROXY_CONTROLS_OK", b"TRACKS_OK", b"OAK_EDITOR_OK"):
        if marker not in run.stdout:
            raise RuntimeError(f"Missing {marker!r}")
