#!/bin/zsh
# Builds a separate test copy, drives it with real events and prints the results. Usage: Tests/run.sh <empty temp folder> [folder of videos]
set -e
cd "$(dirname "$0")/.."
T="$1"; APP="$T/sve_test.app"
mkdir -p "$T"; rm -rf "$APP" "$T/log.txt"; ditto build/simple_video_editor.app "$APP"
swiftc -O -D DRIVE -swift-version 5 -enable-bare-slash-regex -parse-as-library -target arm64-apple-macos15.0 Sources/*.swift Tests/Drive.swift -o "$APP/Contents/MacOS/simple_video_editor" 2>&1 | grep error: || true
plutil -replace CFBundleIdentifier -string local.simplevideoeditor.test "$APP/Contents/Info.plist"
plutil -replace CFBundleName -string sve_test "$APP/Contents/Info.plist"
codesign --force -s - "$APP"
# Work on copies outside Downloads, so macOS has no permission to ask for. (Copies take no extra space on APFS.)
mkdir -p "$T/videos"; cp -cn "${2:-$HOME/Downloads/YouTube}"/*.mp4(N) "$T/videos/" || true
open -n -g --env SIMPLE_VIDEO_EDITOR_HOME="$T/home$RANDOM" --env DRIVE_LOG="$T/log.txt" "$APP" --args -folder "$T/videos"
# macOS can take a while to check a freshly built app before it starts.
for i in {1..60}; do [ -f "$T/log.txt" ] && break; sleep 1; done
for i in {1..70}; do sleep 1; grep -q DONE "$T/log.txt" 2>/dev/null && break; done
sleep 1; cat "$T/log.txt"
