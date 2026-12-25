#!/usr/bin/env bash
# Check the stored modes directly. Extraction can silently apply the tester’s
# umask and cannot establish which owner pacman would install.
set -euo pipefail
export LC_ALL=C
package=${1:?Arch package}
app=oak-editor
if ! bsdtar -tvf "$package" | awk -v app="$app" '
    $9 ~ /^usr(\/|$)/ {
        if ($3 != "root" || $4 != "root") bad=1
        if ($1 ~ /^d/ && $1 != "drwxr-xr-x") {
            print "expected 0755:", $9, "found", $1 > "/dev/stderr"
            bad=1
        }
        if ($9 == "usr/bin/" && $1 == "drwxr-xr-x") bins++
        if ($1 == "lrwxrwxrwx" && $9 == "usr/bin/" app) {
            links++
            if ($10 != "->" || $11 != "../lib/" app "/oak-editor") bad=1
        }
    }
    END { if (bins != 1 || links != 1) bad=1; exit bad }
'; then
    echo "invalid package archive metadata" >&2
    exit 1
fi
