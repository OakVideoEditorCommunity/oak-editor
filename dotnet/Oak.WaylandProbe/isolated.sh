#!/usr/bin/env bash
# Start a dedicated D-Bus and virtual KWin, never touch the user's session.
set -euo pipefail
cd "$(dirname "$0")"
exec dbus-run-session --config-file="$PWD/../test-bus.conf" -- bash -euo pipefail -s -- "$@" <<'SESSION'
test -n "$DBUS_SESSION_BUS_ADDRESS"
case ${1:-} in planes|steady|stream|busy|cross|reconnect|close|shutdown) ;; *) exit 2 ;; esac
if [[ $1 == planes || $1 == shutdown ]]; then set -- "$1" xr30; else
[[ ${2:-} =~ ^(30|60)$ && ${3:-60} =~ ^[1-9][0-9]{0,3}$ ]]
fi
export LC_ALL=C
unset DISPLAY WAYLAND_SOCKET SESSION_MANAGER
runtime=$(mktemp -d)
export XDG_RUNTIME_DIR="$runtime" XDG_CONFIG_HOME="$runtime/config" XDG_DATA_HOME="$runtime/data"
export XDG_CACHE_HOME="$runtime/cache" XDG_STATE_HOME="$runtime/state" WAYLAND_DISPLAY=oak-isolated
mkdir -p artifacts
log=$(mktemp -d "$PWD/artifacts/$1-$2.XXXXXXXX")
echo "Evidence $log"
{
    echo "$@"
    uname -srmo
    QT_QPA_PLATFORM=offscreen kwin_wayland --version
    pkg-config --modversion libplacebo wayland-client
    if command -v nvidia-smi >/dev/null; then
        nvidia-smi --query-gpu=name,driver_version --format=csv || true
    fi
} > "$log/environment.txt"
cleanup() {
    if [[ -n ${client:-} ]]; then kill "$client" 2>/dev/null || true; fi
    if [[ -n ${kwin:-} ]]; then kill "$kwin" 2>/dev/null || true; wait "$kwin" || true; fi
    rm -rf -- "$runtime"
}
trap cleanup EXIT
wait_client() {
    local status=0
    wait "$client" || status=$?
    client=
    if ((status != 0)); then
        tail -16 "$log/client.log" >&2 || true
        return "$status"
    fi
}
start() {
    QT_FORCE_STDERR_LOGGING=1 QT_LOGGING_RULES="kwin_scripting.debug=true;js.debug=true" kwin_wayland --virtual --width 1600 --height 1000 --output-count 2 --socket oak-isolated \
        --no-lockscreen --no-global-shortcuts --no-kactivities >>"$log/kwin.log" 2>&1 &
    kwin=$!
    for n in {1..80}; do
        kill -0 "$kwin"
        if [[ -S "$runtime/$WAYLAND_DISPLAY" ]] && qdbus6 org.kde.KWin /KWin org.kde.KWin.activeOutputName >/dev/null 2>&1; then
            kscreen-doctor output.Virtual-1.scale.1.5
            return
        fi
        sleep .1
    done
    exit 1
}
move() {
    js="$runtime/move-$1.js"
    cat > "$js" <<JS
for (const w of workspace.windowList()) {
    if (!w.normalWindow) continue;
    w.frameGeometry = {x:$1,y:80,width:720,height:405};
}
JS
    id=$(qdbus6 org.kde.KWin /Scripting org.kde.kwin.Scripting.loadScript "$js")
    echo "script id=$id"
    qdbus6 org.kde.KWin "/Scripting/Script$id" org.kde.kwin.Script.run
    sleep .5
}
start
if [[ $1 == shutdown ]]; then
    mkfifo "$runtime/control"
    exec 3<>"$runtime/control"
    timeout -k 1 15 artifacts/aot/Oak.WaylandProbe shutdown <&3 >"$log/client.log" 2>&1 &
    client=$!
    for i in {1..100}; do
        if grep -qx READY "$log/client.log"; then break; fi
        sleep .05
    done
    grep -qx READY "$log/client.log"
    kill -KILL "$kwin"
    wait "$kwin" || true
    kwin=
    # Accept the new connection, consume the registry request, but never reply.
    # Keep the socket open until the client actually leaves its handshake.
    timeout 8 python3 - "$runtime/$WAYLAND_DISPLAY" 4>&3 <<'PYTHON'
import os, socket, sys
path = sys.argv[1]
if os.path.exists(path):
    os.unlink(path)
with socket.socket(socket.AF_UNIX) as server:
    server.bind(path)
    server.listen()
    # First replacement goes away during setup. The second stalls.
    conn, _ = server.accept()
    with conn:
        if not conn.recv(4096):
            raise SystemExit(1)
    conn, _ = server.accept()
    with conn:
        if not conn.recv(4096):
            raise SystemExit(1)
        os.write(4, b"stop\n")
        while conn.recv(4096):
            pass
PYTHON
    wait_client
    grep -qx JOINED "$log/client.log"
    echo "PASS shutdown interrupted a stalled Wayland handshake"
    exit 0
fi
kscreen-doctor -j > "$log/outputs.json"
if [[ $1 == planes ]]; then
    probe=$PWD
    cd ../Oak.DisplayProbe/artifacts
    WAYLAND_DEBUG=client timeout 12 "$probe/artifacts/aot/Oak.WaylandProbe" >"$log/client.log" 2>"$log/protocol.log"
    "$probe/check-planes.sh" "$log"
    exit 0
fi
duration=16
if [[ $1 == steady || $1 == stream ]]; then duration=${3:-60}; fi
command=play
unset OAK_PROBE_STALL
if [[ $1 == stream || $1 == busy || $1 == close ]]; then command=stream; fi
if [[ $1 == busy ]]; then export OAK_PROBE_STALL=1; fi
debug=()
if [[ $1 == cross ]]; then debug=(WAYLAND_DEBUG=client); fi
env "${debug[@]}" timeout -k 5 "$((duration+15))" artifacts/aot/Oak.WaylandProbe "$command" "$2" "$duration" >"$log/client.log" 2>&1 &
client=$!
case $1 in
    close)
        sleep 4
        js="$runtime/close.js"
        cat > "$js" <<'JS'
for (const w of workspace.windowList()) {
    if (w.normalWindow && w.caption === "Oak GPU playback") w.closeWindow();
}
JS
        id=$(qdbus6 org.kde.KWin /Scripting org.kde.kwin.Scripting.loadScript "$js")
        qdbus6 org.kde.KWin "/Scripting/Script$id" org.kde.kwin.Script.run
        status=0
        wait "$client" || status=$?
        client=
        test "$status" = 2
        if grep -q 'still attached' "$log/client.log"; then exit 1; fi
        grep -qx 'close requested' "$log/client.log"
        grep -Eq '^end frames=[1-9][0-9]* .*opens=1 closes=1$' "$log/client.log"
        grep -q '^decoded=' "$log/client.log"
        echo "PASS manual close drained playback"
        exit 0
        ;;
    cross)
        sleep 4
        move 1700
        sleep 4
        move 80
        ;;
    reconnect)
        sleep 5
        kill -KILL "$kwin"
        wait "$kwin" || true
        kwin=
        sleep .5
        start
        ;;
    steady|stream|busy) ;;
    *) exit 2 ;;
esac
wait_client
tail -4 "$log/client.log"
python3 check-playback.py "$1" "$log/client.log" "$2" "$duration"
SESSION
