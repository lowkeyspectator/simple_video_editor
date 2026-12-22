# Publishing

What it takes to publish the apps: release scripts, checks, and the pictures for the stores. The store texts say the same as [the privacy policy](https://github.com/lowkeyspectator/simple_video_editor/blob/main/PRIVACY.md): if an app starts to store or send something new, change the policy first.

- **`release-mac.sh COMMIT FOLDER`** builds the Mac app, signs it, has Apple check it, packs it for GitHub, and starts the packed app once on empty folders. **`notes-mac-2.1.2.md`** are the notes of the current version, a good start for the next one. Version 2.0.1 was made from the branch `mac-2.0.1`.
- **`release-ios.sh COMMIT FOLDER`** builds the iPhone and iPad app, checks it with `check-ios.sh` and signs it for the App Store. With `UPLOAD=test` it also uploads it to App Store Connect for your own team only, and with `UPLOAD=store` for the App Store.
- **`android/release-android.sh COMMIT FOLDER`** builds and signs the Android app for GitHub and Google Play. The key and its password come from the environment and are never in here.
- **`android/check-apk.sh APK`** checks an Android app before people get it: the key, the permissions, the version, and private names left inside.
- **`android/notes-android-1.0.md`** are the published notes of Android 1.0, **`android/notes-android-1.0.1.md`** those of the fix for Android 10, **`android/notes-android-1.0.2.md`** those of the fix for phones with little free storage, and **`android/play-answers.md`** has the answers to Google Play's questions.
- **`android/pictures.sh`** helps to take the Google Play pictures from an emulator, and says how those of 1.0 were made.
- **`windows/release-windows.sh COMMIT FOLDER`** gets the Windows downloads that GitHub built and tested, and checks them with **`windows/check-windows.py`**. **`windows/notes-windows-1.0.md`** and **`windows/notes-windows-1.1.md`** are the notes of the two versions. Before publishing, the update from the last version has to pass, too: the job "Update from the last release" on `native-windows`.
- **`windows/microsoft-store.md`** says how the package for the Microsoft Store is made and tested, what is still missing, and the steps in Partner Center.
- **`footage/`** makes the sample videos that the pictures show. Everything in them is drawn by `scenes.metal`, so no picture shows anything that belongs to someone else. `footage/make.sh FOLDER` makes all eight in about 3 minutes.
- **`art/`** makes the icon and banner for Google Play and the pictures for the Microsoft Store: `art/make.sh`.
- **`check-ios.sh APP`** checks a built iPhone app for what Apple's upload check rejects: the icon, the privacy file, missing explanations for permissions, private names left inside, and more.

Only **`publish.sh SYSTEM COMMIT FOLDER`** publishes something: it takes the files that one of the three release scripts for GitHub has checked, puts them on GitHub with their notes, compares the public download, and makes the pages of the other versions lead to it. `DRY=1` shows what it would do.

## Screenshots

The app looks for new videos when it opens. On a simulator, copy the sample videos into the app's `Documents/Videos` and keep their file dates, because the app shows them. Set a neutral clock and battery first:

    xcrun simctl status_bar DEVICE override --time "9:41" --batteryState discharging --batteryLevel 100 --wifiBars 3 --cellularBars 4
    xcrun simctl io DEVICE screenshot --type=png picture.png

Apple takes 1206 × 2622 pixels for an iPhone and 2752 × 2064 for an iPad on its side, without transparency. For Google Play, use the landscapes and not the football match: Google can reject an app whose pictures look made for children.

## Apple's review

- Reviewers open the app on an iPad with no videos on it, so they need one. The note to them links to `Sunday-match.mp4` on the branch `sample-video`, and the same file is attached in App Store Connect, which takes at most 10 MB. Keep the branch while a version is in review. The film was made in `footage/` with `film . 6 24 78 0.75 1280 720 0 Sunday-match.mp4`, after building `film` as `make.sh` does.
- The build has to be uploaded with `UPLOAD=store`. One uploaded with `UPLOAD=test` can never be submitted.
- The version on the App Store page has to be the one of the build, and Apple takes each build number only once.
- The version is set to "Manually release", so approval alone doesn't make it public.
