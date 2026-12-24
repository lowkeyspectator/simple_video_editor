#!/bin/bash
# Builds the iPhone and iPad app from one commit, checks it and signs it for the App Store.
# With UPLOAD=test it also uploads it to App Store Connect, marked so that only people from your own team there can
# ever get it. With UPLOAD=store the same build can later go to other testers and into the App Store.
#
#   release-ios.sh COMMIT EMPTY_FOLDER        (run it from inside the repository)
#
# Needs Xcode, signed in to the developer account that the app belongs to. The first run registers the app's
# identifier there and makes a certificate for the App Store. The upload also needs the app's entry in App Store Connect.
# DRY=1 stops after the checks, before anything is signed or sent.
# While the Mac's screen is locked, Xcode can't sign. WAIT=1 waits until somebody unlocks it.

set -euo pipefail
source "$(dirname "$0")/apple.sh"
[ $# = 2 ] || stop "Usage: release-ios.sh COMMIT EMPTY_FOLDER"
HERE=$(cd "$(dirname "$0")" && pwd)
REPO=$(git rev-parse --show-toplevel 2> /dev/null) || stop "Run this from inside the repository."
COMMIT=$(git -C "$REPO" rev-parse --verify --quiet "$1^{commit}") || stop "There's no commit $1."
OUT=$2
[ -z "$(ls -A "$OUT" 2> /dev/null)" ] || stop "$OUT isn't empty."
mkdir -p "$OUT/src"
OUT=$(cd "$OUT" && pwd)

# Build what is in the commit, never what is in the working folder. It gets its signature at the end.
git -C "$REPO" archive "$COMMIT" apple | tar -x -C "$OUT/src"
quietly build xcodebuild archive -quiet -project "$OUT/src/apple/SimpleVideoEditor.xcodeproj" -scheme SimpleVideoEditor \
    -configuration Release -destination 'generic/platform=iOS' -archivePath "$OUT/app.xcarchive" -derivedDataPath "$OUT/dd" CODE_SIGNING_ALLOWED=NO
app=$OUT/app.xcarchive/Products/Applications/simple_video_editor.app
"$HERE/check-ios.sh" "$app" | tee "$OUT/checks.txt"
! grep -q WRONG "$OUT/checks.txt" || stop "Apple would reject this build, so it wasn't sent."
info() { plutil -extract "$1" raw "$app/Info.plist"; }
echo "built     $COMMIT"
echo "version   $(info CFBundleShortVersionString) ($(info CFBundleVersion)). Apple takes each build number only once."
[ -z "${DRY:-}" ] || { echo "Stopped here because of DRY. Nothing was signed or sent."; exit 0; }

locked() { [ "$(ioreg -n Root -d1 -a | plutil -extract IOConsoleLocked raw - 2> /dev/null)" = true ]; }
if locked; then
    [ -n "${WAIT:-}" ] || stop "The Mac's screen is locked, so Xcode can't sign. Unlock it and try again, or use WAIT=1."
    echo "waiting   for somebody to unlock the Mac's screen, since $(date '+%H:%M')"
    while locked; do sleep 10; done
    sleep 10
    echo "unlocked  at $(date '+%H:%M')"
fi

options app-store-connect export "$OUT/export.plist"
quietly sign xcodebuild -exportArchive -archivePath "$OUT/app.xcarchive" -exportPath "$OUT/signed" -exportOptionsPlist "$OUT/export.plist" -allowProvisioningUpdates
ipa=$(echo "$OUT/signed/"*.ipa)
unzip -q "$ipa" -d "$OUT/unpacked"
signed=$(echo "$OUT/unpacked/Payload/"*.app)
codesign --verify --strict "$signed"
[[ "$(codesign -dvv "$signed" 2>&1)" == *"Authority=Apple Distribution"* ]] || stop "The app isn't signed for the App Store."
ends=$(security cms -D -i "$signed/embedded.mobileprovision" | plutil -extract ExpirationDate raw -)
echo "signed    until $ends"
echo "file      $ipa ($(($(stat -f %z "$ipa") / 1024)) KB)"
case ${UPLOAD:-} in
    test) only=testFlightInternalTestingOnly ;;
    store) only= ;;
    *) echo "Nothing was sent. UPLOAD=test or UPLOAD=store also uploads it to App Store Connect."; exit 0 ;;
esac

options app-store-connect upload "$OUT/upload.plist" $only
quietly send xcodebuild -exportArchive -archivePath "$OUT/app.xcarchive" -exportPath "$OUT/upload" -exportOptionsPlist "$OUT/upload.plist" -allowProvisioningUpdates
echo "Sent to App Store Connect. Apple needs a few minutes to process it, and then it appears under TestFlight."
