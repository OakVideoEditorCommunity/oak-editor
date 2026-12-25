#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
dir=$(mktemp -d)
trap 'rm -rf -- "$dir"' EXIT
timeout 60 "${1:-artifacts/aot/Oak.SdkTests}" --export artifacts/tone.mkv "$dir/导出" artifacts/blue.mkv
# Constant 8-pixel blocks isolate the DC value of each ProRes transform.
ffmpeg -nostdin -v error -f lavfi -i "nullsrc=s=4096x32:r=30,format=gbrp10le,geq=r='2*floor(X/8)':g='2*floor(X/8)':b='2*floor(X/8)'" \
    -f lavfi -i "anullsrc=r=48000:cl=stereo:d=0.1" -frames:v 3 -c:a pcm_s16le -c:v ffv1 -color_range pc -colorspace rgb "$dir/ramp.mkv"
timeout 60 "${1:-artifacts/aot/Oak.SdkTests}" --prores-ramp "$dir/ramp.mkv" "$dir/导出-ramp.mov"
python3 check-export.py "$dir/导出"
timeout 60 "${1:-artifacts/aot/Oak.SdkTests}" --exchange artifacts/tone.mkv "$dir/剪辑 交换"
python3 check-export.py "$dir/剪辑 交换" --exchange
