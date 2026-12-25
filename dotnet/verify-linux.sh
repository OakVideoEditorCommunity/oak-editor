#!/usr/bin/env bash
# Serial Linux x64 consumer checks using a prebuilt Quercus SDK.
set -euo pipefail
unset OAK_AI_API_KEY OAK_AI_BASE_URL OAK_AI_MODEL OAK_TEST_OUTPUT OAK_LAYOUT_CAPTURE
unset OAK_CLOSE_STRESS OAK_TEST_ALTERNATE_LOCALE
ulimit -c 0
for flag in OAK_TEST_OFX OAK_TEST_OPP OAK_TEST_OVERLAY OAK_TEST_SHADERTOY; do
    case ${!flag:-0} in
        0) unset "$flag" ;;
        1) ;;
        *) echo "Expected 0 or 1 for $flag" >&2; exit 2 ;;
    esac
done

# Independent checkouts share the GPU. Hold the lock in this shell only.
lockdir=${XDG_RUNTIME_DIR:-${XDG_CACHE_HOME:-$HOME/.cache}}
mkdir -p "$lockdir"
exec 9>>"$lockdir/oak-nativeaot-tests.lock"
flock -n -E 75 9 || {
    result=$?
    if [[ $result == 75 ]]; then echo 'Another Oak Linux check is running' >&2; fi
    exit "$result"
}
# Bash defers TERM until the foreground stage finishes. Keep the lock
# until then, without passing its descriptor to build servers.
trap 'exit 143' TERM
{
    QUERCUS_LIB=$(realpath -e "${QUERCUS_LIB:?Set QUERCUS_LIB to the SDK library directory}")
    QUERCUS_INCLUDE=$(realpath -e "${QUERCUS_INCLUDE:?Set QUERCUS_INCLUDE to the SDK header directory}")
    export QUERCUS_LIB QUERCUS_INCLUDE
    test -r "$QUERCUS_LIB/libquercus_engine.so"
    test -x "$QUERCUS_LIB/quercus-worker"
    test -r "$QUERCUS_INCLUDE/quercus_engine.h"
    if [[ ${OAK_TEST_OPP:-} == 1 ]]; then
        OAK_OPP_READER=$(realpath -e "${OAK_OPP_READER:?Missing OPP helper}")
        export OAK_OPP_READER
        test -x "$OAK_OPP_READER"
    else
        unset OAK_OPP_READER
    fi
    if [[ ${OAK_TEST_OVERLAY:-} == 1 && -z ${OAK_TEST_OFX:-} ]]; then
        echo 'Overlay tests require OAK_TEST_OFX=1' >&2
        exit 2
    fi
    if [[ -n ${Src:-} ]]; then Src=$(realpath -e "$Src"); fi
    cd "$(dirname "$0")"
    Src=${Src:-$(./WaylandBackend/prepare.sh)}
    export Src
    dotnet tool restore
    dotnet restore Oak.UnitTests --locked-mode
    dotnet test Oak.UnitTests -c Release --no-restore
    ./Oak.SdkTests/verify.sh
    ./Oak.Editor/publish.sh
    LD_LIBRARY_PATH="$QUERCUS_LIB${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}" ./Oak.SdkTests/audio-test.sh
    env -u LD_LIBRARY_PATH ./Oak.Editor/smoke.sh '../Oak.SdkTests/artifacts/解码 🎬.mkv'
    env -u LD_LIBRARY_PATH ./Oak.Editor/input-test.sh
    env -u LD_LIBRARY_PATH ./Oak.SdkTests/audio-test.sh --editor
    env -u LD_LIBRARY_PATH ./Oak.SdkTests/audio-test.sh --cameras
    ./coverage.sh
    echo OAK_LINUX_OK
} 9>&-
