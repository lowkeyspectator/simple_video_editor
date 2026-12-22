#!/bin/bash
# Builds the Mac app from one commit, signs it, has Apple check it, and packs it for GitHub. It publishes nothing.
#
#   release-mac.sh COMMIT EMPTY_FOLDER        (run it from inside the repository)
#
# Needs Xcode, signed in to the developer account that the app belongs to. The check sends the app to Apple.
# DRY=1 stops after signing, before anything is sent.

set -euo pipefail
source "$(dirname "$0")/apple.sh"
[ $# = 2 ] || stop "Usage: release-mac.sh COMMIT EMPTY_FOLDER"
ID=io.github.lowkeyspectator.simplevideoeditor
NAME=simple_video_editor
REPO=$(git rev-parse --show-toplevel 2> /dev/null) || stop "Run this from inside the repository."
COMMIT=$(git -C "$REPO" rev-parse --verify --quiet "$1^{commit}") || stop "There's no commit $1."
OUT=$2
[ -z "$(ls -A "$OUT" 2> /dev/null)" ] || stop "$OUT isn't empty."
mkdir -p "$OUT/src" "$OUT/unpacked"
OUT=$(cd "$OUT" && pwd)

# Starts the finished app once, on empty folders of its own. This copy isn't marked as downloaded: with the mark,
# macOS would ask on the screen whether to open it, and hold it back until someone answers.
start_once() {
    local try=$OUT/try pid= memory=0
    mkdir -p "$try/home" "$try/videos"
    ditto -x -k "$ZIP" "$try"
    open -n -g --env SIMPLE_VIDEO_EDITOR_HOME="$try/home" "$try/$NAME.app" --args -folder "$try/videos"
    for _ in {1..30}; do
        sleep 1
        pid=$(pgrep -f "$try/$NAME.app/Contents/MacOS") && memory=$(ps -o rss= -p "$pid") && [ "$memory" -gt 40000 ] && break
    done
    [ -n "$pid" ] && [ "$memory" -gt 40000 ] || stop "The finished app doesn't start."
    sleep 3
    kill "$pid" 2> /dev/null || stop "The finished app closed by itself after a few seconds."
    echo "started   it opened and kept running ($((memory / 1024)) MB)"
}

# Build what is in the commit, never what is in the working folder.
git -C "$REPO" archive "$COMMIT" apple | tar -x -C "$OUT/src"
quietly build xcodebuild archive -quiet -project "$OUT/src/apple/SimpleVideoEditor.xcodeproj" -scheme SimpleVideoEditor \
    -configuration Release -destination 'generic/platform=macOS' -archivePath "$OUT/app.xcarchive" -derivedDataPath "$OUT/dd" ARCHS=arm64
options developer-id export "$OUT/export.plist"
quietly sign xcodebuild -exportArchive -archivePath "$OUT/app.xcarchive" -exportPath "$OUT/signed" -exportOptionsPlist "$OUT/export.plist" -allowProvisioningUpdates
app=$OUT/signed/$NAME.app
codesign --verify --strict --deep "$app"
about=$(codesign -dvv "$app" 2>&1)
[[ "$about" == *"Authority=Developer ID Application"* ]] || stop "The app isn't signed for downloads."
[[ "$about" == *"runtime"* ]] || stop "The app isn't protected by the hardened runtime, which Apple asks for."
info() { plutil -extract "$1" raw "$app/Contents/Info.plist"; }
[ "$(info CFBundleIdentifier)" = "$ID" ] || stop "The app's identifier is $(info CFBundleIdentifier), not $ID. Nobody could update to it."
V=$(info CFBundleShortVersionString)
[[ "$V" =~ ^[0-9]+(\.[0-9]+)+$ ]] || stop "The version is \"$V\", which isn't the version of a release."
if git -C "$REPO" ls-remote --exit-code origin "refs/tags/mac-v$V" > /dev/null 2>&1; then echo "NOTE: mac-v$V is already published. A new release needs a higher version."; fi
private=$(find "$app" -type f ! -name CodeResources -exec strings -a {} + | private_text) || true
[ -z "$private" ] || stop "Private text is inside the app: $private"
echo "built     $COMMIT"
echo "version   $V ($(info CFBundleVersion)), macOS $(info LSMinimumSystemVersion) or later, $(lipo -archs "$app/Contents/MacOS/$NAME")"
echo "signed    until $(cd "$OUT" && codesign -d --extract-certificates="$OUT/certificate" "$app" 2> /dev/null; openssl x509 -inform DER -in "$OUT/certificate0" -noout -enddate | cut -d= -f2)"
[ -z "${DRY:-}" ] || { echo "Stopped here because of DRY. Nothing was sent to Apple."; exit 0; }

options developer-id upload "$OUT/upload.plist"
quietly send xcodebuild -exportArchive -archivePath "$OUT/app.xcarchive" -exportPath "$OUT/upload" -exportOptionsPlist "$OUT/upload.plist" -allowProvisioningUpdates
echo "Sent to Apple. This usually takes a few minutes."
approved=
for wait in 15 15 30 30 60 60 60 120 120 120; do
    rm -rf "$OUT/checked"
    if xcodebuild -exportNotarizedApp -archivePath "$OUT/app.xcarchive" -exportPath "$OUT/checked" > "$OUT/check.log" 2>&1; then approved=yes; break; fi
    sleep "$wait"
done
[ -n "$approved" ] || stop "Apple hasn't finished after 10 minutes, or refused the app. The answer is in $OUT/check.log."

ZIP=$OUT/$NAME-$V-mac.zip
ditto -c -k --norsrc --noextattr --noqtn --keepParent "$OUT/checked/$NAME.app" "$ZIP"
# Look at it the way a stranger's Mac will: unpacked again, and marked as downloaded.
ditto -x -k "$ZIP" "$OUT/unpacked"
xattr -w com.apple.quarantine "0081;$(printf %x "$(date +%s)");Safari;$(uuidgen)" "$OUT/unpacked/$NAME.app"
xcrun stapler validate "$OUT/unpacked/$NAME.app" > /dev/null || stop "Apple's approval isn't attached to the app."
verdict=$(spctl --assess --type execute -vv "$OUT/unpacked/$NAME.app" 2>&1) || stop "macOS would refuse this app: $verdict"
[[ "$verdict" == *"Notarized Developer ID"* ]] || stop "macOS doesn't see Apple's approval: $verdict"
echo "checked   Apple found no problems, and macOS accepts it as a download"
echo "size      $(stat -f %z "$ZIP") bytes"
start_once
shasum -a 256 "$ZIP"
cat << END

Nothing has been published. Push the commit, then publish it with:

  gh release create mac-v$V "$ZIP" --target $COMMIT --title "$NAME $V for Mac" --notes-file notes-mac-$V.md
END
