Pick the best moments out of long videos and join them into one highlights video.

**Needs:** a Mac with Apple silicon and macOS 15 or later. Tested on macOS 27.3.

## Fixed in 2.1.2

- Changing a clip while all of your highlights play no longer closes them. They carry on at the same place.
- If your highlights can't be played, the app now says so instead of staying black.
- **Done** in a clip no longer opens a video that you had already left.
- Cancelling an export brings you back to the clip list if you came from there.

## Fixed in 2.1.1

In some HEVC videos exported as "Original", jumping to a few of the pictures could fail in Apple's players. Videos you've already exported don't change, so export them again if you want to jump around in them.

## New in 2.1

- **"Original" exports now play correctly on Windows and Android.** Files made with an earlier version don't change, so export those videos again if they're meant for Windows or Android.
- **Music.** Click **Add music** under your clips. The song plays under the whole video, repeats if it's shorter, and fades out at the end.
- **Fades between clips:** a crossfade, or a fade through black.
- **The sound shows along the trim strip**, so you can see where it's quiet.
- **Finds videos that were moved.** If a video with the same name and size is in the folder you chose, the app uses it by itself. Otherwise, click **Find video…** on the clip.

**If you used 2.0:** open 2.1.2 once before you delete any original videos. Version 2.0 could lose its own copy of a clip, and 2.1.2 makes missing copies again, as long as the original is still there.

## Install

1. Download `simple_video_editor-2.1.2-mac.zip` below, open it, and move **simple_video_editor** to your Applications folder. If you have an earlier version, replace it. Your highlights stay.
2. Open the app. macOS asks once if you want to open something downloaded from the internet. Click **Open**.
3. The app lists the videos in your Downloads folder, so macOS asks for permission. You can choose another folder from the **…** menu.

The app is signed, and Apple has checked it for malware (notarized).

## What it does

- **Keeps a moment in one click.** Watch until just after it, then click **Add last 8 seconds**. Trim, split and reorder clips afterwards.
- **Finds loud moments**, such as cheers, and lets you jump between them.
- **Exports without quality loss.** "Original" copies the recorded picture and sound. Only the pictures right after a cut are encoded again. You can also choose 1080p, 720p or 480p, or 4K for 4K footage.
- **Fits any shape:** wide, upright, square or 4:5, as HEVC or as H.264 for older devices.
- **Changes the speed and volume of each clip.**
- **Keeps its own copy of the footage each clip uses**, so you can delete the original videos.

Your videos stay on your Mac. The app doesn't connect to the internet or collect anything.

## Known problems

- **"Original" works in a new way, and hasn't been tried with recordings straight from cameras and phones.** It was tested with footage from Apple's encoders and with 36 videos that come with macOS. If a video looks wrong, choose 1080p and tell us which camera it came from.
- **Playback was only checked on a Mac and on test systems:** a virtual machine with Windows 11, and emulators with Android 10 and 17. It hasn't been tried on a real Windows PC, Android phone, iPhone or iPad, and 10-bit videos not on Android at all.
- **Some Windows PCs can't play HEVC.** For those, choose 1080p and turn on **Play on older devices**.
- **"Original" can't hold music, fades, or clips with their own speed or volume.** Choose 1080p or another quality for those.
- **"Original" can't copy a few unusual videos**, such as HEVC with a see-through background. The app tells you, and 1080p works for them. The background turns black, and its edges can look rough.
- **HDR footage loses its HDR colours** in every quality except "Original", so it can look different.

More details are in the [review](https://github.com/lowkeyspectator/simple_video_editor/blob/mac-v2.1.2/docs/REVIEW.md). Please report anything else under [Issues](https://github.com/lowkeyspectator/simple_video_editor/issues).

There are also versions for [Android](https://github.com/lowkeyspectator/simple_video_editor/releases/tag/android-v1.0.1) and [Windows](https://github.com/lowkeyspectator/simple_video_editor/releases/tag/windows-v1.0).
