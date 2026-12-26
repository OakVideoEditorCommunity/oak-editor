#!/usr/bin/env bash
set -euo pipefail
work=$(mktemp -d "$PWD/artifacts/stills.XXXXXXXX")
trap 'rm -rf -- "$work"' EXIT
for format in png jpg bmp tiff jpeg; do
    file="$work/red.$format"
    size=128x72
    # Larger JPEGs exercise image2 (one nominal frame) and late seeks.
    if [[ $format == jpeg ]]; then size=808x888; fi
    ffmpeg -nostdin -v error -f lavfi -i color=red:s=$size:r=25 -frames:v 1 "$file"
    "$1" --still "$file"
    # A valid frame near the end of the trimmed clip verifies the export,
    # not only the preview. Read the whole output so pipefail catches errors.
    ffmpeg -nostdin -v error -ss 1.48 -i "$file.mp4" -frames:v 1 -f rawvideo -pix_fmt rgb24 - |
        python3 -c 'import sys; p=sys.stdin.buffer.read(); assert len(p)==int(sys.argv[1])*int(sys.argv[2])*3 and p[0]>200 and max(p[1:3])<40' "${size%x*}" "${size#*x}"
done
ffmpeg -nostdin -v error -f lavfi -i 'color=red@0.5:s=128x72:r=25,format=rgba' -frames:v 1 "$work/alpha.png"
"$1" --still "$work/alpha.png"
ffmpeg -nostdin -v error -f lavfi -i color=red:s=128x72:r=25 -frames:v 1 "$work/size.png"
"$1" --still "$work/size.png"
ffmpeg -nostdin -v error -f lavfi -i color=red:s=256x144:r=25 -t 2 -c:v mpeg4 "$work/transform.mov"
"$1" --still "$work/transform.mov"
