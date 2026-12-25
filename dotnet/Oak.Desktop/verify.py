"""Run the NativeAOT editor against the local Quercus build on a real desktop."""
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

publish, sdk = (Path(p).resolve(strict=True) for p in sys.argv[1:])
windows = sys.platform == "win32"
suffix = ".exe" if windows else ""
library = "quercus_engine.dll" if windows else "libquercus_engine.dylib"
for name in [library, "quercus-worker" + suffix]:
    shutil.copy2(sdk / name, publish / name)
program = publish / ("oak-editor" + suffix)
if windows:
    import struct

    binary = program.read_bytes()
    pe = struct.unpack_from("<I", binary, 0x3C)[0]
    # IMAGE_OPTIONAL_HEADER.Subsystem follows the 24-byte PE signature and file header.
    if struct.unpack_from("<H", binary, pe + 24 + 68)[0] != 2:
        raise RuntimeError("Expected a Windows GUI executable without a console")
    icon = (Path(__file__).resolve().parents[2] / "assets/appicon/icon.ico").read_bytes()
    # The compiler copies each ICO image payload into a separate RT_ICON resource.
    for index in range(struct.unpack_from("<H", icon, 4)[0]):
        size, offset = struct.unpack_from("<II", icon, 6 + 16 * index + 8)
        if icon[offset:offset + size] not in binary:
            raise RuntimeError(f"Missing Oak executable icon image {index}")
if (publish / "oak-editor.dll").exists() or (publish / "coreclr.dll").exists():
    raise RuntimeError("Expected NativeAOT output")
# Create the database in a short-lived process so the SQLite connection
# cache has been closed before testing the editor, including on Windows.
fixture = """
import ctypes as c
import os, sys
if os.name == 'nt':
    for folder in os.environ['PATH'].split(os.pathsep):
        if os.path.isabs(folder) and os.path.isdir(folder) and os.path.isfile(os.path.join(folder, 'avcodec-62.dll')):
            ffmpeg = os.add_dll_directory(folder)
            break
lib = c.CDLL(sys.argv[1])
create = lib.quercus_storage_library_create
create.argtypes = [c.c_char_p, c.c_size_t, c.c_char_p, c.c_size_t, c.c_void_p, c.c_size_t]
create.restype = c.c_int
uri = ("quercusdb+sqlite://" + sys.argv[2]).encode()
name = "项目 🎬".encode()
key = c.create_string_buffer(128)
if not 0 < create(uri, len(uri), name, len(name), key, len(key)) < len(key):
    raise RuntimeError("Could not initialize project library")
"""
with tempfile.TemporaryDirectory() as folder:
    root = Path(folder).resolve()
    env = dict(os.environ, DOTNET_ROOT=str(publish / "no-runtime"), OAK_SMOKE_STATE=str(root / "state"),
               TEMP=str(root), TMP=str(root), TMPDIR=str(root), PYTHONUTF8="1")
    subprocess.run([sys.executable, "-c", fixture, publish / library, root / "项目库.db"],
                   env=env, check=True, timeout=45)
    # Exercise the normal desktop entry point without opening a user library.
    quiet = subprocess.run([program, "--opp-read"], env=dict(env, OAK_LOG_LEVEL="Info"),
                           capture_output=True, timeout=30)
    if quiet.returncode != 64 or quiet.stdout or quiet.stderr:
        raise RuntimeError(f"Unexpected desktop console output or exit code: {quiet!r}")
    logs = (Path(os.environ["LOCALAPPDATA"]) / "Oak" / "Logs" if windows
            else Path.home() / "Library" / "Logs" / "Oak")
    if not any("[Error] Expected --opp-read" in path.read_text(encoding="utf-8")
               for path in logs.glob("oak-*.log")):
        raise RuntimeError("Missing desktop argument diagnostic in the daily log")
    for case, marker in [("surface", "DESKTOP_SURFACE_OK"), ("welcome", "DESKTOP_SDR_OK"),
                         ("captions", "CAPTIONS_OK"), ("library-live", "LIBRARY_LIVE_OK"),
                         ("library-close", "LIBRARY_CLOSE_OK")]:
        result = subprocess.run([program, "--smoke", case], env=env, timeout=120,
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        sys.stdout.buffer.write(result.stdout)
        result.check_returncode()
        if marker.encode() not in result.stdout or b"OAK_EDITOR_OK" not in result.stdout:
            raise RuntimeError(f"Missing {case} result")
