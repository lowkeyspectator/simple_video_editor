# Pictures for the Microsoft Store

These files take the five pictures for the app's store page: the library, watching a video, trimming a clip, the highlights,
and the export window. One of GitHub's Windows machines does the work. You need no Windows computer.

The machine makes the package for the Microsoft Store from the release and installs it, because only that one shows the app's
name from the Store in its window. The download from GitHub calls itself simple_video_editor.

## Take them again for a new version

1. Release the new version first. The pictures show a finished download, not the code.
2. Open `.github/workflows/windows-pictures.yml`. Change `RELEASE` to the new release, such as `windows-v1.1`. Change `SHA256`
   to the checksums of its two zips. The release page shows them.
3. Push this to the branch `windows-store-pictures`. That starts the run. No other branch does.
4. When the run is done, get the pictures:
   `gh run download <number of the run> -n pictures`
5. Look at all five in full size before you use them.

Each picture is 2432 × 1368 dots, without the desktop, the mouse pointer or anything see-through. Microsoft wants at least
1366 × 768.

## If a run fails

The script finds buttons by the names that a screen reader says. If the app calls a button something else now, the log says
which name is missing and which ones there are. Change the name in `Program.cs`. The picture `failed.png` shows the screen at
that moment.

## The files

- `Program.cs` uses the app like a person and takes the pictures. The videos, clips and moments they show are all in there.
  It clicks with the classes of `windows/App/Tour`, so it needs that folder. `Session.cs` there has one addition for it:
  `Starter`.
- `Package.cs` starts the installed package. It uses the usual folders in Videos, so never run this on a PC with highlights
  that somebody needs. It refuses to if there are any.
- `films/` has the eight sample videos. Each file holds only 24 seconds, and its index repeats them. Windows can't jump in such
  files, so `Program.cs` first writes usual, full-length videos from them on the Windows machine.
- `films.swift` makes the files in `films/`. You only need it for other videos. It runs on a Mac and takes the drawings and the
  list of videos from `store/footage`:

  ```
  swiftc -O films.swift -o films-maker
  ./films-maker <store/footage> films
  ```
