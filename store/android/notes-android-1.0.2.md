Pick the best moments out of long videos and join them into one highlights video.

**Needs:** a phone or tablet with Android 10 or later. So far it has only been tested on emulators with Android 10 and Android 17, not on a real phone or tablet.

## Fixed in 1.0.2

- When the phone was low on storage, the app closed after you added a clip, and again each time you opened it. Now it stays open and tells you that it couldn't keep its own copy of the footage.

If you have an older version, install this one over it. Your clips stay. If Android says that there isn't enough space for the update, free some first.

## Fixed in 1.0.1

- On Android 10, menus stayed invisible after a tap, also the one behind **Add videos**. Android 17 didn't have this problem. The versions between them haven't been tried.
- On Android 10 and 11, a video that you had shared with the app could open again when you came back from the list of recent apps.

## Install

1. On your phone, download `simple_video_editor-1.0.2-android.apk` below and open it.
2. Android says that it can't install unknown apps from your browser. Tap **Settings**, turn on **Allow from this source**, go back and tap **Install**.
3. Google Play Protect may say that it hasn't seen this app before and offer to scan it. You can let it.
4. Samsung phones may block the installation with **Auto Blocker**, which is on from the start on many newer models. Turn it off under Settings > Security and privacy > Auto Blocker, install the app, and turn it on again.
5. Open the app. On your phone it's called **Simple Video Editor**.

**Why the warnings?** Phones show them for every app that doesn't come from an app store, because files from the internet can be harmful. Play Protect's message comes up because the app is new to Google. None of them means that something was found. Only download this app from this page. Afterwards, you can turn **Allow from this source** off again under Settings > Apps > Special app access > Install unknown apps. Some phones use slightly different names.

**Updates:** the app never goes online, so it can't tell you about new versions. Look for them on this page and install them over the old version. Don't uninstall the old one first, because that deletes your clips. The app is signed, so Android only accepts updates from the same developer.

## What it does

- **Keeps a moment in one tap.** Watch until just after it, then tap **Add last 8 seconds**. Trim, split and reorder clips afterwards.
- **Finds loud moments**, such as cheers, and lets you jump between them.
- **Exports without quality loss.** "Original" copies the picture and sound untouched. Your clips can come from different videos, but need the same picture size, rotation, format and kind of sound, and unchanged speed and volume. You can also choose 1080p, 720p or 480p, or up to 4K for sharper footage.
- **Fits any shape:** wide, upright, square or 4:5, as HEVC or as H.264 for older devices.
- **Changes the speed and volume of each clip.**
- **Keeps its own copy of the footage each clip uses**, so you can delete the original videos. The app tells you when a copy isn't finished or didn't work.
- **Keeps exporting while you use other apps.** The finished video appears in your gallery, in the album Highlights.

Your videos stay on your phone. The app has no permission to use the internet and doesn't collect anything. It only sees the videos that you pick or share with it. See the [privacy policy](https://github.com/lowkeyspectator/simple_video_editor/blob/main/PRIVACY.md).

## Known problems

- **It hasn't been tried on a real phone or tablet yet.** If something doesn't work on yours, please report it with the model and the Android version.
- **On Android 10, exports in 1080p, 720p and 480p may not work.** On the emulator they stopped with "The export didn't finish", because its own video encoder fails. "Original" worked there.
- **4K exports, and 10-bit or HDR recordings, are untested.** The emulators can't play 10-bit and HDR videos.
- **With little free storage, the app can't keep its own copy of a clip.** A copy needs about 500 MB of free space, plus twice the size of the clip. If there isn't enough, the app tells you and tries again the next time you open it. Until then, don't delete the original video.
- **HDR footage loses its HDR colours** in every quality except "Original", so it can look different.
- **"Original" videos may not play on some phones and in some apps.** Choose 1080p for videos that you send to others. Playing them on a Windows PC, or after sending them with a messaging app, is untested.
- **With "Original", clips can start a little earlier than you chose**, because nothing is re-encoded. The app tells you by how much before you export.
- **Videos can show a date instead of their file name**, because the photo picker of newer Android versions doesn't pass the name on.
- **Finding loud moments takes a while:** about a minute for each hour of video in our tests.

The [guide](https://github.com/lowkeyspectator/simple_video_editor/blob/android-v1.0.2/android/README.md) explains the app's gestures and keys. Please report anything else under [Issues](https://github.com/lowkeyspectator/simple_video_editor/issues).

There are also versions for [Mac](https://github.com/lowkeyspectator/simple_video_editor/releases/latest) and [Windows](https://github.com/lowkeyspectator/simple_video_editor/releases/tag/windows-v1.3.1).
