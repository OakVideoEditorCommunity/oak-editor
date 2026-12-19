#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
set -euo pipefail
builder="$(dirname "$0")/build-deb.sh"
for channel in debian openkylin ''; do
    suffix="${channel:++$channel}"
    version() { "$builder" "$1" "$channel" --print-version; }
    rc=$(version 0.6.0-beta-rc1)
    stable=$(version 0.6.0)
    [[ "$rc" == "0.6.0~beta.rc1$suffix" ]]
    [[ "$stable" == "0.6.0$suffix" ]]
    dpkg --compare-versions "$(version 0.5.3)" lt "$rc"
    dpkg --compare-versions "$rc" lt "$(version 0.6.0-beta-rc2)"
    dpkg --compare-versions "$(version 0.6.0-beta-rc2)" lt "$stable"
    dpkg --compare-versions "$(version 0.6.0-rc.1)" lt "$stable"
    printf '%s < %s\n' "$rc" "$stable"
done
