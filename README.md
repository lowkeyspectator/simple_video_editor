# simple_video_editor

A small, native video editor for Mac, Android and Windows with one job: pick the best moments out of long videos and join them into one growing highlights video. It works for sport, family videos, gaming, talks, travel or any other footage.

- **Best-quality export.** "Original" copies your video and sound as they were recorded. Only the few pictures next to each cut are made again. To share it elsewhere, choose 1080p, 720p or 480p (4K when the footage is) and 24, 25, 30, 50 or 60 frames a second.
- **One click per clip.** Watch until just after a good moment and click **Add last 8 seconds** (or press **G**). The video keeps playing.
- **Exact trimming.** Scroll frame by frame, zoom the strip, drag the yellow edges.
- **Safe footage.** The app keeps its own copy of the footage each clip uses, so the original videos can be deleted.

## Download

- **[Mac](https://github.com/lowkeyspectator/simple_video_editor/releases/latest)**, for Macs with Apple silicon and macOS 15 or later.
- **[Android](https://github.com/lowkeyspectator/simple_video_editor/releases/tag/android-v1.1.1)**, for phones and tablets with Android 10 or later.
- **[Windows](https://github.com/lowkeyspectator/simple_video_editor/releases/tag/windows-v1.2)**, for Windows 11, and for Windows 10 version 2004 or later.

Each page says how to install the app and what doesn't work yet. The apps are newer than the code on this branch, which is described below. Their code is on the branches [native-apps](https://github.com/lowkeyspectator/simple_video_editor/tree/native-apps) (Mac, iPhone and iPad), [native-android](https://github.com/lowkeyspectator/simple_video_editor/tree/native-android) and [native-windows](https://github.com/lowkeyspectator/simple_video_editor/tree/native-windows).

## Using it

1. Choose the folder that holds your videos, then pick one.
2. Watch until just after the moment you want, then click **Add last 8 seconds**. For an exact length, click **Start here** and drag the yellow edges instead.
3. Click the stack next to **Highlights** to see your clips. Click a clip to trim it or drag it up or down to reorder.
4. Click **Highlights** to watch the whole video, then **Export…** to save it. "Original" keeps full quality; pick another quality to make it smaller or change the frame rate.

Move the pointer or press Tab to show playback controls. The **…** menu includes jump distance, how many seconds one click adds, the video folder, adding existing highlights, and (while editing a saved clip) split and remove.

## Build

Needs an Apple silicon Mac with macOS 15 or later, and Xcode. There are no other dependencies.

```bash
./build.sh
```

The app is written to `build/simple_video_editor.app`.

## Keys

These are also listed in the Clip and Playback menus.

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
| E | Play the ending |
| ⌘Z / ⌘E / ⌘O | Undo, export, add videos |

Scrolling over the video moves frame by frame; hold Shift to go ten times faster.

## Where things are kept

`~/Movies/simple_video_editor/` holds the highlights list (`highlights.json`), the list as it was when the app last opened (`highlights-backup.json`), and the copied footage (`Shots/`).

## Code

| File | What it does |
|---|---|
| `Sources/Engine.swift` | Joining, lossless export, export checks, footage copies |
| `Sources/Model.swift` | App state, playback, trimming, saving, undo |
| `Sources/Views.swift`, `Sources/Library.swift` | Window, library and first launch |
| `Sources/Cinema.swift`, `Sources/Timeline.swift` | Playback controls, scrubbing and trimming |
| `Sources/Highlights.swift`, `Sources/Thumbnails.swift` | Storyboard and image cache |
| `Sources/App.swift` | Startup, menus, keyboard and mouse buttons |

## Tests

`Tests/run.sh <empty temp folder> [folder of videos]` builds a separate copy of the app, sends it real key, pinch and mouse events, and prints the results. It needs a 27-minute video with "Long" in its name and three 10-second ones with "Short" in theirs; without a second folder it looks in `~/Downloads/YouTube`.
`Tests/lossless/main.swift` compares every packet of an "Original" export with the source footage, and checks the size, frame rate, length and file size of the other settings.

## License

[MIT](LICENSE)
