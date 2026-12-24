Pick the best moments out of long videos and join them into one highlights video.

**Needs:** a phone or tablet with Android 10 or later. So far it has only been tested on emulators with Android 10 and Android 17, not on a real phone or tablet.

## New in 1.2

- **See what an export is doing:** how much time is left, and what the app takes from your phone right now. It shows memory, processor, graphics chip (GPU) and network. The app can't go online, so the network always says "Not used".
- **The app says whether you can leave it.** While it exports, you see at any time "You can leave the app" or "Keep the app open", and why.
- **An interrupted export starts again by itself.** Android can end apps in the background, for example when it needs their memory. If you restart your phone, the export starts again as soon as you open the app. After three interruptions, the app asks you to try again.
- **Your phone's video chip comes first.** The app uses it wherever it can do the job, and the export window says whether the chip or the processor makes your video. If the chip can only make H.264, the app doesn't offer HEVC any more, because the processor would take very long for it. The small pictures on the film strip come from the video chip, too.
- **While a video is copied into the app**, the app asks you to keep it open.
- **A new icon:** an H for Highlights, made of two trimming handles with a play sign between them.
- **Fixed on Android 10:** after you turned the phone, the row of clips could end up under Android's own buttons, and full screen sometimes didn't hide them.
- **Fixed:** after about 32 exports on the same day, the next ones failed.

If you have an older version, install this one over it. Your clips stay. If Android says that there isn't enough space for the update, free some first.

## New in 1.1.1

- **Clips that you removed give their space back.** If you remove all your clips, the app deletes its copies of their footage the second time it starts after that. Earlier versions kept the last copies for as long as the list was empty.

## New in 1.1

- **Music.** Tap the number at the end of your clips, then **Add music**. The song plays under the whole video, repeats if it's shorter and fades out at the end.
- **Fades.** In the same list, tap **No fades** and choose **Crossfade** or **Fade through black**.
- **Exact cuts in "Original".** Your clips now start and end where you set them. The app makes the few pictures next to each cut again and copies the rest.
- **The sound is shown** under the pictures while you trim a clip.
- **Videos that you moved or renamed can be found again.** Choose **Find video…** in the video's menu.
- **A new name:** Simple Video Highlights, or just **Highlights** under the icon.

## Install

1. On your phone, download `simple_video_editor-1.2-android.apk` below and open it.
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
- **Keeps exporting while you use other apps** or turn the screen off. A notification tells you when your video is ready. It appears in your gallery, in the album Highlights.

Your videos stay on your phone. The app has no permission to use the internet and doesn't collect anything. It only sees the videos and music that you pick or share with it. See the [privacy policy](https://github.com/lowkeyspectator/simple_video_editor/blob/main/PRIVACY.md).

## Known problems

- **It hasn't been tried on a real phone or tablet yet.** The emulators have no video chip, so nobody has seen the app use one so far. If something doesn't work on yours, please report it with the model and the Android version.
- **On Android 10, exports in 1080p, 720p and 480p may not work.** On the emulator they stop with "The export didn't finish", because its own video encoder fails. Real phones have a different one. "Original" worked there, but you can't use it with music or fades.
- **Some things still end an export:** if you tap **Stop** in Android's list of active apps, it doesn't start again by itself. Open the app and choose **Try again**. Android 15 and later stop work in the background after six hours. Then a notification asks you to open the app, and the export may have to start again.
- **The graphics chip has no exact number.** Android doesn't tell an app how much of it the app uses. You see whether it's in use, and from Android 16 on, some phones also say how much of it is free.
- **A video can get bigger than the app says before the export.** On the emulator, 1080p videos were about 40% bigger, because its video encoder doesn't keep to the size it was asked for. We don't know yet how close real phones come. "Original" came out about a quarter bigger there.
- **"Original" takes longer than in 1.0.2**, because of the new pictures at the cuts. On the emulators, ten short clips took between 9 seconds and a minute. Real phones are probably faster, but we haven't measured that.
- **"Original" can still start a clip a little early:** with HDR and 10-bit videos, when your phone can't make pictures that fit the recording, or when a video can only be cut at points more than 15 seconds apart. The app tells you before the export. On a very busy phone it can also happen during the export. The app should tell you afterwards, but we haven't seen that ourselves.
- **With little free storage, the app can't keep its own copy of a clip.** A copy needs about 500 MB of free space, plus twice the size of the clip. If there isn't enough, the app tells you and tries again the next time you open it. Until then, don't delete the original video.
- **4K exports, and 10-bit or HDR recordings, are untested.** The emulators can't play 10-bit and HDR videos.
- **HDR footage loses its HDR colours** in every quality except "Original", so it can look different.
- **"Original" videos may not play on some phones and in some apps.** Choose 1080p for videos that you send to others. Playing them on a Windows PC, or after sending them with a messaging app, is untested.
- **Some phones may show a plain cut instead of a crossfade in "Play all".** The exported video has the crossfade.
- **Jumping around in an "Original" video from two different cameras** sometimes showed no new picture on the Android 10 emulator. The video itself is fine: Android 10's own software for playing videos loses its place there.
- **On Android 10, exports can stop with "The video couldn't be saved on this device"** after another app has deleted an exported video of the same day without telling Android. From the next day on, they should work again. The next version fixes this.
- **An "Original" video once showed an old picture** for a thirtieth of a second next to a cut, on the Android 10 emulator. The app now looks for that and makes the cut again. It's so rare that we haven't seen this happen yet.
- **Videos can show a date instead of their file name**, because the photo picker of newer Android versions doesn't pass the name on.
- **Finding loud moments takes a while:** about a minute for each hour of video in our tests.
- **On Android 10, the list of apps shortens the name** to "Highlig…".

The [guide](https://github.com/lowkeyspectator/simple_video_editor/blob/android-v1.2/android/README.md) explains the app's gestures and keys. Please report anything else under [Issues](https://github.com/lowkeyspectator/simple_video_editor/issues).

There are also versions for [Mac](https://github.com/lowkeyspectator/simple_video_editor/releases/latest) and [Windows](https://github.com/lowkeyspectator/simple_video_editor/releases/tag/windows-v1.3.1).
