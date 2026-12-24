#!/bin/bash
# Tries a finished Mac app as an update over the public one, with three clips in it, before it's published.
#
#   update-mac.sh COMMIT FOLDER [OLD_TAG]        (run it from inside the repository)
#
# FOLDER is the one that release-mac.sh filled. The old version is the latest public one, or the one of OLD_TAG.
# Both apps run a few times in the background, on test videos and folders of their own.

set -euo pipefail
stop() { echo "FAIL  $*" >&2; exit 1; }
[ $# = 2 ] || [ $# = 3 ] || stop "Usage: update-mac.sh COMMIT FOLDER [OLD_TAG]"
REPO=$(git rev-parse --show-toplevel)
R=$(git config --get remote.origin.url | sed -E 's#^(https://github\.com/|git@github\.com:)##; s#\.git$##')
OUT=$(cd "$2" && pwd)
OLD=${3:-$(gh api "repos/$R/releases/latest" --jq .tag_name)}
T=$(mktemp -d); trap 'rm -rf "$T"' EXIT
H=$T/home
mkdir -p "$T/videos" "$H" "$T/old" "$T/new"

git -C "$REPO" show "$1:apple/Tests/clips/main.swift" > "$T/main.swift"
swiftc -O -swift-version 5 -target arm64-apple-macos15.0 "$T/main.swift" -o "$T/draw"
for n in 1 2 3; do "$T/draw" "$T/videos/Short moment $n.mp4" 10 1280 720 50 0.$((n * 3 - 1)) > /dev/null & done; wait
clip() { echo "{\"id\":\"$(uuidgen)\",\"path\":\"$T/videos/Short moment $1.mp4\",\"title\":\"Short moment $1\",\"start\":$2,\"end\":$3,\"sourceDuration\":10,\"sourceSize\":$(stat -f %z "$T/videos/Short moment $1.mp4")}"; }
echo "{\"shots\":[$(clip 1 1 5),$(clip 2 2.5 7),$(clip 3 0 4)]}" > "$H/highlights.json"
gh release download "$OLD" -R "$R" -p '*-mac.zip' -D "$T/old"
ditto -x -k "$T"/old/*.zip "$T/old"; old=$T/old/simple_video_editor.app
ditto -x -k "$OUT"/simple_video_editor-*-mac.zip "$T/new"; new=$T/new/simple_video_editor.app

# Runs one copy on the test folders for some seconds, and ends exactly that copy.
run() {
    local pid=
    open -n -g --env SIMPLE_VIDEO_EDITOR_HOME="$H" "$1" --args -folder "$T/videos" -ApplePersistenceIgnoreState YES
    for _ in {1..40}; do sleep 0.5; pid=$(pgrep -f "$1/Contents/MacOS") && break; done
    [ -n "$pid" ] || stop "$1 doesn't start."
    sleep "$2"; kill "$pid" 2> /dev/null || stop "$1 closed by itself."
    while kill -0 "$pid" 2> /dev/null; do sleep 0.2; done
}
copies() { mkdir -p "$H/Shots"; (cd "$H/Shots" && find . -type f ! -name '.*' -exec shasum {} + | sort -k2); }

run "$old" 8; copies > "$T/before"; cp "$H/highlights.json" "$T/list"
[ "$(wc -l < "$T/before")" -ge 3 ] || stop "$OLD made no copies of the footage."
run "$new" 6; copies > "$T/after"
python3 -I -c 'import json,sys; a,b=(json.load(open(f)) for f in sys.argv[1:]); sys.exit(a!=b)' "$T/list" "$H/highlights.json" || stop "The list of clips changed."
cmp "$T/before" "$T/after" || stop "The copies of the footage changed."
echo "PASS  over $OLD: every clip and every copy is still the same"

echo '{"shots":[]}' > "$H/highlights.json"
run "$new" 4; copies > "$T/after"; cmp "$T/before" "$T/after" || stop "Copies are gone after the first start without clips."
run "$new" 4; [ -z "$(copies)" ] || stop "Copies are still there after the second start without clips."
echo "PASS  after removing all clips, the copies go away at the second start, not at the first"

cp "$T/list" "$H/highlights.json"; run "$new" 8; copies > "$T/before"
[ "$(wc -l < "$T/before")" -ge 3 ] || stop "Missing copies aren't made again."
echo "PASS  missing copies are made again from the originals"

head -c $(($(stat -f %z "$H/highlights.json") - 9)) "$H/highlights.json" > "$T/cut"; cp "$T/cut" "$H/highlights.json"
for _ in 1 2 3; do run "$new" 4; done; copies > "$T/after"
cmp "$T/before" "$T/after" || stop "Copies named in a damaged list are gone."
[ -n "$(find "$H" -name 'highlights-unreadable-*')" ] || stop "The damaged list is gone."
echo "PASS  a damaged list is kept, and so are its copies"
[ "$(find "$T/videos" -name '*.mp4' | wc -l)" -eq 3 ] || stop "An original video is gone."
echo "PASS  the original videos are untouched"
