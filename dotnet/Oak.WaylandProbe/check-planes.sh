#!/usr/bin/env bash
set -euo pipefail
probe=$1
grep -qx SUBSURFACES_OK "$probe/client.log"
for width in 536 656; do
    test "$(grep -E "wp_viewport.*set_destination\($width, 32\)" "$probe/protocol.log" | cut -d'#' -f2 | cut -d. -f1 | sort -u | wc -l)" -ge 2
done
grep -Eq 'wp_viewport.*set_source\(0\.0+, 8\.0+, 1024\.0+, 16\.0+\)' "$probe/protocol.log"
echo 'PASS: both planes, idle redraw, crop, resize and teardown'
