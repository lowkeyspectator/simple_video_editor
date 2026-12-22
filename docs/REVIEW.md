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
| HDR footage is exported as Rec. 709, except in "Original" | Colours can change. After version 2.1.2 the export window says so |
| Undo has no redo | A mistaken undo is lost |
| No way to point a missing clip at a moved video | The clip has to be made again if its copy is gone too |
| Signed for local use only, not notarized | Other people's Macs will warn or refuse to open it |

## "Original" exports on Windows

**Fixed after version 2.0, on 22 December 2026.** `Joiner.swift` now writes these files without a picture edit list or hidden frames, and moves the first picture of H.264 exports to 0. Four test files (H.264 from two encoders, 8-bit HEVC, 10-bit HDR HEVC and an H.264 export) played on Windows 11 (Arm) with every picture right and on time. The two H.264 files did too on Windows Server 2025 (x64), which can't play HEVC. Both were virtual machines without a graphics chip; no real PC has been tried. What follows is about version 2.0.

An "Original" export shows the wrong picture on Windows when a clip starts between two keyframes.

- **Cause:** nothing is re-encoded, so the file also holds the frames from the last keyframe up to the cut, and an edit list tells the player to skip them. Windows doesn't follow such lists correctly.
- **Seen:** a three-clip export from this app was read by Windows' own media framework on Windows 11 (Arm) and Windows Server 2025 (x64). On both, 271 of 285 frames came out, starting 0.4 s late, with wrong frames around the first cut and about 1.2 s of jumping back and forth around the second.
- **In version 2.0:** choose 1080p, 720p or another re-encoded quality for videos that will be watched on Windows. The same three clips at 1080p were tested on the same machines:
  - H.264: every frame was right and in order on both. On Windows 11 the picture is 2 frames (0.07 s) late, because it ignores the edit list that marks where the picture starts.
  - HEVC: exact on Windows 11. Windows Server can't play HEVC.
- **The new joiner** re-encodes only the frames from each cut to the next keyframe and copies the rest. The Windows version's joiner works this way and plays correctly there.
- These were virtual machines, not real PCs, and the Windows Media Player app itself was not tried.

## "Original" exports of mixed footage on Android

**Changed after version 2.0, on 22 December 2026.** The new files have a single `stsd` entry. On emulators with Android 10 and 17, H.264 joined from two encoders now plays correctly in both players. In the first HEVC test file, 24 pictures were missing after the first one: Android's decoder can't change `sps_max_num_reorder_pics` or `sps_max_dec_pic_buffering` before it has shown a picture. So the joiner now writes the same, highest limits into every VPS and SPS. With that, all 294 pictures of the test file were right on both emulators, and on Windows 11. What follows is about version 2.0.

An "Original" export that joins clips from different cameras or encoders can show some of its clips as black or broken on Android.

- **Cause:** such a file has more than one entry in its video sample description box (`stsd`), one for each kind of footage. Media3, Google's player library, keeps only the last entry and uses it for the whole track.
- **Seen:** two H.264 clips from differently set-up encoders were joined and played on an Android 17 emulator with software decoders. In both Android's MediaPlayer and Media3, the first clip was black with a few broken blocks and the second was right. Clips from one encoder, and an H.264 1080p export of the mixed clips, played correctly. Real devices and older Android versions have not been tried.
- **In version 2.0:** choose a re-encoded quality when the clips come from different cameras.

## Missing features

1. **First:** iPhone, iPad, Android and Windows apps; upright, square and 4:5 export; H.264 export; slow motion and volume for each clip; finding loud moments; sharing and saving to Photos; redo; library search.
2. **Next:** titles, crop and rotate, more than one project.
3. **Later:** syncing projects between devices, HDR export, automatic captions, store releases.

## Decisions

- A separate native app for each system, in one repository: Swift (`apple/`), Kotlin (`android/`), C# (`windows/`).
- `highlights.json` stays readable by every version. New fields are optional.
- Windows is built on GitHub's machines, because it can't be built on a Mac.

## Toolchain notes

- Android versions looked up on 21 December 2026: Gradle 9.9.4, Media3 1.11.2, Compose BOM 2026.12.00, Kotlin 2.5.0. AGP's latest stable still needs choosing (9.6.0 is at rc01).
- Media3's documentation does not promise that joining several trimmed clips avoids re-encoding. Check `ExportResult.OptimizationResult` before calling an Android export lossless.

## Status of this branch

- `apple/` builds for Mac, iPhone and iPad (`apple/SimpleVideoEditor.xcodeproj`, or `apple/build.sh` for the Mac alone).
  - Tested on 21 December 2026: the Mac interaction, lossless and feature checks all pass. On iPhone and iPad simulators, playback, trimming, adding, reordering, exporting, adding from Photos and saving to Photos were tried by hand.
  - Tested on 22 December 2026: music, fades, the sound along the trim strip and finding moved videos pass their checks on the Mac. On the iPhone simulator, a missing clip was found again and a video with music and crossfades was exported. Nobody has listened to the result yet.
  - Apple's HEVC decoder reads only the settings in the file's header, and ignores those in front of key pictures. So HEVC recordings whose settings differ, from each other or from the encoder that fills in around the cuts, each get numbers of their own there. Two test files written this way, 8-bit and 10-bit, had all 294 pictures right on a Windows 11 virtual machine. The 8-bit one was also right on Android 10 and 17 emulators, which can't decode 10-bit HEVC. No real PC or phone has been tried.
  - **Fixed in version 2.1.1:** in "Original" HEVC exports of 2.1, Apple's players can fail to jump to the few pictures shown just before an open key picture. Playing straight through is not affected. The header now names the kind of every key picture (the `sync` sample group, which Apple's own files have too), and in the test files every picture can be jumped to. Test files with this change play correctly on a Windows 11 virtual machine (8-bit and 10-bit) and on Android 10 and 17 emulators (8-bit only).
  - The new joiner passes its checks with footage from Apple's encoders. It also joined 36 videos that come with macOS, made with other settings, from 168×168 to 4K at 240 frames a second, with every picture right. It refused the 47 HEVC videos with a see-through background, and one H.264 video of 256×255.
  - It has not been tried with recordings from real phones, cameras or YouTube. There were none to test with.
  - Not tested yet: real devices, adding videos from Files, sharing, deleting a video, large text and VoiceOver on iOS, and performance measurements.
- `android/` and `windows/` are being built on their own branches.
