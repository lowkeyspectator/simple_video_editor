# simple_video_editor for Android

The Android version of [simple_video_editor](../README.md): pick the best moments out of long videos and join them into one growing highlights video. It is a native app for phones and tablets with Android 10 or later. Its name there is **Simple Video Highlights**, or just **Highlights** under the icon.

It works like the Mac app: one tap adds the last few seconds while the video plays on, clips are trimmed to the frame, loud moments are found for you, and the result is exported in original quality or at a size you choose. The app has no access to your files or the internet. You pick the videos it may read. See the [privacy policy](https://github.com/lowkeyspectator/simple_video_editor/blob/main/PRIVACY.md).

## Using it

1. Tap **Add videos** and pick some from your photo library or files. You can also share a video with the app from another app, or drag it in.
2. Watch until just after a good moment, then tap **Add last 8 seconds**. The video keeps playing. For an exact length, tap **Start here** and drag the yellow edges.
3. The clips line up below. Tap one to trim it, change its speed or volume, or split it. Hold one for more choices, or keep holding and drag it to another place.
4. Tap the number at the end of the line to see all of your clips in a list. Under it you can add one music file for the whole video, and choose what happens between clips: a crossfade, a fade through black, or nothing.
5. Tap **Play all** to watch the whole video, then **Export…** to save it to your gallery.

The app copies the footage that your clips use, so you can delete the original videos. If a video was moved or renamed, choose **Find video…** in its menu and show the app where it is now.

On the picture:

| Do this | To |
|---|---|
| Tap | Play or pause. On its side or in full screen, show or hide the buttons |
| Double-tap the left or right side | Go 5 seconds back or ahead. Every further tap adds 5 more |
| Hold | Play at double speed for as long as you hold |
| Drag sideways | Move frame by frame |
| Drag down | Go back to where you came from |
| Pinch the film strip | Zoom in on part of the video |

### While it exports

You can use other apps or turn the screen off. The export goes on, and a notification tells you when your video is ready. The export screen shows how long it still takes and says at any time whether you can leave the app.

It says **Keep the app open** when Android wouldn't let the export go on without it. That happens if you have restricted the app in the battery settings, or if this phone has ended an export in the background before. The screen then stays on. If Android ends the app all the same, the export begins again by itself, and after three interruptions the app asks you to try again.

It also shows what the app takes from the phone, once a second:

- **Memory** and **processor**, counted for the app alone. When the processor has to encode the video, Android does that outside of the app, so it isn't in the figure.
- **GPU:** whether it is in use. Android never tells an app how much of the GPU it takes. From Android 16 on, some phones say how much of it is still free, and then you see that instead.
- **Network:** not used, because the app has no access to it.

A line below says who encodes your video. That is the phone's video chip wherever there is one that can, and otherwise the processor, which takes longer. In Original quality your clips are joined as they are, so there is little to compute. While nothing plays, the app also gets the pictures on the film strip from the video chip.

## Build

In Android Studio, open this `android` folder, choose a phone or an emulator and press Run.

Without it you need Java 17 or later and the Android SDK with platform 37.2. Set `ANDROID_HOME` to the SDK's folder, connect a phone with USB debugging turned on or start an emulator, and run:

```bash
./gradlew installDebug
```

Or build the app first and install it yourself:

```bash
./gradlew assembleDebug
```

```bash
adb install -r app/build/outputs/apk/debug/app-debug.apk
```

The first build needs the internet, to fetch Gradle and the libraries.

## Release

A release is smaller and faster than the app that Run installs. It needs a key, which must stay the same forever: Android only installs an update that has the same key as the version before it. Keep the key outside this repository, and name it with these four variables:

```bash
RELEASE_KEYSTORE=/path/to/key.jks RELEASE_KEYSTORE_PASSWORD=… RELEASE_KEY_ALIAS=… RELEASE_KEY_PASSWORD=… ./gradlew assembleRelease
```

The app is written to `app/build/outputs/apk/release`. Without the variables it is built too, but unsigned, and no phone will install it.

## Tests

The fast tests need no phone. They cover choosing clips, the saved list and its backup, undo, loud moments, the sound under the film strip, recognising a moved video, music and fades, which sizes an export offers and what encodes them, the time left, what becomes of an export that was cut short, how HEVC recordings are told apart in one file, and the header of finished files.

```bash
./gradlew testDebugUnitTest
```

The device tests play, join and export small videos on a phone or emulator, and check every frame and the timing of the sound. Those for music and fades also compare what is played with the finished video. Others leave the app during an export, restrict it, or pretend that Android has ended it. One touches menus and looks at the screen itself, because a menu can be there for a screen reader without anybody seeing it. They take a few minutes. The app is removed afterwards, together with its clips, so don't run them on a phone where you use it.

```bash
./gradlew connectedDebugAndroidTest
```

To run only one of them, for example the player's:

```bash
./gradlew connectedDebugAndroidTest -Pandroid.testInstrumentationRunnerArguments.class=local.simplevideoeditor.DeckTest
```

Their videos, in `app/src/androidTest/assets`, are drawn by `tests/make-videos.swift` on a Mac, except for one that Android's own encoder made from such a drawing. Every frame carries its own number and every second begins with a short tone, so a test can tell exactly what it sees and hears. The first lines of that file say how to run it.

## Code

| File in `app/src/main/java/local/simplevideoeditor` | What it does |
|---|---|
| `Shot.kt`, `Store.kt` | A clip, reading video names, saving the lists, undo and redo |
| `Marks.kt`, `Loudness.kt`, `Plan.kt` | The rules: where a clip begins and ends, what counts as a loud moment, which exports are offered |
| `Finish.kt` | Music and fades: how long two clips overlap, where each clip begins, how loud and how dark every moment is |
| `Editor.kt` | App state, and everything you can do in the app |
| `Media.kt`, `Listen.kt` | Reading videos, how loud the sound is |
| `Frames.kt`, `Stills.kt` | Still pictures: from the video chip, many in one pass, or else from Android |
| `Deck.kt`, `Clipped.kt`, `Voice.kt` | Playing a video or the whole reel, exact to the frame and without gaps |
| `Blend.kt`, `Leaving.kt` | Music and fades while the reel plays: all of its sound mixed into one, and the last pictures of a clip over the first ones of the next |
| `Splice.kt` | Joining clips without re-encoding, and copying the footage they use |
| `Patch.kt` | Making the few frames next to a cut that can't be copied |
| `Slices.kt` | Making those frames of H.264 footage go by the recording's own settings |
| `Render.kt` | Exporting at a chosen size, shape, speed and volume |
| `Crossing.kt`, `Mix.kt` | Music and fades in the exported picture and sound |
| `Tape.kt`, `Rates.kt` | Reading a sound file from any moment, over and over, at the speed the video needs |
| `Settings.kt` | What a decoder has to know about each recording, so that clips from different cameras can be joined |
| `Header.kt` | The last touch to a finished file, so that iPhones and Macs keep its sound in step and can jump to every picture |
| `Export.kt` | Choosing between the two, checking and saving the result |
| `Exports.kt`, `Underway.kt`, `Notices.kt` | Carrying on in the background, beginning again after an interruption, whether the app can be left, notifications |
| `TimeLeft.kt`, `Usage.kt`, `Hardware.kt` | How long an export still takes, what the app takes from the phone, and whether the video chip or the processor does the work |
| `MainActivity.kt`, `App.kt`, `Keys.kt` | Startup, moving between the screens, keyboard |
| `Library.kt` | Your videos, adding more, and the first launch |
| `Player.kt`, `Timeline.kt` | Watching, scrubbing and trimming |
| `Levels.kt`, `Waveform.kt` | The sound under the film strip while a clip is trimmed |
| `Relink.kt`, `FindVideo.kt` | Finding videos that were moved |
| `Reel.kt`, `Finishes.kt` | The clips in your highlights, with the music and fades under them |
| `ExportSheet.kt`, `ExportRunning.kt` | Export choices, and what you see while it exports |
| `Theme.kt`, `Parts.kt`, `Icons.kt` | Colors and type, buttons and menus, icons |

## Where things are kept

Inside the app, in a folder named `Highlights`: the highlights list (`highlights.json`), the list as it was when the app last opened (`highlights-backup.json`), the copied footage and music (`Shots/`), your videos (`library.json`) and videos that another app shared (`Videos/`). Deleting the app deletes them. Finished videos go to `Movies/Highlights` in your gallery and stay.

While it exports, the app also writes down what it is making (`export.json`), so that it can begin again after an interruption. It remembers how the last export ended until you have seen it (`export-end.json`), and when Android last ended one in the background (`export-killed`). These never leave the phone, not even in a backup.

The highlights list has the same form as the Mac app's, and each app can open the other's. It names videos by where they are, though, so on another device its clips show as missing, and the music has to be chosen again.

## Keys

With a keyboard attached. Hold the search key to see them on the screen.

| Key | Action |
|---|---|
| Space | Play or pause |
| ← → | Move by the chosen step |
| J / L | Back or forward 5 seconds |
| , / . or Shift ← → | Back or forward one frame |
| [ / ] | Slower or faster |
| G | Add the last seconds |
| I / O / P | Set start, set end, preview |
| Return | Add the selection to the highlights |
| + / − | Zoom the film strip |
| N / B | Next or previous loud moment |
| S / Delete | Split or remove the open clip |
| E | Play the ending |
| Ctrl Z / Ctrl E | Undo, export |

## Known limits

- It has only been tried on emulators, with Android 10 and Android 17. No real phone or tablet yet. Emulators have no video chip, so nobody has seen yet how much faster one is. On a phone connected with USB debugging, `adb logcat -s Export Play Stills` shows what plays, encodes and makes the small pictures.
- **Some things end an export in the background:** a phone that is switched off or runs out of battery, and **Stop** in Android's list of active apps. After a restart, open the app and the export begins again. After **Stop** it doesn't, but the app offers to try again.
- Android 15 and later let an export go on for six hours after the app was last on the screen. Then a notification asks you to open the app, and the export may have to begin again.
- **Original quality can begin a clip a little early on some phones.** Without re-encoding, a video can only be cut at certain frames, often a second or two apart. So the app makes the few frames next to each cut again and copies the rest. It can't do that for HDR and 10-bit videos, when the phone's encoder doesn't fit the recording, or when those frames are more than 15 seconds apart. The app says so before you export. At a chosen size every clip begins exactly where you set it.
- **Original quality needs clips of the same kind:** the same picture size, rotation, video format and kind of sound, no clip with its own speed or volume, and no music or fades. When something doesn't fit, the app says what, and exporting at a chosen size still works.
- HDR videos keep their HDR in Original quality only.
- **Play all needs a second video decoder for a crossfade.** Where a phone has none to spare, you see a plain cut there. The exported video has the crossfade all the same.
- On the Android 10 emulator, exports at a chosen size fail, because its video encoder is handed pictures of one pixel. Phones have their own encoder, so this should only concern the emulator.
- On the Android 17 emulator videos may not play at all. Start it with `-feature -HardwareDecoder`.
