# Simple Video Editor for Windows

The native Windows version, written in C# with WinUI 3, the toolkit behind Windows 11's own apps. It does what the Mac app does: watch, press one button to keep the last few seconds, trim, reorder, add music and fades, export. `highlights.json` has the same form on every system.

## Get it

1. Download `simple_video_editor-1.3.1-windows-setup.exe` from the [releases page](https://github.com/lowkeyspectator/simple_video_editor/releases). It has the right version for every PC, with an Intel, AMD or Arm processor.
2. Open it. Windows says that it protected your PC, because the app isn't signed yet and Windows doesn't know it. Click **More info**, then **Run anyway**.
3. Click **Install**. The app opens, and from then on it is in the Start menu.

It needs Windows 10 version 2004 or later, no administrator and nothing else. A newer version installs over the older one. To remove the app, open Windows Settings and look under Apps. Your highlights and their footage stay.

So far it has only been tested on GitHub's virtual machines: Windows 11 on Arm, and Windows Server 2025 and 2022 on x64. Server 2022 is built like Windows 10. These machines have no graphics chip and no battery. Nobody has tried the app on Windows 10 itself or on an ordinary PC yet, so please [report](https://github.com/lowkeyspectator/simple_video_editor/issues) what you see.

**Without installing:** the releases page also has a zip for each kind of processor, `x64` for Intel and AMD and `arm64` for Arm. Unpack it anywhere and start `simple_video_editor.exe`.

**The newest build:** GitHub builds and tests every change to the app's code. Open the newest green run of [Windows app](https://github.com/lowkeyspectator/simple_video_editor/actions/workflows/windows.yml?query=is%3Asuccess) that lists the installer at the bottom of its page. GitHub asks you to sign in for the download.

If **Smart App Control** is on, Windows 11 blocks apps that aren't signed, and it can't make an exception for one app. You can see whether it is on in Windows Security, under App & browser control.

HEVC videos, which many phones record, need Microsoft's [HEVC add-on](https://apps.microsoft.com/detail/9nmzlz57r3t7) unless the PC came with it. The app says so when a video needs it.

## Where things are kept

`Videos\simple_video_editor\` holds the highlights list (`highlights.json`), the list as it was when the app last opened (`highlights-backup.json`), and the copied footage and music (`Shots\`). The window's place and your choices are in `%LOCALAPPDATA%\simple_video_editor\settings.json`. If something unexpected happens, its details are added to `problems.txt` next to that. In the version from the Microsoft Store, both are in `%LOCALAPPDATA%\Packages\<package>\LocalCache\Local\simple_video_editor\`, and Windows deletes them with the app.

## Keys

Press **F1** in the app for the full list. They match the Mac app, with Ctrl in place of ⌘. **F11** or **F** fills the screen. The media keys of a keyboard or a headset work as well, even while another window is in front.

## While an export runs

You can minimize the app or use other programs. The export goes on at full speed, and the PC stays awake until it's done. The taskbar shows how far it is, and the app's button there blinks at the end. Closing the app or shutting the PC down would end the export, so the app asks first.

Windows has the last word about sleep. On battery it may put a laptop to sleep after a while, and closing the lid always does. The export then waits, and goes on when the PC wakes up. The export screen says whether you should plug the PC in.

It also shows the time left and what the app takes from the PC, once a second: memory, processor and graphics chip (GPU), counted as in Task Manager, and the network. The app never goes online, so that is only used when your files are on a network drive.

Playing, the small pictures, crossfades and exports use the graphics chip wherever it can do the work. In a PC with two, an export tries both. If a driver makes mistakes or gives up, the processor takes over.

## Build

On a Windows PC, install the [.NET 10 SDK](https://dotnet.microsoft.com/download) and run this in the repository's folder. On a PC with an Arm processor, write `win-arm64`.

```powershell
dotnet run --project windows/App -r win-x64
```

Visual Studio 2026 can build it too, from `windows/SimpleVideoEditor.slnx`.

What people download is compiled ahead of time, so that it starts at once. That needs PowerShell 7 and Visual Studio's [C++ tools](https://learn.microsoft.com/dotnet/core/deploying/native-aot/#prerequisites):

```powershell
windows/package.ps1
```

The zip for your kind of processor is then in `windows\artifacts\package`. GitHub makes both and joins them into the installer with `setup.ps1` and [Inno Setup](https://jrsoftware.org/isinfo.php).

## Code

| Folder | What it does |
|---|---|
| `Core` | Everything that doesn't need Windows: clips, undo, saving, loud moments, export choices, sound, and `Mp4/`, which reads MP4 files and joins them without re-encoding |
| `Media` | Video through Windows' Media Foundation and Direct3D: decoding, playback, thumbnails, re-encoded export |
| `App` | The window, in WinUI 3 |
| `App/Tour` | Starts the app, uses it like a person would, and takes screenshots |
| `Tests` | Checks for `Core` and `Media`. `Windows/watch.cpp` shows what Windows itself makes of our files, and `Windows/install.ps1` installs, updates and removes the app. `Apple/every.swift` runs on a Mac, and checks that Apple's players find every picture of those files |

## How "Original" keeps the quality

Compressed video can only be cut cleanly at a key picture, and there is often just one every few seconds. The usual ways around that go wrong on Windows: with an edit list it shows the wrong pictures, and pictures hidden by giving them no time flash up at each cut. So the app encodes just the few pictures between a cut and the next key picture again, and copies everything else as it is. If this PC can't encode that format, it falls back to hiding pictures.

Two more rules keep the files playable elsewhere: clips from different cameras share one sample entry, because Android's player can't handle several, and the sound track has a plain edit list, without which Apple's players start the sound 44 ms early.

## What Windows 10 gets wrong

Three mistakes of Windows 10 would end up in people's videos, so the app doesn't rely on it there. It does the same on every version, and the tests also run on Windows Server 2022, which has these mistakes too.

- **Loud clicks.** Its AAC encoder spoils a packet now and then, near a sudden loud sound, and then every player gives a click that is far louder than anything else. `SoundEncoder.cs` decodes each packet right away, compares it with what went in, and replaces a spoiled one with a packet of its own (`AacPacket.cs`).
- **Colours.** Its exports don't say which colours they use, so players guess, and guess wrong for small ones. `Contents.cs` adds that note.
- **Trimmed videos.** Phones trim a video by leaving the cut-off part in the file and noting where it begins now. Windows 10 then skips everything up to the next key picture, so the beginning stands still. `Front.cs` gives Windows another index without that note, and the app does the counting itself. The same index makes every jump in a long video quick.

## Licence

The app is under the [MIT License](../LICENSE). It contains .NET and the Windows App SDK by Microsoft, whose terms are in `Licenses.txt` next to the app. By using it you accept them.
