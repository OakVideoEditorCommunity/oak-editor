#!/usr/bin/env bash
# Isolated Wayland input smoke. No physical seat or user bus.
set -euo pipefail
cd "$(dirname "$0")"
unset DISPLAY WAYLAND_SOCKET SESSION_MANAGER
runtime=$(mktemp -d)
trap 'rm -rf -- "$runtime"' EXIT
export XDG_RUNTIME_DIR="$runtime" XDG_CONFIG_HOME="$runtime/config" XDG_DATA_HOME="$runtime/data"
export XDG_CACHE_HOME="$runtime/cache" XDG_STATE_HOME="$runtime/state" WAYLAND_DISPLAY=oak-editor-input
export OAK_LINKED_MEDIA="$PWD/../Oak.SdkTests/artifacts/tone.mkv"
test -s "$OAK_LINKED_MEDIA"
mkdir -p "$XDG_DATA_HOME"
xml=/usr/share/plasma-wayland-protocols/fake-input.xml
wayland-scanner client-header "$xml" "$runtime/fake-input.h"
wayland-scanner private-code "$xml" "$runtime/fake-input.c"
cc -Wall -Werror -I"$runtime" input-test.c "$runtime/fake-input.c" -lwayland-client -o "$runtime/input"
dbus-run-session --config-file="$PWD/../test-bus.conf" -- bash -euo pipefail -s -- "${1:-artifacts/aot/oak-editor}" <<'SESSION'
kwin_wayland --virtual --width 1600 --height 1000 --output-count 1 --socket "$WAYLAND_DISPLAY" \
    --no-lockscreen --no-global-shortcuts --no-kactivities >"$XDG_RUNTIME_DIR/input-kwin.log" 2>&1 &
kwin=$!
cleanup() {
    if kill "$kwin" 2>/dev/null; then
        for n in {1..40}; do
            kill -0 "$kwin" 2>/dev/null || break
            sleep .05
        done
        kill -KILL "$kwin" 2>/dev/null || true
    fi
    wait "$kwin" || true
}
trap cleanup EXIT
trap 'tail -n 20 "$XDG_RUNTIME_DIR"/input*.log >&2' ERR
for n in {1..100}; do
    kill -0 "$kwin"
    if [[ -S "$XDG_RUNTIME_DIR/$WAYLAND_DISPLAY" ]]; then break; fi
    sleep .05
done
test -S "$XDG_RUNTIME_DIR/$WAYLAND_DISPLAY"
LC_ALL=en_US.UTF-8 timeout -k 3 60 "$1" --smoke input 2>"$XDG_RUNTIME_DIR/input-errors.log" | tee "$XDG_RUNTIME_DIR/input.log" | \
    timeout -k 3 65 "$XDG_RUNTIME_DIR/input" "$kwin"
grep -x PARAMETER_GESTURE_OK "$XDG_RUNTIME_DIR/input.log"
grep -x WAYLAND_INPUT_OK "$XDG_RUNTIME_DIR/input.log"
grep -qx OAK_EDITOR_OK "$XDG_RUNTIME_DIR/input.log"
SESSION
