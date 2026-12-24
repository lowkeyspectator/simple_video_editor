#!/bin/zsh
# Makes test videos and runs every engine check on them, side by side. Usage: Tests/engine.sh <empty temp folder>
[ -n "$1" ] || { echo "Usage: Tests/engine.sh <empty temp folder>"; exit 2; }
mkdir -p "$1" && T="$(cd "$1" && pwd)" || exit 2
cd "$(dirname "$0")/.."
C="$T/clips"; mkdir -p "$C" "$T"/{home,loss,feat,trim,play}
F=(-O -swift-version 5 -enable-bare-slash-regex -target arm64-apple-macos15.0)
E=(Sources/Engine.swift Sources/Soundtrack.swift Sources/Joiner.swift)

# The same videos also suit Tests/run.sh, as its second folder.
if [ ! -f "$C/Long match.mp4" ]; then
  swiftc $F Tests/clips/main.swift -o "$T/clips.run" || exit 1
  "$T/clips.run" "$C/Long match.mp4" 1620 320 180 50 0.5 &
  for n in 1 2 3; do "$T/clips.run" "$C/Short moment $n.mp4" 10 1280 720 50 0.$((n * 3 - 1)) & done
  wait
fi
clip() { echo "{\"id\":\"$(uuidgen)\",\"path\":\"$C/Short moment $1.mp4\",\"title\":\"Short moment $1\",\"start\":$2,\"end\":$3,\"sourceDuration\":10,\"sourceSize\":$(stat -f %z "$C/Short moment $1.mp4")}"; }
echo "{\"shots\":[$(clip 1 1 5),$(clip 2 2.5 7),$(clip 3 0 4)]}" > "$T/home/highlights.json"

# name, sources, --, arguments. A check that hangs is stopped after 400 seconds.
one() {
  local name=$1 src=(); shift
  while [ "$1" != -- ]; do src+="$1"; shift; done; shift
  { swiftc $F $E $src -o "$T/$name.run" 2>&1 | grep error:
    if [ $pipestatus[1] = 0 ]; then perl -e 'alarm 400; exec @ARGV' "$T/$name.run" "$@" 2>&1; echo "exit $?"; else echo "exit: did not compile"; fi
  } > "$T/$name.txt"
}
one lossless Tests/lossless/main.swift -- "$T/home" "$T/loss" &
one features Tests/features/main.swift -- "$C" "$T/feat" &
one trim Sources/Waveform.swift Sources/Relink.swift Tests/trim/main.swift -- "$C" "$T/trim" &
one joiner Tests/joiner/main.swift -- "$T/join" &
one usage Sources/Usage.swift Tests/usage/main.swift -- &
wait
one playback Tests/playback/main.swift -- "$T/play"     # alone, because it plays in real time

bad=0
for name in lossless features trim joiner usage playback; do
  f="$T/$name.txt"; echo "$name: $(grep -c '^PASS' "$f") passed, $(grep -c '^FAIL' "$f") failed, $(tail -1 "$f")"
  grep -E '^FAIL|error' "$f"
  [ "$(tail -1 "$f")" = "exit 0" ] && ! grep -q '^FAIL' "$f" || bad=1
done
exit $bad
