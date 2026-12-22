#!/bin/bash
# Checks an Android app file (APK) before people get it. It only reads the file.
#
#   check-apk.sh app.apk [the version it should have]
#
# Ends with 0 if every check passed, 1 if any failed, 2 if the file couldn't be checked at all.
# KEEP_OUT="one name,another" looks for more words that must not be inside, such as a business name.

set -u
ID=io.github.lowkeyspectator.simplevideoeditor
MIN=29       # Android 10
TARGET=36    # The lowest that Google Play takes from new apps since 31 August 2026
KEY=6500c6835e353e21e760f42b62f88eaf722d7eab7abde6411b0b45363903a64f    # The lasting key's SHA-256 fingerprint, which anyone may see. A file signed with any other key fails.
ALLOWED="FOREGROUND_SERVICE FOREGROUND_SERVICE_MEDIA_PROCESSING FOREGROUND_SERVICE_DATA_SYNC
         WAKE_LOCK POST_NOTIFICATIONS POST_PROMOTED_NOTIFICATIONS"

stop() { echo "$*" >&2; exit 2; }
failed=0
pass() { printf 'PASS  %-17s %s\n' "$1" "$2"; }
fail() { printf 'FAIL  %-17s %s\n' "$1" "$2"; failed=$((failed + 1)); }

