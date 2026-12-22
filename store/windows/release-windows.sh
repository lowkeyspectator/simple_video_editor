#!/bin/bash
# Gets the Windows downloads that GitHub built from one commit, checks them, and says how to publish them.
# It publishes nothing.
#
#   release-windows.sh COMMIT EMPTY_FOLDER        (run it from inside the repository)
#
# GitHub only tests again what a push touches. A tag whose name begins with windows-test- tests everything, so push one first:
#   git push origin COMMIT:refs/tags/windows-test-1.2
# Needs gh, signed in, and check-windows.py beside this script.

set -euo pipefail
stop() { echo "$*" >&2; exit 1; }
[ $# = 2 ] || stop "Usage: release-windows.sh COMMIT EMPTY_FOLDER"
HERE=$(cd "$(dirname "$0")" && pwd)
REPO=$(git config --get remote.origin.url | sed -E 's#^(https://github\.com/|git@github\.com:)##; s#\.git$##')
COMMIT=$(git rev-parse --verify --quiet "$1^{commit}") || stop "There's no commit $1. Fetch the branch first."
OUT=$2
[ -z "$(ls -A "$OUT" 2> /dev/null)" ] || stop "$OUT isn't empty."

# The run of such a tag, if there is one. Otherwise the newest run of this commit, which only counts if it tested everything, too.
run=$(gh run list --repo "$REPO" --workflow windows.yml --commit "$COMMIT" --limit 20 --json databaseId,status,conclusion,headBranch \
    --jq '(map(select(.headBranch|startswith("windows-test-"))) + .)[0]|[.databaseId,.status,.conclusion]|join(" ")')
read -r id status conclusion <<< "$run"
[ -n "${id:-}" ] || stop "GitHub hasn't built $COMMIT. Push it with a tag:  git push origin $COMMIT:refs/tags/windows-test-1.2"
[ "$status" = completed ] || stop "GitHub is still building it: https://github.com/$REPO/actions/runs/$id"
jobs=$(gh api --paginate "repos/$REPO/actions/runs/$id/jobs?per_page=100" --jq '.jobs[]|[.conclusion,.name]|join(" ")')
# How Windows greets a download only takes pictures, and the guide is no part of the download.
bad=$(grep -vE '^success |^[a-z_]+ (How Windows greets|Guide)' <<< "$jobs") || true
[ -z "$bad" ] || stop "Not everything was tested, or something failed, in https://github.com/$REPO/actions/runs/$id
$bad"
[ "$conclusion" = success ] || stop "The build ended with $conclusion."

mkdir -p "$OUT/files"
OUT=$(cd "$OUT" && pwd)
gh api --paginate "repos/$REPO/actions/runs/$id/artifacts?per_page=100" \
    --jq '.artifacts[]|select(.name|test("^simple_video_editor-.*-windows-(setup.exe|x64.zip|arm64.zip)$"))|[.id,.digest,.name]|join(" ")' > "$OUT/list"
while read -r file digest name; do
    gh api "repos/$REPO/actions/artifacts/$file/zip" > "$OUT/files/$name" &
done < "$OUT/list"
wait
while read -r file digest name; do
    [ "sha256:$(shasum -a 256 "$OUT/files/$name" | cut -d' ' -f1)" = "$digest" ] || stop "$name isn't the file that GitHub built."
done < "$OUT/list"

python3 -I "$HERE/check-windows.py" "$OUT/files" "$COMMIT" || stop "Don't publish these files."
cd "$OUT/files"
V=$(ls ./*-setup.exe | sed -E 's/.*editor-(.*)-windows.*/\1/')
echo
echo "tests    https://github.com/$REPO/actions/runs/$id"
shasum -a 256 ./*
cat << END

Nothing has been published. Write the notes in notes-windows-$V.md. Then, with what this script said in $OUT.txt:

  publish.sh windows $COMMIT $OUT "It fixes … ."
END
