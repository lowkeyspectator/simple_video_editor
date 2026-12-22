#!/bin/bash
# Publishes a finished version on GitHub, checks the public download, and makes the pages of the other versions lead
# to it. This is the only script here that changes what everybody sees.
#
#   publish.sh mac|android|windows COMMIT FOLDER ["It fixes … ."]        (run it from inside the repository)
#
# FOLDER is the one that release-mac.sh, release-android.sh or release-windows.sh filled. What that script said has to
# be beside it:  release-mac.sh COMMIT FOLDER > FOLDER.txt 2>&1
# The sentence goes on the pages of older versions, after "Version … is out." A first version doesn't need it.
# With DRY=1 it only checks, and shows what would change on the other pages.

set -euo pipefail
stop() { echo "$*" >&2; exit 1; }
[ $# = 3 ] || [ $# = 4 ] || stop 'Usage: publish.sh mac|android|windows COMMIT FOLDER ["It fixes … ."]'
HERE=$(cd "$(dirname "$0")" && pwd)
R=$(git config --get remote.origin.url | sed -E 's#^(https://github\.com/|git@github\.com:)##; s#\.git$##')
PAGES=https://github.com/$R/releases
SYSTEM=$1
C=$(git rev-parse --verify --quiet "$2^{commit}") || stop "There's no commit $2."
OUT=$(cd "$3" && pwd)
WHY=${4:-}

# The newest Mac version is the one behind releases/latest. All links to the Mac version use that address.
case $SYSTEM in
    mac)     NAME=Mac     LATEST=true  NOTES=$HERE         FILES=("$OUT"/simple_video_editor-*-mac.zip) ;;
    android) NAME=Android LATEST=false NOTES=$HERE/android FILES=("$OUT"/simple_video_editor-*-android.apk) ;;
    windows) NAME=Windows LATEST=false NOTES=$HERE/windows FILES=("$OUT"/files/simple_video_editor-*-windows-*) ;;
    *) stop "The system is mac, android or windows, not $SYSTEM." ;;
esac
[ -f "${FILES[0]}" ] || stop "There's no $NAME version in $OUT."
V=$(basename "${FILES[0]}" | sed -E "s/.*editor-([0-9.]+)-$SYSTEM.*/\1/")
TAG=$SYSTEM-v$V
NOTES=$NOTES/notes-$SYSTEM-$V.md

grep -q "$C" "$OUT.txt" && grep -q '^Nothing has been published' "$OUT.txt" || stop "This build isn't finished, or it's from another commit. See $OUT.txt."
for f in "${FILES[@]}"; do
    grep -q "^$(shasum -a 256 "$f" | cut -d' ' -f1) " "$OUT.txt" || stop "$(basename "$f") isn't the file that was checked."
done
[ -f "$NOTES" ] || stop "The notes are missing: $NOTES"
! grep -nE '\*\*\[|<!--|\[[A-Z ]{6,}\]' "$NOTES" || stop "The notes still have places to fill in."
grep -q "simple_video_editor-$V-$SYSTEM" "$NOTES" || stop "The notes don't say which file to download."
others=$(grep -oE "(simple_video_editor-|(blob|tree)/$SYSTEM-v)[0-9][0-9.]*[0-9]" "$NOTES" | grep -vE -- "[-v]${V//./\\.}$" | sort -u || true)
[ -z "$others" ] || stop "The notes name another version: $others"
[ "$(gh api "repos/$R/commits/$C" --jq .sha 2> /dev/null)" = "$C" ] || stop "Push the commit first."
echo "ready     $NAME $V from $C, ${#FILES[@]} file(s)"

work=$(mktemp -d); trap 'rm -rf "$work"' EXIT
if [ -z "${DRY:-}" ]; then
    gh release create "$TAG" "${FILES[@]}" -R "$R" --target "$C" --title "simple_video_editor $V for $NAME" --latest=$LATEST --notes-file "$NOTES"
    [ "$(gh api "repos/$R/git/refs/tags/$TAG" --jq .object.sha)" = "$C" ] || stop "The tag $TAG isn't on $C."
fi

# On older versions for this system, the first line says that this one is out. On the others, links to it change.
cd "$work"
gh release list -R "$R" -L 100 --json tagName --jq '.[].tagName' | { grep -vx "$TAG" || true; } > tags
while read -r tag; do
    gh release view "$tag" -R "$R" --json body --jq .body < /dev/null | tr -d '\r' > before.md
    python3 -I - before.md after.md "$tag" "$SYSTEM" "$V" "$PAGES" "$WHY" << 'PY'
import re, sys
before, after, tag, system, version, pages, why = sys.argv[1:]
page = open(before, encoding='utf-8').read().rstrip('\n') + '\n'
open(before, 'w', encoding='utf-8').write(page)
new, old = f'{pages}/tag/{system}-v{version}', re.escape(f'{pages}/tag/{system}-v') + r'[\d.]*\d'
if tag.startswith(system + '-v'):
    first, rest = page.split('\n', 1)
    line, n = re.subn(r'\[([Vv])ersion [\d.]+\]\(' + old + r'\)', lambda m: f'[{m[1]}ersion {version}]({new})', first)
    page = f'{line}\n{rest}' if n else f'**[Version {version}]({new}) is out.** {why}'.rstrip() + f'\n\n{page}'
else:
    page = re.sub(old, new, page)
open(after, 'w', encoding='utf-8').write(page)
PY
    if diff before.md after.md > changes; then continue; fi
    if [ -n "${DRY:-}" ]; then echo "would change $tag:"; cat changes; continue; fi
    gh release edit "$tag" -R "$R" --notes-file after.md < /dev/null > /dev/null
    echo "changed   $tag"
done < tags
[ -z "${DRY:-}" ] || { echo "Nothing has been published."; exit 0; }
for notes in "$HERE"/notes-*.md "$HERE"/*/notes-*.md; do
    [[ "$notes" == */notes-$SYSTEM-* ]] || sed -i '' -E "s#($PAGES/tag/$SYSTEM-v)[0-9.]*[0-9]#\1$V#g" "$notes"
done

for f in "${FILES[@]}"; do
    curl -sSfL -o download "https://github.com/$R/releases/download/$TAG/$(basename "$f")"
    cmp download "$f" || stop "The public $(basename "$f") isn't the checked file."
done
if [ "$SYSTEM" = mac ]; then
    ditto -x -k download app
    spctl --assess --type execute app/simple_video_editor.app && xcrun stapler validate app/simple_video_editor.app > /dev/null ||
        stop "macOS doesn't accept the public download."
fi
latest=$(gh api "repos/$R/releases/latest" --jq .tag_name)
[[ "$latest" == mac-v* ]] && { [ "$SYSTEM" != mac ] || [ "$latest" = "$TAG" ]; } || stop "GitHub shows $latest as the latest version."
grep -oE 'https://[^) >"]+' "$NOTES" | sort -u | while read -r url; do
    code=$(curl -sL -o /dev/null -w '%{http_code}' "$url" < /dev/null)
    [ "$code" = 200 ] || echo "A link in the notes doesn't work ($code): $url"
done
echo "published $PAGES/tag/$TAG. What people download is what was checked."
