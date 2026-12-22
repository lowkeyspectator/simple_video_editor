#!/bin/bash
# Builds the Mac app from one commit, signs it, has Apple check it, and packs it for GitHub. It publishes nothing.
#
#   release-mac.sh COMMIT EMPTY_FOLDER        (run it from inside the repository)
#
# Needs Xcode, signed in to the developer account that the app belongs to. The check sends the app to Apple.
# DRY=1 stops after signing, before anything is sent.

set -euo pipefail
stop() { echo "$*" >&2; exit 1; }
[ $# = 2 ] || stop "Usage: release-mac.sh COMMIT EMPTY_FOLDER"
ID=io.github.lowkeyspectator.simplevideoeditor
NAME=simple_video_editor
REPO=$(git rev-parse --show-toplevel 2> /dev/null) || stop "Run this from inside the repository."
COMMIT=$(git -C "$REPO" rev-parse --verify --quiet "$1^{commit}") || stop "There's no commit $1."
OUT=$2
[ -z "$(ls -A "$OUT" 2> /dev/null)" ] || stop "$OUT isn't empty."
mkdir -p "$OUT/src" "$OUT/unpacked"
OUT=$(cd "$OUT" && pwd)

# Keeps Xcode's chatter in a file, and shows the end of it if something fails. Email addresses are hidden.
quietly() {
    local what=$1 log="$OUT/$1.log"
    shift
    "$@" > "$log" 2>&1 && return
    echo "This step failed: $what" >&2
    grep -vE '^[[:space:]]*$|_createLoggingBundle' "$log" | tail -20 | sed -E 's/[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+/<email>/g' >&2
    return 1
}

# Anyone can read what's inside an app, so nothing in it should come from the computer it was built on.
# Short names are left out, because they turn up inside ordinary words.
private_text() {
    local n words=(-e /Users/ -e /private/tmp/ -e /var/folders/)
    for n in "$(id -un)" "$(id -F)" "$(scutil --get ComputerName 2> /dev/null)"; do [ ${#n} -lt 5 ] || words+=(-e "$n"); done
    grep -iF "${words[@]}" | sort -u | head -5
}

# The team comes from Xcode's own sign-in, so that it isn't written down in a public place.
options() {
    local team
    team=$(defaults export com.apple.dt.Xcode - | python3 -I -c 'import plistlib, sys
p = plistlib.loads(sys.stdin.buffer.read())
teams = sorted({t["teamID"] for v in p["IDEProvisioningTeamByIdentifier"].values() for t in v if not t["isFreeProvisioningTeam"]})
sys.exit("Xcode is signed in to more than one team.") if len(teams) > 1 else print(teams[0])') || stop "Can't tell which developer team to sign with. Is Xcode signed in?"
    cat > "$2" << END
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>method</key><string>developer-id</string>
<key>destination</key><string>$1</string>
<key>signingStyle</key><string>automatic</string>
<key>teamID</key><string>$team</string>
</dict></plist>
END
}

# Build what is in the commit, never what is in the working folder.
git -C "$REPO" archive "$COMMIT" apple | tar -x -C "$OUT/src"
quietly build xcodebuild archive -quiet -project "$OUT/src/apple/SimpleVideoEditor.xcodeproj" -scheme SimpleVideoEditor \
    -configuration Release -destination 'generic/platform=macOS' -archivePath "$OUT/app.xcarchive" -derivedDataPath "$OUT/dd" ARCHS=arm64
options export "$OUT/export.plist"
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

options upload "$OUT/upload.plist"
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
shasum -a 256 "$ZIP"
cat << END

Nothing has been published. Try the app in $OUT/unpacked first. Then push the commit and publish it with:

  gh release create mac-v$V "$ZIP" --target $COMMIT --title "$NAME $V for Mac" --notes-file notes-mac-$V.md
END
