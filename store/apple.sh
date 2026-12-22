# What release-mac.sh and release-ios.sh have in common. Not a script by itself.
# They set OUT, the folder for everything they make.

stop() { echo "$*" >&2; exit 1; }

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
# options METHOD DESTINATION FILE [KEY that is true]
options() {
    local team
    team=$(defaults export com.apple.dt.Xcode - | python3 -I -c 'import plistlib, sys
p = plistlib.loads(sys.stdin.buffer.read())
teams = sorted({t["teamID"] for v in p["IDEProvisioningTeamByIdentifier"].values() for t in v if not t["isFreeProvisioningTeam"]})
sys.exit("Xcode is signed in to more than one team.") if len(teams) > 1 else print(teams[0])') || stop "Can't tell which developer team to sign with. Is Xcode signed in?"
    cat > "$3" << END
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>method</key><string>$1</string>
<key>destination</key><string>$2</string>
<key>signingStyle</key><string>automatic</string>
<key>teamID</key><string>$team</string>
${4:+<key>$4</key><true/>}
</dict></plist>
END
}
