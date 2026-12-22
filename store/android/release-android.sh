#!/bin/bash
# Builds the Android release from one commit: an APK for GitHub and an app bundle for Google Play. It publishes nothing.
#
#   release-android.sh COMMIT EMPTY_FOLDER        (run it from inside the repository)
#
# The key comes from RELEASE_KEYSTORE (the file), RELEASE_KEYSTORE_PASSWORD, RELEASE_KEY_ALIAS and RELEASE_KEY_PASSWORD.
# Needs check-apk.sh beside it, and more than 3 GB of free memory. On a small Mac, close the Android emulator first.

set -euo pipefail
stop() { echo "$*" >&2; exit 1; }
fingerprint() { openssl x509 -noout -fingerprint -sha256 | sed 's/.*=//; s/://g' | tr A-F a-f; }
[ $# = 2 ] || stop "Usage: release-android.sh COMMIT EMPTY_FOLDER"
HERE=$(cd "$(dirname "$0")" && pwd)
export ANDROID_HOME=${ANDROID_HOME:-$HOME/Library/Android/sdk}
TOOLS=$(ls -d "$ANDROID_HOME"/build-tools/* 2> /dev/null | sort -V | tail -1) || true
[ -x "$TOOLS/apksigner" ] || stop "Can't find the Android SDK's build tools in $ANDROID_HOME."
[ -x "$HERE/check-apk.sh" ] || stop "check-apk.sh has to be in $HERE."

# The key, before anything slow. Android only installs an update that has the same key as the version before it,
# so whatever signs the first release has to sign all later ones, on GitHub and on Google Play.

missing=
for v in RELEASE_KEYSTORE RELEASE_KEYSTORE_PASSWORD RELEASE_KEY_ALIAS RELEASE_KEY_PASSWORD; do
    [ -n "${!v:-}" ] || missing="$missing $v"
done
[ -z "$missing" ] || stop "The signing key is incomplete. Not set:$missing"
[ -f "$RELEASE_KEYSTORE" ] || stop "RELEASE_KEYSTORE is $RELEASE_KEYSTORE, but there's no such file."
RELEASE_KEYSTORE=$(cd "$(dirname "$RELEASE_KEYSTORE")" && pwd)/$(basename "$RELEASE_KEYSTORE")    # Gradle works in another folder.

key=(-keystore "$RELEASE_KEYSTORE" -storepass:env RELEASE_KEYSTORE_PASSWORD -alias "$RELEASE_KEY_ALIAS")
cert=$(keytool -exportcert -rfc "${key[@]}" 2>&1) || stop "Can't read the key. $cert"
# Sign some file and throw the result away. A wrong key password would otherwise only show at the end of the build, and keytool ignores it.
jarsigner "${key[@]:0:4}" -keypass:env RELEASE_KEY_PASSWORD -signedjar /dev/null "$TOOLS/lib/apksigner.jar" "$RELEASE_KEY_ALIAS" > /dev/null 2>&1 < /dev/null ||
    stop "RELEASE_KEY_PASSWORD doesn't open the key."
KEY=$(fingerprint <<< "$cert")
about=$(openssl x509 -noout -text <<< "$cert")
[[ "$about" != *"Android Debug"* ]] || stop "RELEASE_KEYSTORE holds a debug key. A release needs a key of its own."
# Google Play's rules for a key that we bring ourselves: RSA with 2048 bits or more, and valid past 22 October 2033.
bits=$(sed -nE 's/.*Public-Key: \(([0-9]+) bit.*/\1/p' <<< "$about")
[[ "$about" == *"Public Key Algorithm: rsaEncryption"* ]] && [ "${bits:-0}" -ge 2048 ] || stop "Google Play won't take this key later. It has to be RSA with 2048 bits or more."
openssl x509 -noout -checkend $((2013638400 - $(date +%s))) <<< "$cert" > /dev/null || stop "Google Play won't take this key later. It has to be valid past 22 October 2033."

REPO=$(git rev-parse --show-toplevel 2> /dev/null) || stop "Run this from inside the repository."
COMMIT=$(git -C "$REPO" rev-parse --verify --quiet "$1^{commit}") || stop "There's no commit $1."
git -C "$REPO" cat-file -e "$COMMIT:android/gradlew" 2> /dev/null || stop "Commit $COMMIT has no Android app in it."

OUT=$2
[ -z "$(ls -A "$OUT" 2> /dev/null)" ] || stop "$OUT isn't empty."
mkdir -p "$OUT/src"
OUT=$(cd "$OUT" && pwd)

# Build what is in the commit, never what is in the working folder. Without the build cache, nothing from earlier builds
# gets in. The configuration cache and the daemon stay off because both could hold on to the passwords.

git -C "$REPO" archive "$COMMIT" | tar -x -C "$OUT/src"
(cd "$OUT/src/android" && sh ./gradlew --no-daemon --no-configuration-cache --no-build-cache :app:assembleRelease :app:bundleRelease)
BUILT=$OUT/src/android/app/build/outputs
apk=$BUILT/apk/release/app-release.apk
aab=$BUILT/bundle/release/app-release.aab
[ -f "$apk" ] && [ -f "$aab" ] || stop "The build made no signed APK or no bundle. Does build.gradle.kts use the RELEASE_ variables?"

sig=$("$TOOLS/apksigner" verify --print-certs "$apk") || stop "The APK has no valid signature."
[[ "$sig" != *"Android Debug"* ]] || stop "The APK was signed with a debug key instead of RELEASE_KEYSTORE. Don't publish it."
[[ "$sig" == *"SHA-256 digest: $KEY"* ]] || stop "The APK was signed with a different key from the one in RELEASE_KEYSTORE. Don't publish it."
[ "$(keytool -printcert -rfc -jarfile "$aab" 2> /dev/null | fingerprint)" = "$KEY" ] || stop "The bundle wasn't signed with the key in RELEASE_KEYSTORE."

V=$("$TOOLS/aapt2" dump badging "$apk" | sed -nE "s/^package: .* versionName='([^']*)'.*/\1/p")
[[ "$V" =~ ^[0-9]+(\.[0-9]+)+$ ]] || stop "The version in the app is \"$V\", which isn't the version of a release."
echo
"$HERE/check-apk.sh" "$apk" || stop "The APK failed a check, so it didn't get its release name. It's in $apk."

NAME=simple_video_editor-$V-android
NOTES=$HERE/notes-android-$V.md
cp "$apk" "$OUT/$NAME.apk"
cp "$aab" "$OUT/$NAME.aab"
names=$BUILT/mapping/release/mapping.txt    # Only there if the build shortens the names in the code.
[ ! -f "$names" ] || cp "$names" "$OUT/$NAME-mapping.txt"
cd "$OUT"

echo
echo "commit   $COMMIT"
echo "folder   $OUT"
shasum -a 256 "$NAME.apk" "$NAME.aab"
echo
echo "Nothing has been published."
[ ! -f "$NAME-mapping.txt" ] || echo "Keep $NAME-mapping.txt: crash reports can't be read without it."
if [ ! -f "$NOTES" ]; then echo "The release notes are missing. They belong in $NOTES."
elif grep -q -F '**[' "$NOTES"; then echo "The release notes still have places to fill in: $NOTES"; fi
cat << END
Try the APK on a phone first. Then push the commit and publish it from inside the repository with:

  gh release create android-v$V --target $COMMIT --title "simple_video_editor $V for Android" --latest=false --notes-file "$NOTES" "$OUT/$NAME.apk"

$NAME.aab is for Google Play.
END
