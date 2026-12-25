"""Run inside smoke.sh's disposable Linux desktop with a NativeAOT editor."""
import os
from pathlib import Path
import signal
import subprocess
import time


def wait_for(check):
    for _ in range(300):
        result = check()
        if result:
            return result
        time.sleep(0.05)
    raise TimeoutError("Oak startup recovery")


def monitor(pid):
    for children in Path(f"/proc/{pid}/task").glob("*/children"):
        try:
            for child in children.read_text().split():
                if b"--startup-monitor" in Path(f"/proc/{child}/cmdline").read_bytes().split(b"\0"):
                    return int(child)
        except FileNotFoundError:
            continue
    return None


def log(pid):
    root = Path(os.environ["XDG_STATE_HOME"]) / "oak" / "logs"
    return "".join(file.read_text(errors="replace") for file in root.glob(f"oak-*-{pid}.log"))


def launch(args):
    # Isolate legacy home-directory migration as well as smoke.sh XDG paths.
    home = Path(os.environ["runtime"]) / "recovery-home"
    home.mkdir(exist_ok=True)
    return subprocess.Popen([os.environ["editor"], *args], stdin=subprocess.DEVNULL, env={**os.environ, "HOME": str(home)})


for mode in ([], ["--ofx-worker"]):
    parent = launch(mode)
    try:
        watcher = wait_for(lambda: monitor(parent.pid))
        # Keep a pidfd so cleanup cannot target another process if the dialog exits.
        pidfd = os.pidfd_open(watcher)
        wait_for(lambda: "Oak starting" in log(parent.pid))
    finally:
        parent.kill()
        parent.wait()
    try:
        wait_for(lambda: "step=recovery dialog visible" in log(watcher))
        assert f"previousPid={parent.pid} worker={bool(mode)}" in log(watcher)
    finally:
        try:
            signal.pidfd_send_signal(pidfd, signal.SIGTERM)
        finally:
            os.close(pidfd)

for mode in ("--safe-mode", "--ofx-worker"):
    parent = launch([mode])
    try:
        wait_for(lambda: "step=workspace ready" in log(parent.pid))
        wait_for(lambda: not monitor(parent.pid))
        assert "[Debug]" in log(parent.pid)
        assert ("step=register plugins" in log(parent.pid)) == (mode == "--ofx-worker")
    finally:
        parent.terminate()
        parent.wait()

print("STARTUP_RECOVERY_OK")
