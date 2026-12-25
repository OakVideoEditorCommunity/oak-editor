#!/usr/bin/env bash
# Exercise the driver without starting a compositor or any plugin.
set -euo pipefail
cd "$(dirname "$0")"
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
cp verify-linux.sh "$work/"
cd "$work"
export XDG_RUNTIME_DIR="$PWD" Src="$PWD" QUERCUS_INCLUDE="$PWD" QUERCUS_LIB="$PWD"
export PATH="$PWD:$PATH"
unset OAK_TEST_OPP OAK_TEST_OVERLAY OAK_TEST_OFX OAK_TEST_SHADERTOY
touch quercus_engine.h libquercus_engine.so quercus-worker
chmod +x quercus-worker
cat >dotnet <<'STUB'
#!/usr/bin/env bash
set -eu
test -z "${OAK_TEST_OFX+x}"
test ! -e /proc/self/fd/9
echo "$*" >>calls
for n in {1..250}; do [[ -e release ]] && break; sleep .02; done
exit 19
STUB
chmod +x dotnet
expect() {
    local want=$1 result=0
    shift
    "$@" || result=$?
    [[ $result == "$want" ]] || { echo "Expected $want, got $result" >&2; exit 1; }
}
touch release
expect 2 env OAK_TEST_OFX=0 OAK_TEST_OVERLAY=1 ./verify-linux.sh
expect 2 env OAK_TEST_SHADERTOY=yes ./verify-linux.sh
expect 19 env OAK_TEST_OFX=0 ./verify-linux.sh
test "$(cat calls)" = 'tool restore'
rm calls release
./verify-linux.sh &
pid=$!
for n in {1..200}; do [[ -s calls ]] && break; sleep .02; done
test -s calls
kill -TERM "$pid"
sleep .1
expect 75 ./verify-linux.sh
touch release
expect 143 wait "$pid"
test "$(cat calls)" = 'tool restore'
expect 19 ./verify-linux.sh
printf '#!/usr/bin/env bash\nexit 69\n' >flock
chmod +x flock
expect 69 ./verify-linux.sh
echo LINUX_RUNNER_OK
