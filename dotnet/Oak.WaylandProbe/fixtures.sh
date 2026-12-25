#!/bin/sh
set -eu
cd "$(dirname "$0")"
mkdir -p artifacts
for spec in 1920x1080:30 3840x2160:60; do
    ffmpeg -nostdin -v error -f lavfi -i "nullsrc=s=${spec%:*}:r=${spec#*:},format=gbrp10le,geq=r='mod(X+N*24,384)+80':g='mod(Y+N*12,384)+80':b='mod(X+Y+N*12,384)+80'" \
        -frames:v 12 -c:v ffv1 -color_range pc -color_trc smpte2084 -color_primaries bt2020 \
        -colorspace rgb -y "artifacts/play-${spec#*:}.mkv"
done
