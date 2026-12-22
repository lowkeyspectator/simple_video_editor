#!/bin/bash
# Checks a built iPhone app for what Apple's upload check rejects, as far as that's possible without an account.
# Anyone can read what's inside an app, so nothing in it should come from the computer it was built on.
# Short names are left out, because they turn up inside ordinary words.
private_text() {
    local n words=(-e /Users/ -e /private/tmp/ -e /var/folders/)
    for n in "$(id -un)" "$(id -F)" "$(scutil --get ComputerName 2> /dev/null)"; do [ ${#n} -lt 5 ] || words+=(-e "$n"); done
    grep -iF "${words[@]}" | sort -u | head -5
}
A="$1"; P="$A/Info.plist"; bad=0
get() { /usr/libexec/PlistBuddy -c "Print :$1" "$P" 2>/dev/null; }
ok() { echo "ok    $1"; }; no() { echo "WRONG $1"; bad=$((bad+1)); }
want() { local v; v="$(get "$1")"; if [ "$v" = "$2" ]; then ok "$1 = $v"; else no "$1 is '$v', expected '$2'"; fi; }
want CFBundleIdentifier io.github.lowkeyspectator.simplevideoeditor
get CFBundleShortVersionString | grep -qE '^[0-9]+(\.[0-9]+){0,2}$' && ok "version $(get CFBundleShortVersionString) ($(get CFBundleVersion))" || no "version number"
echo "      name under the icon: $(get CFBundleDisplayName) / $(get CFBundleName), smallest system: $(get MinimumOSVersion), built with $(get DTSDKName), $(get DTPlatformVersion)"
want ITSAppUsesNonExemptEncryption false
want CFBundleIcons:CFBundlePrimaryIcon:CFBundleIconName AppIcon
/usr/libexec/PlistBuddy -c "Print :UILaunchScreen" "$P" >/dev/null 2>&1 && ok "launch screen" || no "launch screen missing"
n=$(get UISupportedInterfaceOrientations~ipad | grep -c UIInterfaceOrientation); [ "$n" = 4 ] && ok "iPad turns all 4 ways" || no "iPad orientations: $n of 4"
get UIDeviceFamily | tr -d '\n ' | sed 's/^/      device families /'; echo
BIN="$A/$(get CFBundleExecutable)"; lipo -archs "$BIN" | grep -qx arm64 && ok "arm64 only" || no "processors: $(lipo -archs "$BIN")"
[ -d "$A/Frameworks" ] && echo "      frameworks inside: $(ls "$A/Frameworks")" || ok "nothing from anyone else inside"
# The icon must have no see-through parts.
T="$(mktemp -d)"; xcrun assetutil --info "$A/Assets.car" > "$T/a.json" 2>/dev/null
python3 -I - "$T/a.json" <<'PY' || bad=$((bad+1))
import json,sys
a=[x for x in json.load(open(sys.argv[1])) if x.get("AssetType") in("Icon Image","MultiSized Image","Image") and "AppIcon" in str(x.get("Name"))]
big=[x for x in a if x.get("PixelWidth",0)>=1024]; clear=[x for x in a if x.get("Opaque") is False]
print(("ok   " if big else "WRONG"),"icon of 1024 px in the catalogue:",len(big)); print(("ok   " if not clear else "WRONG"),"icons with see-through parts:",len(clear)); sys.exit(0 if big and not clear else 1)
PY
# Every use of a "required reason" API needs its reason in the privacy file.
X="$A/PrivacyInfo.xcprivacy"; [ -f "$X" ] && plutil -lint -s "$X" && ok "privacy file is valid" || no "privacy file missing or broken"
declared="$(plutil -convert json -o - "$X" 2>/dev/null)"
{ nm -u "$BIN"; strings -a "$BIN"; } > "$T/s.txt" 2>/dev/null
need() { local hits; hits="$(grep -oE "$2" "$T/s.txt" | sort -u | tr '\n' ' ')"; if [ -n "$hits" ]; then echo "$declared" | grep -q "$1" && ok "$1 declared (uses $hits)" || no "$1 NOT declared, but the app uses: $hits"; else echo "$declared" | grep -q "$1" && echo "      $1 declared but not found in the app" || ok "$1 not used"; fi; }
need UserDefaults 'NSUserDefaults|_OBJC_CLASS_\$_NSUserDefaults|12UserDefaults'
need FileTimestamp 'contentModificationDate|creationDateKey|NSURLContentModificationDateKey|NSURLCreationDateKey|NSFileModificationDate|NSFileCreationDate|^_(f|l)?stat$|_fstatat|_getattrlist(bulk)?'
need SystemBootTime 'systemUptime|_mach_absolute_time|_mach_continuous_time'
need DiskSpace 'NSURLVolumeAvailableCapacity[A-Za-z]*|volumeAvailableCapacity[A-Za-z]*|NSFileSystemFreeSize|NSFileSystemSize|_statfs|_statvfs|_fstatfs'
need ActiveKeyboards 'activeInputModes'
# Asking for something private without explaining why is rejected.
use() { if grep -qE "$1" "$T/s.txt"; then [ -n "$(get "$2")" ] && ok "$2: $(get "$2")" || no "uses $1 without $2"; fi; }
use 'PHPhotoLibrary|PHAssetCreationRequest' NSPhotoLibraryAddUsageDescription
use 'AVCaptureDevice|AVCaptureSession' NSCameraUsageDescription
use 'requestRecordPermission|AVAudioRecorder' NSMicrophoneUsageDescription
use 'MPMediaLibrary|MPMediaQuery|MPMediaPicker' NSAppleMusicUsageDescription
use 'CLLocationManager' NSLocationWhenInUseUsageDescription
grep -qiE 'UIWebView|NSURLSession|URLSession|CFSocket|_getaddrinfo|nw_connection_create' "$T/s.txt" && echo "      network code found: $(grep -oiE 'UIWebView|NSURLSession|URLSession|CFSocket|_getaddrinfo|nw_connection_create' "$T/s.txt" | sort -u | tr '\n' ' ')" || ok "no network code"
/usr/libexec/PlistBuddy -c "Print :CFBundleDocumentTypes" "$P" >/dev/null 2>&1 && { [ -n "$(get LSSupportsOpeningDocumentsInPlace)" ] && ok "opens documents, and says if in place" || no "document types without LSSupportsOpeningDocumentsInPlace"; }
private="$(private_text < "$T/s.txt")"; [ -z "$private" ] && ok "no private text inside" || no "private text inside: $private"
rm -rf "$T"; echo; [ $bad = 0 ] && echo "Nothing wrong found." || echo "$bad things to fix."
