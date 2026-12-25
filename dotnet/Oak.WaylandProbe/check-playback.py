"""Require compositor evidence for every phase, including after recovery."""
import pathlib
import re
import sys

mode, path, fps, duration = sys.argv[1:]
log = pathlib.Path(path).read_text()
rate = int(fps)


def require(condition, message):
    if not condition:
        raise SystemExit(message)


sessions = 2 if mode == "reconnect" else 1
results = re.findall(r"end frames=(\d+) presented=(\d+) .* opens=(\d+) closes=(\d+)", log)
require(len(results) == 1, "Missing final report")
frames, shown, opens, closes = map(int, results[0])
require(opens == closes == sessions, "Incorrect surface lifetime")
require(log.count("depth=10 pq=1") == sessions, "Missing HDR10 swapchain")
require("still attached" not in log, "Leaked Wayland resources")
require(shown >= rate * int(duration) * (.80 if sessions == 2 else .94), "Low presentation rate")
require(shown >= frames * .97, "Too many dropped frames")
counts = re.findall(r"feedback requested=\d+ presented=(\d+)", log)
require(len(counts) == sessions and all(int(n) >= rate for n in counts), "No sustained presentation")
if mode == "busy":
    draws = re.findall(r"busy_draws=(\d+)", log)
    require(len(draws) == 1 and int(draws[0]) >= rate, "Playback blocked by UI thread")
if mode in ("steady", "stream", "busy"):
    gaps = re.findall(r"feedback requested=.*max_gap_ms=([0-9.]+)", log)
    ages = re.findall(r"final_age_ms=([0-9.]+)", log)
    require(len(gaps) == 1 and float(gaps[0]) <= 100, "Playback stalled for over 100 ms")
    require(len(ages) == 1 and float(ages[0]) <= 250, "No recent presentation at shutdown")
if mode in ("stream", "busy"):
    lag = re.findall(r"max_lag=(\d+)", log)
    require(len(lag) == 1 and int(lag[0]) <= 1, "Decoded content lags by more than one tick")
    decoded, consumed, dropped = map(int, re.search(r"decoded=(\d+) consumed=(\d+) dropped=(\d+)", log).groups())
    require(consumed >= frames - 2 and 0 <= decoded - consumed - dropped <= 5, "Wrong decode or queue count")
if mode == "cross":
    child, parent = re.search(r"get_subsurface\(new id wl_subsurface#\d+, wl_surface#(\d+), wl_surface#(\d+)\)", log).groups()
    outputs = {name: number for number, name in re.findall(r'wl_output#(\d+)\.name\("(Virtual-[01])"\)', log)}
    a, b = outputs["Virtual-0"], outputs["Virtual-1"]
    for surface in (child, parent):
        events = re.findall(rf"wl_surface#{surface}\.(enter|leave)\(wl_output#(\d+)\)", log)
        require(events[:5] == [("enter", a), ("leave", a), ("enter", b), ("leave", b), ("enter", a)],
                f"Missing output transitions for surface {surface}")
    phases = re.split(r"^scale=([\d.]+) frames=\d+", log, flags=re.M)
    require(phases[1::2] == ["1.5", "1"], "Wrong window scaling")
    for phase in phases[::2]:
        require(len(re.findall(r"wp_presentation_feedback#\d+\.presented\(", phase)) >= rate,
                "No presentation during a scale change")
print(f"PASS {mode} {shown}/{frames} frames presented over {sessions} connection(s)")
