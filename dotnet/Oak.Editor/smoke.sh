#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
media=$(realpath "${1:?provide a test video}")
export editor="${2:-artifacts/aot/oak-editor}"
if [[ $# -gt 1 ]]; then
    export test_lib="${QUERCUS_LIB:?Missing managed test library}/libquercus_engine.so"
else
    export test_lib=artifacts/aot/libquercus_engine.so
fi
unset DISPLAY WAYLAND_SOCKET SESSION_MANAGER
runtime=$(mktemp -d)
export XDG_RUNTIME_DIR="$runtime" XDG_CONFIG_HOME="$runtime/config" XDG_DATA_HOME="$runtime/data"
export XDG_CACHE_HOME="$runtime/cache" XDG_STATE_HOME="$runtime/state" WAYLAND_DISPLAY=oak-editor-test
trap 'rm -rf -- "$runtime"' EXIT
mkdir -p "$XDG_DATA_HOME"
export runtime TMPDIR="$runtime"
python3 - <<'FIXTURE'
import ctypes as c
import os
from pathlib import Path

lib = c.CDLL(str(Path(os.environ["test_lib"]).resolve()))
create = lib.quercus_storage_library_create
create.argtypes = [c.c_char_p, c.c_size_t, c.c_char_p, c.c_size_t, c.c_void_p, c.c_size_t]
create.restype = c.c_int
uri = ("quercusdb+sqlite://" + os.environ["TMPDIR"] + "/项目库.db").encode()
name = "项目 🎬".encode()
uuid = c.create_string_buffer(128)
if not 0 < create(uri, len(uri), name, len(name), uuid, len(uuid)) < len(uuid):
    raise RuntimeError("Cannot create test library")
FIXTURE
dbus-run-session --config-file="$PWD/../test-bus.conf" -- bash -euo pipefail -s -- "$media" <<'SESSION'
cleanup() {
    if [[ -n ${kwin:-} ]]; then kill "$kwin" 2>/dev/null || true; wait "$kwin" || true; fi
}
trap cleanup EXIT
kwin_wayland --virtual --width 1600 --height 1000 --output-count 1 --socket "$WAYLAND_DISPLAY" \
    --no-lockscreen --no-global-shortcuts --no-kactivities >artifacts/kwin.log 2>&1 &
kwin=$!
for n in {1..100}; do
    kill -0 "$kwin"
    if [[ -S "$runtime/$WAYLAND_DISPLAY" ]]; then break; fi
    sleep .1
done
test -S "$runtime/$WAYLAND_DISPLAY"
export OAK_CAMERA_LEFT="$1" OAK_CAMERA_RIGHT="$(dirname "$1")/other.mkv"
export OAK_LINKED_MEDIA="$(dirname "$1")/tone.mkv"
if [[ ${OAK_TEST_STARTUP_RECOVERY:-} == 1 ]]; then python3 check-startup-recovery.py; fi
# Invalid input must reach the daily log without leaking into the terminal.
rc=0
OAK_LOG_LEVEL=Info timeout 15 "$editor" --opp-read >"$runtime/console" 2>&1 || rc=$?
test "$rc" = 64 && test ! -s "$runtime/console" || exit 1
grep -qF "[Info] Oak starting" "$XDG_STATE_HOME"/oak/logs/oak-*.log
grep -qF "[Error]" "$XDG_STATE_HOME"/oak/logs/oak-*.log
export OAK_STILL_FIXTURE="$runtime/still.jpeg"
ffmpeg -v error -nostdin -f lavfi -i color=red:s=808x888 -frames:v 1 "$OAK_STILL_FIXTURE"
cases=(welcome effects welcome-safe welcome-worker about about-zh "$1" recover library library-live cameras stills captions captions-zh tracks bin-proxies export exchange assistant)
if [[ ${OAK_TEST_ALTERNATE_LOCALE:-} != 1 ]]; then
    cases+=(library-close)
    if [[ -n ${OAK_TEST_PG_URL:-} ]]; then cases+=(postgres); fi
fi
if [[ ${OAK_TEST_OPP:-} == 1 ]]; then
    cases+=(extension extension-edit)
    export OAK_TEST_MANIFEST="$runtime/plugin.toml"
    cp read-plugin.py "$runtime/"
    cat >"$OAK_TEST_MANIFEST" <<MANIFEST
id = "org.oak.reader-test"
name = "test"
version = "1"
api = 1
capabilities = ["project.read", "timeline.read", "media.read", "timeline.edit"]
[process]
command = ["/usr/bin/python3", "read-plugin.py"]
env_passthrough = ["OAK_LINKED_MEDIA"]
[restart]
max = 1
backoff_ms = 100
MANIFEST
fi
if [[ -n ${OAK_TEST_OFX:-} ]]; then cases+=(ofx-auto); fi
if [[ ${OAK_CLOSE_STRESS:-} == 1 ]]; then
    # Close with outstanding seeks, camera planes and timeline data.
    cases=()
    for n in {1..10}; do cases+=(captions captions-zh cameras tracks); done
fi
mkdir "$runtime/proxy-tools"
for tool in nice ffmpeg ffprobe; do ln -s "$(command -v "$tool")" "$runtime/proxy-tools/$tool"; done
if [[ ${OAK_TEST_OVERLAY:-} == 1 ]]; then export QUERCUS_TEST_PEN_COMMIT=1; fi
for input in "${cases[@]}"; do
    # The effects case also edits a project. Keep its journal and library out of the recovery fixture.
    export XDG_CONFIG_HOME="$runtime/config" XDG_DATA_HOME="$runtime/data" XDG_STATE_HOME="$runtime/state"
    if [[ $input == effects ]]; then
        export XDG_CONFIG_HOME="$runtime/fx-config" XDG_DATA_HOME="$runtime/fx-data" XDG_STATE_HOME="$runtime/fx-state"
        mkdir -p "$XDG_DATA_HOME"
    fi
    language=en_US.UTF-8
    if [[ $input == about-zh ]]; then language=zh_CN.UTF-8; input=about; fi
    if [[ $input == captions-zh ]]; then language=zh_CN.UTF-8; input=captions; fi
    if [[ $input == recover || $input == cameras ]]; then language=zh_CN.UTF-8; fi
    # Captions already run in both languages.
    if [[ ${OAK_TEST_ALTERNATE_LOCALE:-} == 1 && ${OAK_CLOSE_STRESS:-} != 1 ]]; then
        if [[ $input == captions ]]; then continue; fi
        if [[ $language == en_US.UTF-8 ]]; then language=zh_CN.UTF-8; else language=en_US.UTF-8; fi
    fi
    toolpath=/nonexistent
    if [[ $input == tracks || $input == bin-proxies ]]; then toolpath="$runtime/proxy-tools"; fi
    extra=()
    if [[ $input == welcome-safe ]]; then input=welcome; extra=(--safe-mode); fi
    if [[ $input == welcome-worker ]]; then input=welcome; extra=(--ofx-worker); fi
    if [[ "$input" == "$1" && ${OAK_TEST_ALTERNATE_LOCALE:-} == 1 ]]; then extra=(--sdr-preview); fi
    if [[ $input == extension ]]; then extra=(--opp-read "$OAK_TEST_MANIFEST"); fi
    if [[ $input == extension-edit ]]; then
        mkdir "$runtime/edit-test"
        cp "$runtime"/{plugin.toml,read-plugin.py} "$runtime/edit-test/"
        extra=(--opp-edit "$runtime/edit-test/plugin.toml")
        input=extension
    fi
    limit=25
    if [[ $input == ofx-auto || $input == effects || $input == bin-proxies ]]; then limit=60; fi
    if [[ $input == library-close || $input == library-live ]]; then limit=60; fi
    timeout "$limit" env LC_ALL="$language" PATH="$toolpath" DOTNET_ROOT=/nonexistent "$editor" --smoke "$input" "${extra[@]}" >artifacts/editor.log 2>&1 || { tail -30 artifacts/editor.log; exit 1; }
    grep -x "UI_LANG=${language:0:2}" artifacts/editor.log
    if [[ $input == about ]]; then grep -x ABOUT_OK artifacts/editor.log; fi
    if [[ "$input" == "$1" ]]; then
        if [[ -n ${OAK_LAYOUT_CAPTURE:-} ]]; then python3 check-layout.py "$OAK_LAYOUT_CAPTURE"; fi
        cp artifacts/editor.log artifacts/viewers.log
        grep -x BOTH_VIEWERS_PRESENTED artifacts/viewers.log
        if [[ ${OAK_TEST_ALTERNATE_LOCALE:-} == 1 ]]; then
            test "$(grep -cx PREVIEW_SIGNAL=SDR artifacts/viewers.log)" -ge 2
            grep -Eq "^Vulkan .* depth=8 pq=0$" artifacts/viewers.log
            if grep -E "^Vulkan .* depth=" artifacts/viewers.log | grep -v " depth=8 pq=0$"; then exit 1; fi
            if grep -x PREVIEW_SIGNAL=HDR10 artifacts/viewers.log; then exit 1; fi
            echo SDR_PREVIEW_OK
        fi
        grep -x SCOPES_OK artifacts/viewers.log
    fi
    if [[ $input == stills ]]; then grep -x STILL_TIMELINE_OK artifacts/editor.log; fi
    if [[ $input == cameras ]]; then grep -x SEQUENCE_DROP_OK artifacts/editor.log; grep -x CAMERAS_OK artifacts/editor.log; fi
    if [[ $input == captions ]]; then grep -x CAPTIONS_OK artifacts/editor.log; fi
    if [[ $input == bin-proxies ]]; then grep -x LINK_PROXY_OK artifacts/editor.log; fi
    if [[ $input == effects ]]; then grep -x MOTION_TRACK_OK artifacts/editor.log; grep -x WORKSPACE_KEYS_OK artifacts/editor.log; grep -x PLAYHEAD_KEY_OK artifacts/editor.log; grep -x WORK_AREA_OK artifacts/editor.log; grep -x EFFECT_PICK_OK artifacts/editor.log; grep -x RAMP_PIXELS_OK artifacts/editor.log; grep -x EDGE_HANDLES_OK artifacts/editor.log; grep -x RAMP_FIELDS_OK artifacts/editor.log; grep -x RAMP_SELECTION_OK artifacts/editor.log; grep -x RAMP_STOPS_OK artifacts/editor.log; grep -x EFFECT_ANIMATION_OK artifacts/editor.log; grep -x RECT_FEATHER_OK artifacts/editor.log; grep -x VECTOR_FEATHER_OK artifacts/editor.log; grep -x MASK_VERTICES_OK artifacts/editor.log; grep -x TRANSFORM_SLIDERS_OK artifacts/editor.log; grep -x VECTOR_TOOLS_OK artifacts/editor.log; grep -x SOLID_PICKER_OK artifacts/editor.log; grep -x TRANSFORM_FILTER_OK artifacts/editor.log; grep -x TITLE_PICKER_OK artifacts/editor.log; grep -x SHARED_PICKER_OK artifacts/editor.log; grep -x MIXED_PROXY_OK artifacts/editor.log; grep -x GRAPH_SPLIT_OK artifacts/editor.log; grep -x OUTPUT_DRAG_OK artifacts/editor.log; grep -x FLOW_GRAPH_OK artifacts/editor.log; grep -x EFFECTS_HOST_OK artifacts/editor.log; fi
    if [[ $input == export ]]; then grep -x EDIT_PICK_OK artifacts/editor.log; grep -x EDIT_EDGE_OK artifacts/editor.log; grep -x EXPORT_UI_OK artifacts/editor.log; fi
    if [[ $input == exchange ]]; then grep -x EXCHANGE_UI_OK artifacts/editor.log; fi
    if [[ $input == assistant ]]; then grep -x STARTUP_SETUP_OK artifacts/editor.log; grep -x ASSISTANT_WORKSPACE_OK artifacts/editor.log; grep -x ASSISTANT_VISION_STREAM_OK artifacts/editor.log; grep -x ASSISTANT_OK artifacts/editor.log; fi
    if [[ $input == extension ]]; then grep -x EXTENSION_OK artifacts/editor.log; fi
    if [[ $input == ofx-auto ]]; then grep -x OPENFX_UI_OK artifacts/editor.log; fi
    if [[ $input == ofx-auto && ${OAK_TEST_OVERLAY:-} == 1 ]]; then grep -x OVERLAY_UI_OK artifacts/editor.log; fi
    if [[ $input == postgres ]]; then grep -x POSTGRES_LIBRARY_OK artifacts/editor.log; fi
    if [[ $input == library-close ]]; then grep -x LIBRARY_CLOSE_OK artifacts/editor.log; fi
    if [[ $input == library-live ]]; then grep -x JOURNAL_UNDO_OK artifacts/editor.log; grep -x LIBRARY_LIVE_OK artifacts/editor.log; fi
    if [[ $input == tracks ]]; then grep -x COLOR_CONTROLS_OK artifacts/editor.log; grep -x TIMELINE_LAYOUT_OK artifacts/editor.log; grep -x TIMELINE_DRAG_ANCHOR_OK artifacts/editor.log; grep -x QUICK_KEYS_OK artifacts/editor.log; grep -x AUDIO_PANEL_OK artifacts/editor.log; grep -x PROXY_CONTROLS_OK artifacts/editor.log; grep -x TRACKS_OK artifacts/editor.log; fi
    grep -x OAK_EDITOR_OK artifacts/editor.log
    test -z "$(find "$runtime" -maxdepth 1 -name 'oak-library-copy-*' -print -quit)"
done
SESSION
