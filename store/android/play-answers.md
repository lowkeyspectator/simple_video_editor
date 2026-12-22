# Google Play answers for the Android app, version 1.1.1

Version 1.1.1 will be the first one on Google Play. The answers were compared with the code of 1.1, commit 1c93218, and with Google's own pages, listed at the end, on 22 December 2026. Since then, 1.1.1 (commit aec8a43) has only changed when the copies of removed clips are deleted and what the export window says about "Original", so the answers fit it, too. Nothing has been entered or sent anywhere. `check-apk.sh` shows the permissions that most of these answers rest on. They are the same in 1.1.1 as in 1.0.2. Run it again for a later version.

## Missing in the app for Google Play

Nothing. Version 1.1.1 has code 5 and is on GitHub since 22 December 2026. Google Play can take the same one (see "Moving from GitHub to Google Play"). The app links to the privacy policy on its first screen and in its menu, and has its final application id, `io.github.lowkeyspectator.simplevideoeditor`. Once Google Play knows that id, it can't be changed or reused.

## What the developer has to do personally

These need your account, your identity or your agreement.

**Before the GitHub release**

1. **Keep a backup of the lasting key**, which exists since 21 December 2026. Without it, nobody can ever update the GitHub version. Keep two copies in different places, and the password apart from them.
2. **Register the app's name and key** in Play Console under Android developer verification: click Register package name, enter the application id, click Add key and enter the SHA-256 fingerprint that `check-apk.sh` prints. From 50 installs on, you may also have to prove that the key is yours, so do this right at the release. Downloads from GitHub work without it today. Since 30 September 2026 Google asks for it in Brazil, Indonesia, Singapore and Thailand, but only for apps from stores that take part, and its FAQ says that this doesn't cover direct downloads yet. In 2027 it's meant to cover all apps worldwide. People would then have to allow unregistered apps in a separate setup that includes a one-day wait. Creating the app in Play Console (step 6) registers its name by itself. Google doesn't say that this also covers the key of the GitHub version, so look there whether the key is listed.

**For Google Play**

3. **Look up your account type and when it was opened.** A personal account opened after 13 November 2023 first needs a closed test with at least 12 people for 14 days in a row. Someone who leaves and comes back starts again. Only then can you apply to make the app public, and the answer usually takes up to seven days. A business can turn a personal account into an organization account. That needs its website and a D-U-N-S number, which is free, and can't be undone. The test rule only names personal accounts, but Google doesn't say what happens to apps that already exist. After the change, wait at least 72 hours before you submit a new app.
4. **Check what Google shows about you.** It publishes verified details such as your legal name and address and a developer email address, and a phone number for organizations. What exactly depends on the account type and on whether you earn money with your apps.
5. **Declare whether you're a trader** under the laws of the European Economic Area and the United Kingdom, by 1 February 2027. This counts for all your apps together, wherever they are offered. Without it, Google can block updates and remove the apps. Google doesn't decide this for you. It says that a personal hobby is unlikely to make you a trader. From 1 March 2027, it shows everyone the contact details of traders. For someone with a personal account, these include an address and a phone number.
6. **Create the app.** This includes accepting the Developer Program Policies, the US export laws and the Play App Signing terms. You also need a contact email address, which everyone can see.
7. **Set up our own signing key** before the first upload (see below).
8. **Fill in the App content forms** (see below). The content rating also asks for an email address.
9. **Give Google a link to the short screen video** for the background work form (see below). It's recorded: `google-play/exporting-in-the-background.mp4` on the branch `store-files`.
10. **Fill in the store page:** name (up to 30 characters), short description (80), full description (4,000), icon (512 × 512), feature graphic (1024 × 500) and 2 to 8 phone screenshots. The category is Video Players and Editors.
11. **Upload the `.aab` file** to internal testing, try it on a phone, and then send it for review.

## App content forms

| Form | Answer | Why |
|---|---|---|
| Privacy policy | The link above | It has to be a public web page, not a PDF. |
| Ads | No | The app shows no advertising. `build.gradle.kts` lists no ad library, only Google's AndroidX, Compose and Media3 and Kotlin's own. |
| Sign-in details | Nothing is locked | There are no accounts. Everything works right after installing. |
| Data safety | No, the app collects and shares none of the listed data | See below. |
| Target age | 18 and over, with Restrict Minor Access off | See below. |
| Content rating | No to every question about violence, sex, language, drugs, gambling, or people meeting or sharing inside the app | The app brings no content of its own. It shows the person's own videos and plays their own music, and has no chat, shop, accounts or location. |
| Foreground services | Two types | See below. |
| Financial features | My app doesn't provide any financial features | Every app has to answer this. |
| Health apps | My app doesn't provide any health features | Every app has to answer this. |
| Sensitive permissions | None | Videos come from Android's own picker, from Files or from another app's Share menu, and music from Files. The app can't look through the gallery or the music, so it needs neither `READ_MEDIA_VIDEO` nor `READ_MEDIA_AUDIO`. |
| Advertising ID, news, government | No, if Play Console asks | The app doesn't have the `AD_ID` permission and is neither a news nor a government app. I found no Google page that describes these questions for an app like this. |

**Data safety.** Google counts data as collected when it leaves the phone. The app doesn't have the `INTERNET` permission, so it can't send anything, and it contains no library for ads, statistics or crash reports. Sharing a finished video doesn't count, because the person starts it.
- Android's own backup can put the app's settings, but no videos or clips, into the person's Google account (`res/xml/moving.xml`). We never receive them. When someone moves to a new phone, Android can also take the highlights and their footage along, from phone to phone. Google's page mentions neither case.
- The player library would add the `ACCESS_NETWORK_STATE` permission. The app removes it, because it never goes online. Playing and exporting work without it.

