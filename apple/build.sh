#!/bin/zsh
# Builds "simple_video_editor.app" next to this script.
set -e
cd "$(dirname "$0")"
APP="build/simple_video_editor.app"
rm -rf build; mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
swiftc -O -swift-version 5 -enable-bare-slash-regex -parse-as-library -target arm64-apple-macos15.0 \
  Sources/*.swift -o "$APP/Contents/MacOS/simple_video_editor"
# The icon for macOS 26 and later, and a plain picture of it for macOS 15.
xcrun actool Resources/AppIcon.icon --compile "$APP/Contents/Resources" --app-icon AppIcon --platform macosx \
  --minimum-deployment-target 15.0 --output-partial-info-plist build/icon.plist --errors --warnings > build/icon.log || { cat build/icon.log; exit 1; }
cat > "$APP/Contents/Info.plist" <<'P'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleName</key><string>simple_video_editor</string>
<key>CFBundleIdentifier</key><string>io.github.lowkeyspectator.simplevideoeditor</string>
<key>CFBundleExecutable</key><string>simple_video_editor</string>
<key>CFBundleIconFile</key><string>AppIcon</string>
<key>CFBundleIconName</key><string>AppIcon</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleShortVersionString</key><string>2.2.1</string>
<key>CFBundleVersion</key><string>14</string>
<key>LSApplicationCategoryType</key><string>public.app-category.video</string>
<key>LSMinimumSystemVersion</key><string>15.0</string>
<key>NSHighResolutionCapable</key><true/>
<key>NSDownloadsFolderUsageDescription</key><string>simple_video_editor lists the videos in your Downloads folder.</string>
</dict></plist>
P
codesign --force --options runtime -s - "$APP"
echo "Built $APP"
