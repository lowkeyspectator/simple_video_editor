Pick the best moments out of long videos and join them into one highlights video.

## New in 1.3.1

- **A new icon:** an H for Highlights, made of two trimming handles with a play sign between them. Otherwise, this version is the same as 1.3. After the update, the Start menu and a pinned icon on the taskbar can show the old icon until you restart your PC.

## New in 1.3

- **See what an export is doing:** how much time is left, and what the app takes from your PC right now. It shows memory, processor, graphics chip (GPU) and network. The app never goes online, so the network is only used when your files are on a network drive.
- **You can minimize the app while it exports.** The export goes on at full speed, and your PC stays awake until it's done. The taskbar shows how far it is. On a laptop, the app tells you when it's better to plug it in.
- **Shutting down asks first.** If you shut down or restart the PC during an export, Windows tells you about it and lets you decide.
- **PCs with two graphics chips:** an export tries both before the processor has to do all the work.
- **Sleep doesn't end an export.** It could fail when the PC went to sleep in the middle of it. Now it goes on when the PC wakes up.

If you have an older version, install this one over it. Your clips stay.

## New in 1.2

- **No more loud clicks.** Videos exported on Windows 10 and early versions of Windows 11 could contain very loud clicks. If you exported videos there with version 1.0 or 1.1, export them again. "Original" exports didn't have the clicks.
- **The media keys** of a keyboard or a headset work, even while another window is in front. Windows also shows the name and a small picture of the open video in its media panel, and can show them on the lock screen.
- **Right-click a clip** for everything you can do with it. The menu key works, too.
- **Videos that were trimmed on a phone** start at the right moment on Windows 10.
- **Clips that you removed give their space back.** If you remove all your clips, the app deletes its copies of their footage the second time it starts after that.

## New in 1.1

- **Background music:** play a song under all of your clips. It repeats if it's shorter, fades out at the end, and has a volume of its own.
- **Fades between clips:** a crossfade, or a fade through black.
- **Hours-long videos:** jumping around and finding loud moments is much faster.
- **Videos that are only in the cloud**, such as in OneDrive, stay there until you open, add or export them.

**Needs:** Windows 10 version 2004 or later, or Windows 11, with an Intel, AMD or Arm processor. Tested on Windows 11 version 25H2 (Arm), Windows Server 2025 and Windows Server 2022 (Intel and AMD), all on virtual machines without a graphics chip, sound or a battery. Server 2022 is built like Windows 10. **Nobody has tried the app on Windows 10 itself or on an ordinary PC yet**, so please report what doesn't work there.

## Install

1. Download `simple_video_editor-1.3.1-windows-setup.exe` below and open it. It fits every PC. Your browser may say that the file isn't commonly downloaded and ask if you want to keep it.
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

- **Nobody has heard the sound yet,** because the test machines have no sound device. That goes for the music, too. If it's missing or crackles, please report it.
- **Graphics chips, batteries and real sleep haven't been tried,** because the test machines have none of these. Please report it if the figure of the graphics chip is missing or looks wrong, or if an export doesn't go on after the PC slept.
- **Windows has the last word about sleep.** On battery it may put a laptop to sleep during an export, and closing the lid always does. The export then waits until the PC wakes up.
- **HEVC videos, which many phones record, need Microsoft's [HEVC add-on](https://apps.microsoft.com/detail/9nmzlz57r3t7)**, unless your PC came with it. The app tells you when a video needs it. HEVC, VP9 and AV1 videos were only tested on the Arm machine, not with an Intel or AMD processor.
- **On PCs whose graphics chip can't help, Full HD videos with 60 pictures a second don't play smoothly.** Neither do crossfades between Full HD videos. Going back by one picture can take about a second there. Exported videos aren't affected.
- **"Original" can't be used for every set of clips**, for example when one has a different size, a changed speed or volume, or uncompressed sound, as some cameras record it. It also can't hold music or fades. The app says which clip is the reason. Choose 1080p then.
- **"Original" with HDR recordings can flicker for a moment at a cut** in some players.
- **The size shown before an "Original" export is only an estimate.** It can still be a third off. With a few unusual test videos, the file was three times as big as shown, or only a fifth of it.
- **Videos in OneDrive itself haven't been tried yet**, only a test folder that behaves the same way.
- **The media panel hasn't been tried on Windows 10**, because Windows Server 2022 doesn't have one.
- **HDR footage gets normal colours** in every quality except "Original", so it can look different.

The [guide](https://github.com/lowkeyspectator/simple_video_editor/blob/windows-v1.3.1/windows/README.md) has more details. Please report anything else under [Issues](https://github.com/lowkeyspectator/simple_video_editor/issues).

There are also versions for [Mac](https://github.com/lowkeyspectator/simple_video_editor/releases/latest) and [Android](https://github.com/lowkeyspectator/simple_video_editor/releases/tag/android-v1.1.1).
