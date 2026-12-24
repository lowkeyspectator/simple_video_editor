# Finished pictures, and files for crash reports

What the store pages of [simple_video_editor](https://github.com/lowkeyspectator/simple_video_editor) use. How each picture is made stands in `store/` on the branch `publishing`. This branch shares no history with the others, so it can be replaced without making them bigger.

| Folder | What it holds | Shows |
|---|---|---|
| `app-store-iphone` | five pictures, 1206 × 2622 | version 2.1.1, the export picture 2.2.0 |
| `app-store-ipad` | five pictures, 2752 × 2064. The page uses the first four | version 2.1.3 |
| `google-play` | five phone pictures, 1080 × 1920, icon, banner with and without words, and the recording that Google wants for work in the background. `exporting-in-the-background.md` shows it without a download | version 1.1, the export picture and the recording 1.1.1, the icon 1.2 |
| `google-play-tablet` | four tablet pictures, 2560 × 1440 | version 1.1, the export picture 1.1.1 |
| `microsoft-store` | five pictures, 2432 × 1368, and the tile, poster and box | version 1.1 |

Everything in the pictures is our own: the videos are drawn by a program, and the song is ours.

## Crash reports

`crash-reports/` turns the addresses in a crash report back into function names.

- **Android:** unpack the file of that version, then run `retrace android-1.2-mapping.txt report.txt`. `retrace` comes with Android's command-line tools.
- **Mac, iPhone and iPad:** unpack the file of that version, then run `atos -o simple_video_editor.app.dSYM/Contents/Resources/DWARF/simple_video_editor -arch arm64 -l LOAD_ADDRESS ADDRESS`, with both addresses from the report. In Xcode, it's enough that the unpacked file is somewhere on the Mac.
