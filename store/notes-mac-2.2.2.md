Pick the best moments out of long videos and join them into one highlights video.

**Needs:** a Mac with Apple silicon and macOS 15 or later. Tested on macOS 27.3.

## New in 2.2.2

- **A new icon:** an H for Highlights, made of two trimming handles with a play sign between them.
- **An export starts again by itself** if your Mac went to sleep and that stopped it.

## New in 2.2

- **See what an export is doing:** how much time is left, and what the app uses right now. It shows memory, processor and whether your Mac's video chip helps. It also shows how busy the graphics chip is, with all your apps together. The Dock icon shows how far the export is.
- **You can minimize the app while it exports.** The export goes on, and your Mac stays awake until it's done. Keep a MacBook's lid open, because closing it puts the Mac to sleep.
- **Removed clips give their space back.** If you remove all your clips, the app deletes its copies of their footage the second time it starts after that.
- **HDR footage:** the export window now says when it gets normal colours.
- Small text is easier to read, and the clip list leaves the player's controls free when there's room.

## New in 2.1

- **Music.** Click **Add music** under your clips. The song plays under the whole video, repeats if it's shorter, and fades out at the end.
- **Fades between clips:** a crossfade, or a fade through black.
- **The sound shows along the trim strip**, so you can see where it's quiet.
- **Finds videos that were moved.** If a video with the same name and size is in the folder you chose, the app uses it by itself. Otherwise, click **Find video…** on the clip.

## If you used an older version

- **2.0:** open this version once before you delete any original videos. Version 2.0 could lose its own copy of a clip, and this one makes missing copies again, as long as the original is still there.
- **2.0 and 2.0.1:** "Original" exports made with these versions don't play correctly on Windows and Android. Export those videos again if they're meant for Windows or Android.
- **2.1:** in some HEVC videos exported as "Original", jumping to a few of the pictures can fail in Apple's players. Export them again if you want to jump around in them.

## Install

1. Download `simple_video_editor-2.2.2-mac.zip` below, open it, and move **simple_video_editor** to your Applications folder. If you have an earlier version, replace it. Your highlights stay.
2. Open the app. macOS asks once if you want to open something downloaded from the internet. Click **Open**.
3. The app lists the videos in your Downloads folder, so macOS asks for permission. You can choose another folder from the **…** menu.

The app is signed, and Apple has checked it for malware (notarized).

## What it does

- **Keeps a moment in one click.** Watch until just after it, then click **Add last 8 seconds**. Trim, split and reorder clips afterwards.
- **Finds loud moments**, such as cheers, and lets you jump between them.
- **Exports in the best quality.** "Original" copies the recorded picture and sound. Only the pictures right after a cut are encoded again. You can also choose 1080p, 720p or 480p, or 4K for 4K footage.
- **Fits any shape:** wide, upright, square or 4:5, as HEVC or as H.264 for older devices.
- **Changes the speed and volume of each clip.**
- **Keeps its own copy of the footage each clip uses**, so you can delete the original videos.

Your videos stay on your Mac. The app doesn't connect to the internet or collect anything.

## Known problems

- **"Original" hasn't been tried with recordings straight from cameras and phones.** It was tested with footage from Apple's encoders and with 36 videos that come with macOS. If a video looks wrong, choose 1080p and tell us which camera it came from.
- **Playback was only checked on a Mac and on test systems:** a virtual machine with Windows 11, and emulators with Android 10 and 17. It hasn't been tried on a real Windows PC, Android phone, iPhone or iPad, and 10-bit videos not on Android at all.
- **Sleep in the middle of an export was only tested in a simulated way**, not by closing the lid of a MacBook. The export should go on or start again once the Mac is awake. Please report it if it doesn't.
- **Some Windows PCs can't play HEVC.** For those, choose 1080p and turn on **Play on older devices**.
- **"Original" can't hold music, fades, or clips with their own speed or volume.** Choose 1080p or another quality for those.
- **"Original" can't copy a few unusual videos**, such as HEVC with a see-through background. The app tells you, and 1080p works for them. The background turns black, and its edges can look rough.
- **HDR footage loses its HDR colours** in every quality except "Original", so it can look different.

More details are in the [review](https://github.com/lowkeyspectator/simple_video_editor/blob/mac-v2.2.2/docs/REVIEW.md). Please report anything else under [Issues](https://github.com/lowkeyspectator/simple_video_editor/issues).

There are also versions for [Android](https://github.com/lowkeyspectator/simple_video_editor/releases/tag/android-v1.2) and [Windows](https://github.com/lowkeyspectator/simple_video_editor/releases/tag/windows-v1.3.1).
