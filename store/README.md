# Publishing

What it takes to publish the apps: release scripts, checks, and the pictures for the stores. The store texts say the same as [the privacy policy](https://github.com/lowkeyspectator/simple_video_editor/blob/main/PRIVACY.md): if an app starts to store or send something new, change the policy first.

- **`texts.md`** has the texts of the store pages, the note for Apple's reviewer and the answers to Apple's questions.
- **`release-mac.sh COMMIT FOLDER`** builds the Mac app, signs it, has Apple check it, packs it for GitHub, and starts the packed app once on empty folders. **`notes-mac-2.2.2.md`** are the notes of the current version, a good start for the next one. Before publishing, **`checks/update-mac.sh COMMIT FOLDER`** installs the new app over the public one with clips in it, and checks that only copies of removed clips go away. Version 2.0.1 was made from the branch `mac-2.0.1`.
- **`release-ios.sh COMMIT FOLDER`** builds the iPhone and iPad app, checks it with `check-ios.sh` and signs it for the App Store. With `UPLOAD=test` it also uploads it to App Store Connect for your own team only, and with `UPLOAD=store` for the App Store. Xcode can't sign while the Mac's screen is locked; `WAIT=1` waits until it is unlocked.
- **`android/release-android.sh COMMIT FOLDER`** builds and signs the Android app for GitHub and Google Play. The key and its password come from the environment and are never in here.
- **`android/check-apk.sh APK`** checks an Android app before people get it: the key, the permissions, the version, and private names left inside.
- **`android/notes-android-1.0.md`** are the published notes of Android 1.0, **`android/notes-android-1.0.1.md`** those of the fix for Android 10, **`android/notes-android-1.0.2.md`** those of the fix for phones with little free storage, **`android/notes-android-1.1.md`** those of the version with music and fades, **`android/notes-android-1.1.1.md`** those of the version that deletes the last copies, too, **`android/notes-android-1.2.md`** those of the current version with the export screen and the new icon, a good start for the next one, and **`android/play-answers.md`** has the answers to Google Play's questions.
- **`android/pictures.sh`** helps to take the Google Play pictures from an emulator, for phones and tablets, and says how they were made.
- **`windows/release-windows.sh COMMIT FOLDER`** gets the Windows downloads that GitHub built and tested, and checks them with **`windows/check-windows.py`**. **`windows/notes-windows-1.3.1.md`** are the notes of the current version, a good start for the next one. Those of 1.0 to 1.3 are beside it. Before publishing, the update from the last version has to pass, too: the job "Update from the last release" on `native-windows`.
- **`windows/microsoft-store.md`** says how the package for the Microsoft Store is made and tested, what is still missing, and the steps in Partner Center.
- **`footage/`** makes the sample videos that the pictures show. Everything in them is drawn by `scenes.metal`, so no picture shows anything that belongs to someone else. `footage/make.sh FOLDER` makes all eight in about 3 minutes, and `footage/make.sh FOLDER ipad` six in 4K for an iPad. `footage/tune.py` makes the song.
- **`art/`** makes the icon and banner for Google Play and the pictures for the Microsoft Store: `art/make.sh`.
- **`checks/`** has small tools for looking into something: the start and the exports on a simulator, unusual videos, and whether the simulator can mix pictures at all.
- **`check-ios.sh APP`** checks a built iPhone app for what Apple's upload check rejects: the icon, the privacy file, missing explanations for permissions, private names left inside, and more.

Only **`publish.sh SYSTEM COMMIT FOLDER`** publishes something: it takes the files that one of the three release scripts for GitHub has checked, puts them on GitHub with their notes, compares the public download, and makes the pages of the other versions lead to it. `DRY=1` shows what it would do.

## Pictures and files for crash reports

The finished pictures for all stores are on the branch `store-files`. How they were made:

- **App Store:** `ios-pictures.md`, with `ios-clips.py`
- **Google Play:** `android/pictures.sh`. Use the landscapes and not the football match: Google can reject an app whose pictures look made for children.
- **Microsoft Store:** the branch `windows-store-pictures`

The same branch keeps what turns a crash report back into function names, in `crash-reports/`: one file for each version that people have. Add those of every new version. `release-android.sh` and `release-mac.sh` leave them in their folders.

## Apple's review

- Reviewers open the app on an iPad with no videos on it, so they need one. The note to them links to `Sunday-match.mp4` on the branch `sample-video`, and the same file is attached in App Store Connect, which takes at most 10 MB. Keep the branch while a version is in review. The film was made in `footage/` with `film . 6 24 78 0.75 1280 720 0 Sunday-match.mp4`, after building `film` as `make.sh` does.
- The build has to be uploaded with `UPLOAD=store`. One uploaded with `UPLOAD=test` can never be submitted.
- To change what is waiting for review: upload the new build and wait until Apple has processed it (3 minutes for build 14). Then click "remove this version from review" on the version page, change number, texts, pictures and build in the same entry, save, and click "Add for Review" and "Submit for Review". The place in the queue is lost.
- The version on the App Store page has to be the one of the build, and Apple takes each build number only once.
- The version is set to "Manually release", so approval alone doesn't make it public.
