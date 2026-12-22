# Tools for the Google Play pictures, from an Android 17 emulator that runs the release file.
#
#   source pictures.sh emulator-5580 FOLDER        then: before; add "Balloon festival"; shot 1-library; …; after
#
# How the pictures were made (22 December 2026, first with 1.0 and again with 1.1, the two of the export window with 1.1.1):
# - The videos come from ../footage/make.sh and lie in the emulator's Movies folder. "Sunday match" stays out, because
#   Google can reject an app whose pictures look made for children. ../footage/dates.py gives them different dates;
#   Android only reads a file again after its change time differs, so touch it and scan the folder.
# - The app shows the video that was added last on top. Order: Harbor lights, Night drive, First snow, Northern lights,
#   Evening at the lake, Fireworks over the bay, Balloon festival.
# - Library without clips. Then one clip from each video except Harbor lights. Watching: Balloon festival, while it plays.
#   Trimming: Fireworks over the bay, Loud moments, the playhead on the strip where the rockets burst (1:21).
#   Clip list: one clip at 0.5x and one muted, music, and a crossfade. The third clip starts at 1:21, so that its small
#   picture shows the rockets. Export: undo all four, so that "Original" is offered, then 1080p.
# - Tablet pictures: call "tablet" after "before", then library, watching, trimming and export again. Google takes at least
#   four of them, 16:9, with 1080 to 7680 pixels on each side. The clip list has its place at the side there.
# - Google takes 24-bit PNG without transparency, at most 2.3 times as long as wide. It only features apps with 16:9 or 9:16
#   pictures of at least 1080 pixels, so the phone's 1080x2400 becomes 1080x1920.
# - The recording for the background work form: adb shell screenrecord with six clips of 8 seconds, 1080p. It takes the emulator
#   two minutes, and screenrecord stops after three. To make the app ask about notifications again: pm revoke, then
#   pm clear-permission-flags ... user-set user-fixed. "cmd statusbar expand-notifications" opens them, a swipe doesn't.
# - Run all of this from a file with "bash FILE < /dev/null". Otherwise adb reads the rest of the commands itself.
# - The panel with the clips covers everything below 1380, so scroll a video above it before you tap its name.

E=$1 P=$2 APP=io.github.lowkeyspectator.simplevideoeditor
a() { adb -s "$E" "$@"; }
demo() { a shell am broadcast -a com.android.systemui.demo "$@" > /dev/null; }
# A full battery, Wi-Fi and 9:41 at the top. Every new screen size needs it again.
bar() {
    demo -e command enter; demo -e command clock -e hhmm 0941; demo -e command battery -e level 100 -e plugged false
    demo -e command network -e wifi show -e level 4 -e fully true; demo -e command network -e mobile hide; demo -e command notifications -e visible false
}
before() { a shell wm size 1080x1920; a shell cmd uimode night yes > /dev/null; a shell settings put global sysui_demo_allowed 1; bar; }
# Three buttons at the bottom would bring a bar with the icons of other apps on a screen this wide, so gestures replace them.
buttons() { a shell cmd overlay enable-exclusive --category "com.android.internal.systemui.navbar.$1"; }
tablet() { demo -e command exit; buttons gestural; a shell wm size 2560x1440; a shell wm density 320; sleep 6; bar; }
after() {
    demo -e command exit; a shell settings put global sysui_demo_allowed 0; a shell cmd uimode night no > /dev/null
    a shell wm size reset; a shell wm density reset; buttons threebutton
}

# Lists what is on the screen, or finds the middle of what says TEXT.
ui() {
    a exec-out uiautomator dump /dev/tty 2> /dev/null > "$P/ui.xml"
    python3 -I - "$P/ui.xml" "$@" << 'PY'
import html, re, sys
page = open(sys.argv[1], encoding='utf-8', errors='replace').read()
want = sys.argv[2].lower() if len(sys.argv) > 2 else None
hits = []
for node in re.findall(r'<node [^>]*>', page):
    get = lambda key: html.unescape((re.search(r'\b' + key + r'="([^"]*)"', node) or ['', ''])[1])
    text, b = get('text') or get('content-desc'), [int(x) for x in re.findall(r'-?\d+', get('bounds'))]
    if not text or len(b) < 4: continue
    x, y = (b[0] + b[2]) // 2, (b[1] + b[3]) // 2
    if want is None: print(f'{x:5}{y:6}  {text[:90]!r}')
    elif want in text.lower(): hits.append((text.lower() != want, x, y))    # the exact words come first
if want is not None:
    if not hits: sys.exit(f'Nothing on the screen says {want!r}.')
    print(*min(hits, key=lambda h: h[0])[1:])
PY
}
tap() { local at; at=$(ui "$1") || return 1; a shell "input tap $at"; }
shot() { a exec-out screencap -p > "$P/$1-raw.png" && python3 -c "from PIL import Image; import sys; Image.open(sys.argv[1]).convert('RGB').save(sys.argv[2], optimize=True)" "$P/$1-raw.png" "$P/$1.png"; }
# Adds one video through Files, because the photo picker doesn't hand over names. Open the Movies folder there once by hand first.
add() {
    local at n
    tap "Add videos"; sleep 1.5; tap "Files"; sleep 3
    for n in 1 2 3 4; do
        if at=$(ui "$1.mp4" 2> /dev/null) && [ "${at#* }" -lt 1760 ]; then a shell input tap 90 "${at#* }"; sleep 1; tap "Select"; sleep 6; return; fi
        a shell input swipe 540 1400 540 900 600; sleep 1.2
    done
    echo "Didn't find $1."; return 1
}
