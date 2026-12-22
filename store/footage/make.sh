#!/bin/bash
# Makes the sample videos that the store pictures show. Everything in them is drawn by scenes.metal, so they hold
# nothing that belongs to anyone else. Takes about 3 minutes and 2 GB. Usage: make.sh FOLDER [ipad]
#
# With "ipad" it makes six of them in 4K instead, from videos-ipad.txt: the others look soft on an iPad's screen. The
# balloons get other places there (place.py), and the fireworks start where the sky is fullest.
#
# Each line of videos.txt: scene | seconds | Mbit/s | width | height | where the scene starts | file date | name.
# Only 24 seconds are drawn. The rest repeats them, so a scene looks the same every 24 seconds.
set -euo pipefail
OUT=${1:?Usage: make.sh FOLDER [ipad]}
mkdir -p "$OUT"
OUT=$(cd "$OUT" && pwd)
cd "$(dirname "$0")"
TOOLS=$(mktemp -d)
trap 'rm -rf "$TOOLS"' EXIT
swiftc -O film.swift -o "$TOOLS/film"
LIST=videos.txt SCENES=.
if [ "${2:-}" = ipad ]; then LIST=videos-ipad.txt SCENES=$TOOLS; python3 place.py < scenes.metal > "$TOOLS/scenes.metal"; fi
while IFS='|' read -r scene seconds rate width height start date name; do
    "$TOOLS/film" "$SCENES" "$scene" 24 "$seconds" "$rate" "$width" "$height" "$start" "$OUT/$name.mp4" < /dev/null
    touch -t "$date" "$OUT/$name.mp4"
done < "$LIST"
