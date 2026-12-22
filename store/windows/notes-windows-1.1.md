Pick the best moments out of long videos and join them into one highlights video.

## New in 1.1

- **Background music:** play a song under all of your clips. It repeats if it's shorter, fades out at the end, and has a volume of its own.
- **Fades between clips:** a crossfade, or a fade through black.
- **Change clips while the highlights play.** They go on at the same moment.
- **Hours-long videos:** jumping around and finding loud moments is much faster.
- **Videos that are only in the cloud**, such as in OneDrive, stay there until you open, add or export them.
- **Smoother playback** of videos with 30 pictures a second, and a better estimate of the size of "Original".

If you have version 1.0, install this one over it. Your clips stay.

**Needs:** Windows 10 version 2004 or later, or Windows 11, with an Intel, AMD or Arm processor. Tested on Windows 11 version 25H2 (Arm) and Windows Server 2025 (Intel and AMD), both on virtual machines without a graphics chip or sound. **Nobody has tried it on Windows 10 or on an ordinary PC yet**, so please report what doesn't work there.

## Install

1. Download `simple_video_editor-1.1-windows-setup.exe` below and open it. It fits every PC. Your browser may say that the file isn't commonly downloaded and ask if you want to keep it.
2. Windows says that it protected your PC, because it doesn't know the app. Click **More info**, then **Run anyway**.
3. Click **Install**. The app opens, and from then on it's in the Start menu. You don't have to be an administrator.

**Why the warning?** Windows shows it for new apps that don't have a paid signature yet, because files from the internet can be harmful. It doesn't mean that something was found. Only download this app from this page.

**If Windows blocks the app without asking**, Smart App Control is on. It only lets signed or well-known apps run, and it can't make an exception for one app. You can see whether it's on in Windows Security, under App & browser control.

**Without installing:** take the zip for your processor instead, `x64` for Intel and AMD or `arm64` for Arm. Unpack it anywhere and open `simple_video_editor.exe`. Windows may warn about it in the same way.

**Updates:** the app never goes online, so it can't tell you about new versions. Look for them on this page and install them over the old version. To remove the app, open Windows Settings and look under Apps. Your highlights stay in both cases.

## What it does

- **Keeps a moment in one click.** Watch until just after it, then click **Add last 8 seconds**. Trim, split and reorder clips afterwards.
- **Finds loud moments**, such as cheers, and lets you jump between them.
- **Exports in the best quality.** "Original" copies your footage and only encodes the few pictures around a cut again. You can also choose 1080p, 720p or 480p, or 1440p and 4K for footage that is that sharp.
- **Fits any shape:** wide, upright, square or 4:5, as H.264, or as the smaller HEVC if your PC can make it.
- **Adds background music, and fades between clips.**
- **Changes the speed and volume of each clip.**
- **Keeps its own copy of the footage each clip uses**, so you can delete the original videos.

Your videos stay on your PC. The app itself doesn't connect to the internet or collect anything. More is in the [privacy policy](https://github.com/lowkeyspectator/simple_video_editor/blob/main/PRIVACY.md).

The app contains parts by Microsoft and others. By using it you accept their terms, which are in `Licenses.txt` next to the app.

## Known problems

- **On Windows 10 and early versions of Windows 11, an exported video can contain very loud clicks.** Turn the volume down when you first play it. They come from the part of Windows that packs the sound, at sudden loud sounds such as clapping, with and without music. "Original" exports don't have them, because they copy the recorded sound, and neither do your highlights while they play in the app. The newest Windows 11 isn't affected. We found this on Windows Server 2022, which is built like Windows 10. Version 1.2 doesn't make them any more. If you exported videos there, export them again with it.
- **On those versions of Windows, exports in 480p can have slightly different colours.** Version 1.2 fixes this, too.
- **Nobody has heard the sound yet,** because the test machines have no sound device. That goes for the music, too. If it's missing or crackles, please report it.
- **HEVC videos, which many phones record, need Microsoft's [HEVC add-on](https://apps.microsoft.com/detail/9nmzlz57r3t7)**, unless your PC came with it. The app tells you when a video needs it. HEVC, VP9 and AV1 videos were only tested on the Arm machine, not with an Intel or AMD processor.
- **On PCs whose graphics chip can't help, Full HD videos with 60 pictures a second don't play smoothly.** Neither do crossfades between Full HD videos. Going back by one picture can take about a second there. Exported videos aren't affected.
- **In hours-long videos with 50 or 60 pictures a second, the picture can still take up to about a second to follow a jump.** Other long videos are fast now.
- **"Original" can't be used for every set of clips**, for example when one has a different size, a changed speed or volume, or uncompressed sound, as some cameras record it. It also can't hold music or fades. The app says which clip is the reason. Choose 1080p then.
- **"Original" with HDR recordings can flicker for a moment at a cut** in some players.
- **The size shown before an "Original" export is only an estimate.** It can still be a third off. With a few unusual test videos, the file was three times as big as shown, or only a fifth of it.
- **Videos in OneDrive itself haven't been tried yet**, only a test folder that behaves the same way.
- **HDR footage gets normal colours** in every quality except "Original", so it can look different.

The [guide](https://github.com/lowkeyspectator/simple_video_editor/blob/windows-v1.1/windows/README.md) has more details. Please report anything else under [Issues](https://github.com/lowkeyspectator/simple_video_editor/issues).

There are also versions for [Mac](https://github.com/lowkeyspectator/simple_video_editor/releases/latest) and [Android](https://github.com/lowkeyspectator/simple_video_editor/releases/tag/android-v1.1.1).
