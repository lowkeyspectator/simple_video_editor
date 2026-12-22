<!--
DRAFT, written on 21 December 2026 while the app was still being built. Before publishing:
1. Fill in both places in [BRACKETS].
2. Try every line under "What it does" in the finished app. Change or delete what isn't true.
3. Check the name. On the phone, the app calls itself "Highlights" for now.
4. Delete this comment and the one under "Known problems".
Title of the release: simple_video_editor 1.0 for Android. Tag: android-v1.0
-->
Pick the best moments out of long videos and join them into one highlights video.

**Needs:** a phone or tablet with Android 10 or later. Tested on **[PHONES AND ANDROID VERSIONS]**.

## Install

1. On your phone, download `simple_video_editor-1.0-android.apk` below and open it.
2. Android says that it can't install unknown apps from your browser. Tap **Settings**, turn on **Allow from this source**, go back and tap **Install**.
3. Google Play Protect may say that it hasn't seen this app before and offer to scan it. You can let it.
4. Samsung phones may block the installation with **Auto Blocker**, which is on from the start on many newer models. Turn it off under Settings > Security and privacy > Auto Blocker, install the app, and turn it on again.
5. Open the app. On your phone it's called **Highlights**.

**Why the warnings?** Phones show them for every app that doesn't come from an app store, because files from the internet can be harmful. Play Protect's message comes up because the app is new to Google. None of them means that something was found. Only download this app from this page. Afterwards, you can turn **Allow from this source** off again under Settings > Apps > Special app access > Install unknown apps. Some phones use slightly different names.

**Updates:** the app never goes online, so it can't tell you about new versions. Look for them on this page and install them over the old version. Don't uninstall the old one first, because that deletes your clips. The app is signed, so Android only accepts updates from the same developer.

## What it does

- **Keeps a moment in one tap.** Watch until just after it, then tap **Add last 8 seconds**. Trim, split and reorder clips afterwards.
- **Finds loud moments**, such as cheers, and lets you jump between them.
- **Exports without quality loss.** "Original" copies the picture and sound untouched. It's available if your clips were recorded alike and you didn't change their speed or volume. You can also choose 1080p, 720p or 480p, or up to 4K for sharper footage.
- **Fits any shape:** wide, upright, square or 4:5, as HEVC or as H.264 for older devices.
- **Changes the speed and volume of each clip.**
- **Keeps its own copy of the footage each clip uses**, so you can delete the original videos. The app tells you when a copy isn't finished or didn't work.
- **Keeps exporting while you use other apps.** The finished video appears in your gallery, in the album Highlights.

Your videos stay on your phone. The app has no permission to use the internet and doesn't collect anything. It only sees the videos that you pick or share with it.

## Known problems

<!-- ==================== KNOWN PROBLEMS: FILL IN AFTER TESTING ====================
The three entries at the end follow from the code. Test at least these, and add what you find:
- "Original" exports on other phones, on Windows, on a Mac, and after sending them with a messaging app
- a very long video, and a long export with the screen off or while using other apps
- a real phone, if everything so far ran in an emulator
- the release version itself: it's shrunk, so things can break in it that work in the test version
================================================================================ -->
**[KNOWN PROBLEMS FROM TESTING GO HERE]**

- **"Original" videos may not play on some phones and in some apps.** Choose 1080p for videos that you send to others.
- **With "Original", clips can start a little earlier than you chose**, because nothing is re-encoded. The app tells you by how much before you export.
- **HDR footage loses its HDR colours** in every quality except "Original", so it can look different.

More details are in the [review](https://github.com/lowkeyspectator/simple_video_editor/blob/android-v1.0/docs/REVIEW.md). Please report anything else under [Issues](https://github.com/lowkeyspectator/simple_video_editor/issues).