**Target age.** This is your decision. Nothing in the app is made for children, and choosing a younger group can bring in Google's rules for family apps. Leave Restrict Minor Access off, because the app isn't unsuitable for younger people. Don't use pictures of children or childlike drawings on the store page. Google can reject an app whose store page seems made for children when the form says otherwise.

## Foreground services

This form asks about each kind of background work. The app has one service, `ExportService`. Android 15 and later call its work media processing. Older versions don't know that type, so there it runs as data sync, which the manifest allows only up to Android 14.

| | Media processing | Data sync |
|---|---|---|
| Permission | `FOREGROUND_SERVICE_MEDIA_PROCESSING` | `FOREGROUND_SERVICE_DATA_SYNC` |
| Use case to choose | Media transcoding | Local processing: Other |

Texts for both:

- **What it does:** "When the person taps Export, the app joins the clips they chose into one video, with the music and fades they added. This can take several minutes. A notification shows the progress and has a Cancel button. The service only starts after that tap, and stops as soon as the video is saved or the export is cancelled or fails."
- **If it starts later:** "The person is waiting for the video they just asked for. If nothing happens right away, the Export button seems broken."
- **If it's interrupted:** "An unfinished video can't be used or continued. The person has to start again from the beginning and wait again."
- **Add for data sync:** "Used only on Android 10 to 14, which don't have the media processing type. Everything happens on the phone. Nothing is transferred."

**Video:** open a video, add clips of a minute or more altogether, tap Export, choose 1080p, start and allow notifications when the app asks. It only asks once an export has run for 1.5 seconds, and a short one can be over before that. Go to the home screen, open the notifications, show the progress and the Cancel button, wait until it's done and tap the notification, which shows the finished video. Google wants to see the person start the work themselves. The recording of 1.1.1 shows all of this in 2:19 minutes, with a film of 48 seconds.

This matches Google's conditions in the code (`Exports.kt`): it's a main feature, it starts with a tap, it's visible, it can be stopped, and it ends when the work is done. Since Android 15, an app gets six hours of this a day. When they run out, the app cancels the export and deletes the unfinished file.

## Our own signing key

Android only installs an update that has the same application id, the same key and at least the same version code. For new apps, Google Play makes new keys of its own. People with the GitHub version would then have to uninstall it, which deletes their clips. So Google Play has to use our key:

1. **The key exists** since 21 December 2026. It's an RSA key with 4096 bits, valid until 2056. Google Play takes RSA keys with 2048 bits or more that are valid past 22 October 2033, and recommends at least 25 years. The file has one password, so `RELEASE_KEYSTORE_PASSWORD` and `RELEASE_KEY_PASSWORD` are the same.
2. **Sign the GitHub version with it.** `release-android.sh` does this, and signs the `.aab` for Google Play with the same key.
3. **Give Google a copy before the first upload.** In Play Console, open Protected with Play > Play Store distribution > Go to Play app signing, click **Change key** and choose to provide a copy of your app signing key. This is possible until a version reaches open testing or production. The page provides a small program (PEPK) and the exact command. It encrypts the key on your Mac, and you upload the result. You need admin rights in the account.
4. **Compare the fingerprints.** The SHA-256 fingerprint of the app signing key in Play Console has to match the one from `check-apk.sh`. Don't publish until it does.

Don't leave this for later. The key is fixed once a version reaches open testing or production, and even internal and closed testers would have to reinstall after a change. If you ever lose the key, Google Play can go on with its copy, but the GitHub version can't be updated any more.

There is another way: Google makes the key, and you offer the APK that Google signed on GitHub. Then there is no key to lose, but the app has to be set up in Play Console before the GitHub release.

## Moving from GitHub to Google Play

- With the same key, people open the app's page in Google Play and tap the button there once. Their clips stay. After that, Google Play updates the app.
- Google Play only offers an update if its version code is higher than the installed one. Raise the number with every release, and never let GitHub's newest version have a higher one than Google Play's.
- Leave Automatic protection off in Play Console. It makes copies from outside Google Play ask people to get the app there.

## Google's pages used

Play Console Help, `https://support.google.com/googleplay/android-developer/answer/` followed by:

- Signing and releases: 9842756, 9859348, 9859152, 10183279, 11926878
- App content: 9898842, 9859455, 10787469, 10144311, 13392821, 13315670, 9867159, 9859655, 9898843, 13849271, 14738291, 6048248, 16558241
- Account, testing and registration: 10788890, 10841920, 13634885, 14151465, 16260648, 16761053, 16984799, 17594752
- Store page: 9866151, 9859673

Android Developers, `https://developer.android.com/` followed by:

- `studio/publish`, `studio/publish/preparing`, `studio/publish/app-signing`, `google/play/app-updates`
- `guide/practices/page-sizes`, `tools/apksigner`, `tools/zipalign`
- `develop/background-work/services/fgs/service-types`, `develop/background-work/services/fgs/timeout`
- `developer-verification/guides`, and below it `faq`, `google-play-console` and `open-source-app-registration`

Installing and warnings:

- `https://support.google.com/android/answer/9457058`
- `https://support.google.com/pixelphone/answer/7391672`
- `https://support.google.com/googleplay/answer/2812853`
- `https://support.google.com/android-developer-console/answer/16641489`
- `https://developers.google.com/android/play-protect/warning-dev-guidance`
- `https://developers.google.com/android/play-protect/client-protections`

One page isn't from Google, because Samsung phones have a block of their own: `https://www.samsung.com/us/support/answer/ANS10003636/`
