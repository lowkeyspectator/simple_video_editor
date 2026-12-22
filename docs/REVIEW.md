# Review and plan

Written from reading all the code at `8fd2882` and running its tests. All 54 checks in `Tests/run.sh` passed on a separate copy, using generated videos.

## What the app does

It picks the best moments out of long videos and joins them into one highlights video. You watch, press one button to keep the last few seconds, trim if needed, reorder, and export. It runs on Apple silicon Macs only.

## What it does well

- "Original" export copies picture and sound without re-encoding.
- Exports go to a temporary file and are checked before they replace anything.
- Each clip's footage is copied, so the original video can be deleted.
- Dragging, playback and thumbnails are built to avoid needless redraws.
- Keyboard and VoiceOver support is thorough.

## Problems found in the code (not reproduced by running it)

| Problem | Effect |
|---|---|
| The picture is always landscape (`Engine.makeReel`) | Upright phone videos get black bars at the sides |
| Every re-encoded export is HEVC | Some older devices and apps can't play it |
| Originals of different codecs can be joined untouched | The result may not play in some players |
| HDR footage is exported as Rec. 709 without saying so | Colours can change |
| Undo has no redo | A mistaken undo is lost |
| No way to point a missing clip at a moved video | The clip has to be made again if its copy is gone too |
| Signed for local use only, not notarized | Other people's Macs will warn or refuse to open it |

## Missing features

1. **First:** iPhone, iPad, Android and Windows apps; upright, square and 4:5 export; H.264 export; slow motion and volume for each clip; finding loud moments; sharing and saving to Photos; redo; library search.
2. **Next:** music, titles, fades between clips, crop and rotate, more than one project, relinking missing footage, audio waveform.
3. **Later:** syncing projects between devices, HDR export, automatic captions, store releases.

## Decisions

- A separate native app for each system, in one repository: Swift (`apple/`), Kotlin (`android/`), C# (`windows/`).
- `highlights.json` stays readable by every version. New fields are optional.
- Windows is built on GitHub's machines, because it can't be built on a Mac.

## Toolchain notes

- Android versions looked up on 21 December 2026: Gradle 9.9.4, Media3 1.11.2, Compose BOM 2026.12.00, Kotlin 2.5.0. AGP's latest stable still needs choosing (9.6.0 is at rc01).
- Media3's documentation does not promise that joining several trimmed clips avoids re-encoding. Check `ExportResult.OptimizationResult` before calling an Android export lossless.

## Status of this branch

Work in progress, and **the Apple app does not compile yet**.

- Done, not yet compiled or tested: `Engine.swift` (speed, volume, shapes, H.264, loud moments), `Model.swift` (redo, moments, export stages, iOS storage), `Import.swift` and `ExportSheet.swift`.
- To do: make `App`, `Views`, `Library`, `Cinema`, `Timeline` and `Highlights` build for iOS as well as macOS; add phone layouts; add an Xcode project; rename callers of `model.export()` to `startExport()`; show `export` as a sheet; bring the tests up to date and add new ones.
- `build.sh` and `Tests/run.sh` now live in `apple/`.
