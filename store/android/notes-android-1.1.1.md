Pick the best moments out of long videos and join them into one highlights video.

**Needs:** a phone or tablet with Android 10 or later. So far it has only been tested on emulators with Android 10 and Android 17, not on a real phone or tablet.

## Changed in 1.1.1

- **Clips that you removed give their space back.** If you remove all your clips, the app deletes its copies of their footage the second time it starts after that. Earlier versions kept the last copies for as long as the list was empty.
- **The export window calls "Original" what it is: Best quality.** It used to say "No quality loss", but the few pictures next to each cut are made again. The exports themselves are the same as in 1.1.

If you have an older version, install this one over it. Your clips stay. If Android says that there isn't enough space for the update, free some first.

## New in 1.1

- **Music.** Tap the number at the end of your clips, then **Add music**. The song plays under the whole video, repeats if it's shorter and fades out at the end.
- **Fades.** In the same list, tap **No fades** and choose **Crossfade** or **Fade through black**.
- **Exact cuts in "Original".** Your clips now start and end where you set them. The app makes the few pictures next to each cut again and copies the rest.
- **The sound is shown** under the pictures while you trim a clip.
- **Videos that you moved or renamed can be found again.** Choose **Find video…** in the video's menu.
- **A new name:** Simple Video Highlights, or just **Highlights** under the icon.

## Fixed in 1.1

Both problems turned up while testing 1.1. Version 1.0.2 has the same code, but we haven't seen them there.

- Swiping back just as a menu closed could close the app.
- Closing a video while its strip of pictures was still zooming could freeze the app for many seconds.

## Install

1. On your phone, download `simple_video_editor-1.1.1-android.apk` below and open it.
2. Android says that it can't install unknown apps from your browser. Tap **Settings**, turn on **Allow from this source**, go back and tap **Install**.
3. Google Play Protect may say that it hasn't seen this app before and offer to scan it. You can let it.
4. Samsung phones may block the installation with **Auto Blocker**, which is on from the start on many newer models. Turn it off under Settings > Security and privacy > Auto Blocker, install the app, and turn it on again.
5. Open the app. Under its icon it says **Highlights**.

**Why the warnings?** Phones show them for every app that doesn't come from an app store, because files from the internet can be harmful. Play Protect's message comes up because the app is new to Google. None of them means that something was found. Only download this app from this page. Afterwards, you can turn **Allow from this source** off again under Settings > Apps > Special app access > Install unknown apps. Some phones use slightly different names.

**Updates:** the app never goes online, so it can't tell you about new versions. Look for them on this page and install them over the old version. Don't uninstall the old one first, because that deletes your clips. The app is signed, so Android only accepts updates from the same developer.

## What it does

- **Keeps a moment in one tap.** Watch until just after it, then tap **Add last 8 seconds**. Trim, split and reorder clips afterwards.
- **Finds loud moments**, such as cheers, and lets you jump between them.
- **Puts music under the whole video**, and lets one clip fade into the next.
- **Exports in the best quality.** "Original" copies your footage as it was recorded, except for the few pictures next to each cut. Your clips can come from different videos, but need the same picture size, rotation, format and kind of sound, unchanged speed and volume, and no music or fades. You can also choose 1080p, 720p or 480p, or up to 4K for sharper footage.
- **Fits any shape:** wide, upright, square or 4:5, as HEVC or as H.264 for older devices.
- **Changes the speed and volume of each clip.**
- **Keeps its own copy of the footage each clip uses**, so you can delete the original videos. The app tells you when a copy isn't finished or didn't work.
- **Keeps exporting while you use other apps.** The finished video appears in your gallery, in the album Highlights.

Your videos stay on your phone. The app has no permission to use the internet and doesn't collect anything. It only sees the videos and music that you pick or share with it. See the [privacy policy](https://github.com/lowkeyspectator/simple_video_editor/blob/main/PRIVACY.md).

## Known problems

- **It hasn't been tried on a real phone or tablet yet.** If something doesn't work on yours, please report it with the model and the Android version.
- **On Android 10, exports in 1080p, 720p and 480p may not work.** On the emulator they stopped with "The export didn't finish", because its own video encoder fails. "Original" worked there, but you can't use it with music or fades.
- **"Original" takes longer than in 1.0.2**, because of the new pictures at the cuts. On the emulators, ten short clips took between 9 seconds and a minute. Real phones are probably faster, but we haven't measured that.
- **"Original" can still start a clip a little early:** with HDR and 10-bit videos, when your phone can't make pictures that fit the recording, or when a video can only be cut at points more than 15 seconds apart. The app tells you before the export. On a very busy phone it can also happen during the export. The app should tell you afterwards, but we haven't seen that ourselves.
- **With little free storage, the app can't keep its own copy of a clip.** A copy needs about 500 MB of free space, plus twice the size of the clip. If there isn't enough, the app tells you and tries again the next time you open it. Until then, don't delete the original video.
- **4K exports, and 10-bit or HDR recordings, are untested.** The emulators can't play 10-bit and HDR videos.
- **HDR footage loses its HDR colours** in every quality except "Original", so it can look different.
- **"Original" videos may not play on some phones and in some apps.** Choose 1080p for videos that you send to others. Playing them on a Windows PC, or after sending them with a messaging app, is untested.
- **Some phones may show a plain cut instead of a crossfade in "Play all".** The exported video has the crossfade.
- **Jumping around in an "Original" video from two different cameras** sometimes showed no new picture on the Android 10 emulator.
- **Videos can show a date instead of their file name**, because the photo picker of newer Android versions doesn't pass the name on.
- **Finding loud moments takes a while:** about a minute for each hour of video in our tests.
- **On Android 10, the list of apps shortens the name** to "Highlig…".

The [guide](https://github.com/lowkeyspectator/simple_video_editor/blob/android-v1.1.1/android/README.md) explains the app's gestures and keys. Please report anything else under [Issues](https://github.com/lowkeyspectator/simple_video_editor/issues).

There are also versions for [Mac](https://github.com/lowkeyspectator/simple_video_editor/releases/latest) and [Windows](https://github.com/lowkeyspectator/simple_video_editor/releases/tag/windows-v1.3.1).
