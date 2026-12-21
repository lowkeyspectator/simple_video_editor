# simple_video_editor

A small Mac app for one job: after each cricket match, find your shots in the match video and add them to the end of one growing highlights video.

- **Lossless export.** "Original quality" copies the original video and sound without re-encoding. To share it elsewhere, choose 1080p, 720p or 480p (4K when the footage is) and 24, 25, 30, 50 or 60 frames a second.
- **One click per shot.** Watch until just after a shot and click **Add last 8 seconds** (or press **G**). The match keeps playing.
- **Exact trimming.** Scroll frame by frame, zoom the strip, drag the yellow edges.
- **Safe footage.** The app keeps its own copy of the footage each shot uses, so downloads can be deleted.

## Using it

1. Pick a match.
2. Watch until just after your shot, then click **Add last 8 seconds**. For an exact length, click **Start here** and drag the yellow edges instead.
3. Click a shot at the bottom to trim it; drag it to reorder.
4. Click **Export…** when you want the video. "Original" keeps full quality; pick another quality to make it smaller or change the frame rate.

One line above the buttons always says what to do next.

## Build

Needs an Apple silicon Mac with macOS 15 or later, and Xcode. There are no other dependencies.

```bash
./build.sh
```

The app is written to `build/simple_video_editor.app`.

## Keys

These are also listed in the Shot and Playback menus.

| Key | Action |
|---|---|
| Space | Play or pause |
| ← → | Move by the chosen step (0.25 s unless changed) |
| J / L | Back or forward 5 seconds |
| , / . or Shift ← → | Back or forward one frame |
| [ / ] | Slower or faster (0.25× to 2×) |
| G | Add the last 8 seconds |
| I / O / P | Set start, set end, preview |
| Return | Add the selection to the highlights |
| + / − or pinch | Zoom the trim strip |
| S / Delete / Esc | Split, remove or close the open shot (Esc also cancels a selection) |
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
| `Sources/Views.swift` | The window |
| `Sources/App.swift` | Startup, menus, keyboard and mouse buttons |

## Tests

`Tests/run.sh <empty temp folder>` builds a separate copy of the app, sends it real key, pinch and mouse events, and prints the results. It expects the match videos it was written against in `~/Downloads/YouTube`.
`Tests/lossless/main.swift` compares every packet of an "Original" export with the source footage, and checks the size, frame rate, length and file size of the other settings.
