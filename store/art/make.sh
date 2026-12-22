#!/bin/bash
# Makes every store picture again, next to this script: ./make.sh
# Needs only a Mac with Swift and Metal. Name pictures to make just those: ./make.sh google-icon
set -e
cd "$(dirname "$0")"
tool=$(mktemp -d)
trap 'rm -rf "$tool"' EXIT
nice -n 5 swiftc -O art.swift -o "$tool/art"
nice -n 5 "$tool/art" . . "$@"
for f in google-*.png microsoft-*.png; do
    echo "$f: $(sips -g pixelWidth -g pixelHeight -g hasAlpha "$f" | awk 'NR > 1 { printf "%s %s  ", $1, $2 }') $(($(stat -f %z "$f") / 1024)) KB"
done
