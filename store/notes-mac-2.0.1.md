Pick the best moments out of long videos and join them into one highlights video.

**Needs:** a Mac with Apple silicon and macOS 15 or later. Tested on macOS 27.3.

## Fixed in 2.0.1

Version 2.0 could delete its own copy of a clip that you had just added, if your Mac was busy while the app opened. That can't happen any more. The rest of the app is the same as in 2.0.

**If you used 2.0:** open 2.0.1 once before you delete any original videos. It makes missing copies again, as long as the original is still there.

## Install

1. Download `simple_video_editor-2.0.1-mac.zip` below, open it, and move **simple_video_editor** to your Applications folder. If you have version 2.0, replace it. Your highlights stay.
2. Open the app. macOS asks once if you want to open something downloaded from the internet. Click **Open**.
3. The app lists the videos in your Downloads folder, so macOS asks for permission. You can choose another folder from the **…** menu.

The app is signed, and Apple has checked it for malware (notarized).

## What it does

- **Keeps a moment in one click.** Watch until just after it, then click **Add last 8 seconds**. Trim, split and reorder clips afterwards.
- **Finds loud moments**, such as cheers, and lets you jump between them.
- **Exports without quality loss.** "Original" copies the picture and sound untouched. You can also choose 1080p, 720p or 480p, or 4K for 4K footage.
- **Fits any shape:** wide, upright, square or 4:5, as HEVC or as H.264 for older devices.
- **Changes the speed and volume of each clip.**
- **Keeps its own copy of the footage each clip uses**, so you can delete the original videos.

Your videos stay on your Mac. The app doesn't connect to the internet or collect anything.

## Known problems

- **"Original" exports show wrong pictures around the cuts on Windows**, and start a moment late. Choose 1080p for videos that will be watched there. In tests on Windows 11, 1080p exports showed the right pictures.
- **"Original" exports that join footage from different cameras can break on Android.** In a test on an Android 17 emulator, the first clip was black with broken blocks. The same clips exported in 1080p played correctly, so choose that instead.
- **HDR footage loses its HDR colours** in every quality except "Original", so it can look different.

More details are in the [review](https://github.com/lowkeyspectator/simple_video_editor/blob/mac-v2.0.1/docs/REVIEW.md). Please report anything else under [Issues](https://github.com/lowkeyspectator/simple_video_editor/issues).

