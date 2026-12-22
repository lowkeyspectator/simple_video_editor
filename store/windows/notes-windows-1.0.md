<!--
DRAFT, written on 21 December 2026 while the app was still being built. Before publishing:
1. Fill in the place in [BRACKETS], and check that "Tested on" is still right.
2. Try every line under "What it does" in the finished app. Change or delete what isn't true.
3. Compare "Install" with windows/README.md, and with the pictures that the build job "How Windows greets a download" takes.
4. Delete this comment and the one under "Known problems".
Title of the release: simple_video_editor 1.0 for Windows. Tag: windows-v1.0
-->
Pick the best moments out of long videos and join them into one highlights video.

**Needs:** Windows 10 version 2004 or later, or Windows 11, with an Intel, AMD or Arm processor. Tested on Windows 11 (Arm) and Windows Server 2025 (Intel and AMD), both on virtual machines without a graphics chip or sound. **Nobody has tried it on an ordinary PC yet**, so please report what doesn't work there.

## Install

1. Download `simple_video_editor-1.0-windows-setup.exe` below and open it. It fits every PC. Your browser may ask if you want to keep it.
2. Windows says that it protected your PC, because it doesn't know the app. Click **More info**, then **Run anyway**.
3. Click **Install**. The app opens, and from then on it's in the Start menu. You don't have to be an administrator.

**Why the warning?** Windows shows it for new apps that don't have a paid signature yet, because files from the internet can be harmful. It doesn't mean that something was found. Only download this app from this page.

**If Windows blocks the app without asking**, Smart App Control is on. It only lets signed or well-known apps run, and it can't make an exception for one app. You can see whether it's on in Windows Security, under App & browser control.

**Without installing:** take the zip for your processor instead, `x64` for Intel and AMD or `arm64` for Arm. Unpack it anywhere and open `simple_video_editor.exe`.

**Updates:** the app never goes online, so it can't tell you about new versions. Look for them on this page and install them over the old version. To remove the app, open Windows Settings and look under Apps. Your highlights stay in both cases.

## What it does

- **Keeps a moment in one click.** Watch until just after it, then click **Add last 8 seconds**. Trim, split and reorder clips afterwards.
- **Finds loud moments**, such as cheers, and lets you jump between them.
- **Exports without quality loss.** "Original" copies your footage and only encodes the few pictures around a cut again. You can also choose 1080p, 720p or 480p, or 4K for 4K footage.
- **Fits any shape:** wide, upright, square or 4:5, as HEVC or as H.264 for older devices.
- **Changes the speed and volume of each clip.**
- **Keeps its own copy of the footage each clip uses**, so you can delete the original videos.

Your videos stay on your PC. The app doesn't connect to the internet or collect anything. More is in the [privacy policy](https://github.com/lowkeyspectator/simple_video_editor/blob/main/PRIVACY.md).

## Known problems

<!-- ==================== KNOWN PROBLEMS: FILL IN AFTER TESTING ====================
The entry at the end follows from Windows itself. Test at least these, and add what you find:
- "Original" exports in Windows' own player, on a phone, on a Mac, and after sending them with a messaging app
- HDR footage, and footage from different cameras in one export
- a very long video, and a long export while using other apps
- a real PC with a graphics card, if everything so far ran on GitHub's machines
================================================================================ -->
**[KNOWN PROBLEMS FROM TESTING GO HERE]**

- **HEVC videos, which many phones record, need Microsoft's [HEVC add-on](https://apps.microsoft.com/detail/9nmzlz57r3t7)**, unless your PC came with it. The app tells you when a video needs it.

More details are in the [review](https://github.com/lowkeyspectator/simple_video_editor/blob/windows-v1.0/docs/REVIEW.md). Please report anything else under [Issues](https://github.com/lowkeyspectator/simple_video_editor/issues).