APK=${1:-} WANT=${2:-}
[ -n "$APK" ] || stop "Usage: check-apk.sh app.apk [the version it should have]"
[ -f "$APK" ] || stop "There's no file $APK."
SDK=${ANDROID_HOME:-$HOME/Library/Android/sdk}
TOOLS=$(ls -d "$SDK"/build-tools/* 2>/dev/null | sort -V | tail -1)
for t in aapt2 apksigner zipalign; do
    [ -x "$TOOLS/$t" ] || stop "Can't find $t in $SDK/build-tools. Set ANDROID_HOME to the Android SDK's folder."
done
info=$("$TOOLS/aapt2" dump badging "$APK" 2>/dev/null) || stop "$APK can't be read as an Android app."
value() { sed -nE "s/$1/\1/p" <<< "$info" | head -1; }

id=$(value "^package: name='([^']*)'.*")
echo "$(basename "$APK"), named \"$(value "^application: label='([^']*)'.*")\" on the phone"
echo

# The signature and who made it

sig=$("$TOOLS/apksigner" verify --verbose --print-certs "$APK" 2>&1) && valid=yes || valid=
owner=$(sed -nE 's/.*certificate DN: (.*)/\1/p' <<< "$sig" | sort -u)
print=$(sed -nE 's/.*certificate SHA-256 digest: (.*)/\1/p' <<< "$sig" | sort -u)
if [ -n "$valid" ]; then
    pass signature "valid ($(sed -nE 's/^Verified using (v[0-9.]+) scheme.*: true$/\1/p' <<< "$sig" | paste -sd ' ' -))"
else
    fail signature "$(grep -m1 ERROR <<< "$sig" || echo "can't be read")"
fi
if [ -z "$print" ]; then fail "signing key" "unknown without a valid signature"
elif [[ "$owner" == *"Android Debug"* ]]; then fail "signing key" "a debug key, which is only for testing"
elif [ -n "$KEY" ] && [ "$print" != "$KEY" ]; then fail "signing key" "not the lasting key, so nobody could update to this file"
else pass "signing key" "not a debug key"; fi

# What the app says about itself

if [ "$id" = "$ID" ]; then pass "application id" "$id"; else fail "application id" "$id, but it should be $ID"; fi

version=$(value "^package: .* versionName='([^']*)'.*") code=$(value "^package: .* versionCode='([^']*)'.*")
if [ -n "$WANT" ] && [ "$version" != "$WANT" ]; then fail version "$version ($code), but it should be $WANT"
elif [[ "$version" =~ ^[0-9]+(\.[0-9]+)+$ ]] && [ "$code" -ge 1 ] 2>/dev/null; then pass version "$version ($code)"
else fail version "\"$version\" ($code) isn't the version of a release"; fi

min=$(value "^minSdkVersion:'([^']*)'.*") target=$(value "^targetSdkVersion:'([^']*)'.*")
if [ "$min" = "$MIN" ]; then pass "minimum Android" "API $min"; else fail "minimum Android" "API $min, but it should be $MIN"; fi
if [ "$target" -ge "$TARGET" ] 2>/dev/null; then pass "target Android" "API $target"
else fail "target Android" "API ${target:-missing}, but it should be $TARGET or higher"; fi

if grep -q '^application-debuggable' <<< "$info"; then fail "release build" "debuggable, so it's a test build"
elif grep -q '^testOnly' <<< "$info"; then fail "release build" "marked as test-only, which phones refuse to install"
else pass "release build" "not debuggable"; fi

# What the app may do. Libraries can add permissions of their own, so this reads the finished file.

allowed() {
    local a
    [ "$1" != android.permission.INTERNET ] || return 1    # Whatever the list says.
    [ "$1" != "$id.DYNAMIC_RECEIVER_NOT_EXPORTED_PERMISSION" ] || return 0    # AndroidX adds it. It only guards the app itself.
    for a in $ALLOWED; do [ "$1" != "android.permission.$a" ] || return 0; done
    return 1
}
count=0 extra=0 list= internet=
while read -r name max; do
    [ -n "$name" ] || continue
    note=${max:+ (up to API $max)}
    if ! allowed "$name"; then note="$note  <- not allowed"; extra=$((extra + 1)); fi
    [ "$name" != android.permission.INTERNET ] || internet=yes
    list="$list$(printf '%24s' '')${name#android.permission.}$note"$'\n'
    count=$((count + 1))
done <<< "$("$TOOLS/aapt2" dump permissions "$APK" |
    sed -nE "s/^uses-permission[^:]*: name='([^']*)'(.* maxSdkVersion='([0-9]+)')?.*/\1 \3/p" | sort -u)"
if [ -z "$internet" ]; then pass "no internet" "INTERNET isn't asked for"
else fail "no internet" "the app asks for INTERNET, which it must never have"; fi
if [ "$extra" = 0 ]; then pass permissions "$count, all allowed"; else fail permissions "$extra of $count not allowed"; fi
printf '%s' "$list"
[ "$extra" = 0 ] || echo "                        If a library added one, take it out in AndroidManifest.xml with tools:node=\"remove\"."

# What is inside

python3 -I - "$APK" "$TOOLS/zipalign" "$id" <<'PY'
import os, re, struct, subprocess, sys, zipfile

apk, zipalign, app = sys.argv[1:]
try:
    archive = zipfile.ZipFile(apk)
    inside = [(name, archive.read(name)) for name in archive.namelist()]
except zipfile.BadZipFile as e:
    print(f'FAIL  contents          damaged: {e}')
    sys.exit(1)
failed = 0

def say(name, bad, good):
    global failed
    failed += bool(bad)
    print(f'FAIL  {name:17} {len(bad)} found' if bad else f'PASS  {name:17} {good}')
    for line in bad[:20]: print(' ' * 24 + line)

# Newer phones use memory pages of 16 KB, and Google Play asks for this. It only concerns 64-bit libraries.
# The rules are from https://developer.android.com/guide/practices/page-sizes
PAGE, LOAD, RELRO, WRITABLE = 1 << 14, 1, 0x6474e552, 2
libraries, bad = [], []
for name, data in inside:
    if data[:4] != b'\x7fELF': continue
    libraries.append(name)
    if data[4] != 2: continue
    table, = struct.unpack_from('<Q', data, 32)
    size, count = struct.unpack_from('<HH', data, 54)
    parts = [struct.unpack_from('<IIQQQQQQ', data, table + i * size) for i in range(count)]
    loads = [(flags, start, start + length, align) for kind, flags, _, start, _, _, length, align in parts if kind == LOAD]
    if any(align % PAGE for *_, align in loads): bad.append(f'{name}: made for pages of {min(l[3] for l in loads)} bytes')
    for kind, _, _, start, _, _, length, _ in parts:
        end = start + length
        if kind == RELRO and end % PAGE and any(f & WRITABLE and a <= start < b and b != end for f, a, b, _ in loads):
            bad.append(f'{name}: its read-only data ends inside a page')
run = subprocess.run([zipalign, '-c', '-P', '16', '-v', '4', apk], capture_output=True, text=True)
places = [line.split(None, 1)[1] for line in run.stdout.splitlines() if '(BAD' in line]
if run.returncode and not places: places = ['zipalign says that the file is not aligned']
say('16 KB pages', bad + places, ', '.join(sorted({n.split('/')[-1] for n in libraries})) or 'no native libraries')

# Everything in here can be read by anyone, so nothing in it should come from the computer it was built on.
whole = open(apk, 'rb').read()
end = whole.rfind(b'APK Sig Block 42')
if end > 8: inside.append(('the certificate', whole[end + 8 - struct.unpack_from('<Q', whole, end - 8)[0]:end]))
inside.append(('the list of files', '\n'.join(archive.namelist()).encode()))

def ask(*command):
    try: return subprocess.run(command, capture_output=True, text=True).stdout.splitlines()
    except OSError: return []

people = ask('id', '-un') + ask('id', '-F') + ask('git', 'config', '--get-all', 'user.name')
names = {w for p in people for w in [p, *p.split()]} | {m.split('@')[0] for m in ask('git', 'config', '--get-all', 'user.email')}
names |= set(ask('scutil', '--get', 'ComputerName'))
# Short names turn up inside libraries by chance. A name in the application id is public anyway.
names = {n for n in names if len(n) > 4 and n.lower() not in app.lower()} | {w.strip() for w in os.environ.get('KEEP_OUT', '').split(',') if w.strip()}
looks = [rb'(?<![\w.-])/(?:Users|home)/[\w.-]+[\w/ .+-]*', rb'(?<![A-Za-z])[A-Za-z]:[\\/]+Users[\\/]+[\w.-]+', rb'/(?:private/(?:tmp|var)|var/folders)/[\w.-]+[\w/ .+-]*',
         rb'[\w.%+-]{2,}@[A-Za-z0-9][\w-]+(?:\.[\w-]+)*\.[A-Za-z]{2,}']
# Whole words only, and not from the list of web address endings (com|net|org) that AndroidX brings along.
looks = [re.compile(p) for p in looks] + [re.compile(rb'(?<![A-Za-z0-9|])' + re.escape(n).replace(r'\ ', '[ ._-]?').encode() + rb'(?![A-Za-z0-9|])', re.I) for n in names]
wide = re.compile(rb'(?:[ -~]\0){4,}')    # Android keeps some texts with two bytes a letter.
found = []
for name, data in inside:
    text = data + b'\n' + b'\n'.join(m.group()[::2] for m in wide.finditer(data))
    found += sorted({f'{name}: {m.group()[:90].decode("utf-8", "replace")}' for look in looks for m in look.finditer(text)})
say('personal data', found, f'no home folders, email addresses or names ({len(names)} tried)')
sys.exit(failed)
PY
failed=$((failed + $?))

# To compare with other files, and for the release page

echo
echo "key owner     ${owner:-none}"
echo "fingerprint   ${print:-none}"
echo "size          $(($(wc -c < "$APK"))) bytes"
echo "SHA-256       $(shasum -a 256 < "$APK" | cut -d' ' -f1)"
echo
if [ "$failed" = 0 ]; then echo "Every check passed."; else echo "Failed: $failed"; exit 1; fi
