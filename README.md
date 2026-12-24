# simple_video_editor

A small, native video editor for Mac, iPhone and iPad with one job: pick the best moments out of long videos and join them into one growing highlights video. It works for sport, family videos, gaming, talks, travel or any other footage. Native Android and Windows versions are being built.

- **Original quality.** "Original" copies the recorded video and sound. Only the few frames between a cut and the next keyframe are encoded again. To share it elsewhere, choose 1080p, 720p or 480p (4K when the footage is) and 24, 25, 30, 50 or 60 frames a second.
- **Any shape.** Export wide, upright, square or 4:5, with the picture fitted or filling the frame, as HEVC or as H.264 for older devices.
- **Finds loud moments.** Cheers and other loud parts are marked on the timeline, and you can jump between them.
- **Speed and volume for each clip.** Slow a clip down, speed it up, make it quieter or mute it.
- **Music and fades.** Add one music file under the whole video, set how loud it is, and join clips with a crossfade or a fade through black.
- **One click per clip.** Watch until just after a good moment and click **Add last 8 seconds** (or press **G**). The video keeps playing.
- **Exact trimming.** Scroll frame by frame, zoom the strip, drag the yellow edges. The strip shows the sound too, so quiet gaps are easy to find.
- **Exports you can leave alone.** While it exports, the app shows the time left and what it uses: memory, processor and video chip, and on a Mac the graphics chip. A minimized Mac app keeps going. On iOS 26 and later the export goes on in the background when iOS allows it, and the screen says whether it does.
- **Safe footage.** The app keeps its own copy of the footage each clip uses, so the original videos can be deleted. If footage does go missing, **Find video…** on the clip points it at the moved file.

## Download

Get the Mac app from the [releases page](https://github.com/lowkeyspectator/simple_video_editor/releases). It needs an Apple silicon Mac with macOS 15 or later. The iPhone and iPad app has to be built from the code for now; see [Build](#build).

## Using it

1. On a Mac, choose the folder that holds your videos. On iPhone and iPad, press **+** and add videos from Photos or Files. Then pick one.
2. Watch until just after the moment you want, then click **Add last 8 seconds**. For an exact length, click **Start here** and drag the yellow edges instead.
3. Click the stack next to **Highlights** to see your clips. Click a clip to trim it or drag it up or down to reorder.
4. Click **Highlights** to watch the whole video, then **Export…** to save it. Music and fades are under the clip list. "Original" gives the best quality, but can't hold music, fades or changed speed; pick another quality to make it smaller or change the frame rate.

On a Mac, move the pointer or press Tab to show playback controls. On iPhone and iPad, tap the video. The **…** menu includes jump distance, how many seconds one click adds, the video folder, adding existing highlights, and (while editing a saved clip) split and remove.

## Build

Needs an Apple silicon Mac with macOS 15 or later, and Xcode. There are no other dependencies.

For the Mac app alone:

```bash
apple/build.sh
```

The app is written to `apple/build/simple_video_editor.app`.

For iPhone and iPad (iOS 18 or later), open `apple/SimpleVideoEditor.xcodeproj` in Xcode, choose a simulator or your device and press Run. A real device needs your own signing team, chosen under Signing & Capabilities. The same project also builds the Mac app.

## Keys

These work on a Mac.

| Key | Action |
|---|---|
| Space | Play or pause |
| ← → | Move by the chosen step (0.25 s unless changed) |
| J / L | Back or forward 5 seconds |
| , / . or Shift ← → | Back or forward one frame |
| [ / ] | Slower or faster (0.25× to 2×) |
| G | Add the last 8 seconds (or the length you chose) |
| I / O / P | Set start, set end, preview |
| Return | Add the selection to the highlights |
| + / − or pinch | Zoom the trim strip |
| S / Delete / Esc | Split, remove or close the open clip (Esc also cancels a selection) |
| N / B | Next or previous loud moment |
| E | Play the ending |
| ⌘Z / ⇧⌘Z | Undo or redo |
| ⌘E / ⌘O | Export, add videos |

Scrolling over the video moves frame by frame; hold Shift to go ten times faster.

## Where things are kept

On a Mac, `~/Movies/simple_video_editor/` holds the highlights list (`highlights.json`), the list as it was when the app last opened (`highlights-backup.json`), and the copied footage and music (`Shots/`).

On iPhone and iPad, the videos you add are in the app's own folder in the Files app, under `Videos`. The highlights list and copied footage are kept inside the app, so deleting the app deletes them.

## Code

| File in `apple/Sources` | What it does |
|---|---|
| `Engine.swift` | Joining, export and its checks, footage copies, loud moments |
| `Joiner.swift` | "Original" exports: copies the footage and writes the MP4 file |
| `Model.swift` | App state, playback, trimming, saving, undo and redo |
| `Views.swift`, `Library.swift` | Window, library and first launch |
| `Cinema.swift`, `Timeline.swift`, `Waveform.swift` | Playback controls, scrubbing, trimming and the sound along the strip |
| `Soundtrack.swift`, `FinishControls.swift` | Music and fades |
| `Relink.swift`, `FindVideo.swift` | Finding videos that were moved |
| `Highlights.swift`, `Thumbnails.swift` | Storyboard and image cache |
| `ExportSheet.swift`, `Import.swift` | Export choices and progress, adding videos from Photos and Files |
| `Background.swift`, `Usage.swift` | Keeping an export going in the background; time left, memory, processor and graphics readings |
| `Platform.swift` | What differs between Mac and iPhone or iPad |
| `App.swift` | Startup, menus, keyboard and mouse buttons |

What the app lacks and what comes next is in [docs/REVIEW.md](docs/REVIEW.md).

## Tests

Run `apple/build.sh` first. `apple/Tests/run.sh <empty temp folder> [folder of videos]` builds a separate copy of the Mac app, starts it twice to run two parts side by side, sends it real key, pinch and mouse events, and prints the results. It needs a 27-minute video with "Long" in its name and three 10-second ones with "Short" in theirs; without a second folder it looks in `~/Downloads/YouTube`.

`apple/Tests/engine.sh <empty temp folder>` draws such videos itself, in a `clips` folder there, and runs all the checks below on them in about ten minutes.

`apple/Tests/lossless/main.swift` checks that an "Original" export holds the footage's own packets everywhere but next to the cuts, and checks the size, frame rate, length and file size of the other settings.

`apple/Tests/features/main.swift` checks clip speed and volume, picture shapes, H.264, loud moments, music and fades on real exports. Compile either one together with `Engine.swift`, `Soundtrack.swift` and `Joiner.swift` from `apple/Sources`.

`apple/Tests/joiner/main.swift` joins numbered, beeping clips of many kinds and checks every picture, its time and the sound. It needs the same three files.

`apple/Tests/trim/main.swift` checks the sound levels along the trim strip and how a moved video is recognised. It needs those three, `Waveform.swift` and `Relink.swift`.

`apple/Tests/usage/main.swift` checks the time left and the readings shown while exporting. It needs only `Usage.swift`.

`apple/Tests/playback/main.swift` plays six 4K clips with each kind of fade to the end. It needs the first three.

## License

[MIT](LICENSE)
