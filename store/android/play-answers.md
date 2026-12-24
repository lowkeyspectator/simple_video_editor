# Google Play answers for the Android app, versions 1.1.1 and 1.2

Version 1.1.1 is the first one for Google Play. The answers were compared with the code of 1.1, commit 1c93218, and with Google's own pages, listed at the end, on 22 December 2026. Since then, 1.1.1 (commit aec8a43) has only changed when the copies of removed clips are deleted and what the export window says about "Original", so the answers fit it, too. `check-apk.sh` shows the permissions that most of these answers rest on. They are the same in 1.0.2, 1.1.1 and 1.2. Version 1.2 (commit c9304e2) has the same manifest as 1.1.1 and still never goes online, so every answer fits it as well. Run it again for a later version.

## Where it stands

Since 22 December 2026, the app is in Play Console as a free app with our own signing key and its final application id, `io.github.lowkeyspectator.simplevideoeditor`. Google knows that id now, so it can't be changed or reused. On 24 December 2026, the store page, the forms and the closed test passed Google's first review. It took about two hours, and a later change of the testers less than one. Only the testers can see the app:

- **Store page:** the texts from [`../texts.md`](../texts.md), the category and the contact address, the icon, the banner without words, five phone pictures and four tablet pictures. The tablet pictures fill both places, for 7 and for 10 inches. The pictures carry no AI label (see point 2 below). The new icon (`../art/make.sh google-icon` draws it) was sent to Google together with 1.2. Until that review is through, the page shows the old one, like 1.1.1 itself. The banners don't show an icon. The fifth phone picture and the fourth tablet picture show the export window of 1.1.1: make them again before the app goes public.
- **Closed test "Alpha":** the `.aab` file of 1.1.1 (code 5), every country except China, as in the App Store, the note for testers from `../texts.md`, and the contact address for their feedback. Since 24 December, 6 people are on the list of testers. Version 1.2 (code 6) was sent to Google on 24 December at 1:46 PM, for all testers at once. The next file needs code 7 or higher. Google's warning about missing debug symbols is about a small library of Android's own (`libandroidx.graphics.path.so`) and doesn't stop anything.
- **Forms:** all of them. The content rating came out as suitable for all ages (among others Everyone in the USA, PEGI 3 and USK 0).
- **Link to join the test:** https://play.google.com/apps/testing/io.github.lowkeyspectator.simplevideoeditor. It only works for people on the list.

Google offered to translate the page automatically and to shrink the app further. Both are off.

## What only the developer can do

1. **Fill in the content rating.** Done on 24 December 2026. It has to be filled in again when the app changes in a way that changes an answer. It starts with the terms of the rating organization, IARC. They don't allow robots or other automatic programs in its rating tool, so this form isn't for a script, nor for an assistant that controls the browser. It takes a few minutes: the contact address, the category All Other App Types, and No to every question (see below). By the terms, the answers have to be true and complete, and have to be given again when an update changes them. The questions only appear after agreeing to the terms. We know them from guides by other app makers, so the form may differ a little.
2. **Decide about the label for AI pictures.** Decided on 23 December 2026: no label. The last step of the store page asks whether to label pictures as created or edited using AI, and asks again when the pictures change. A label is public. Google leaves the choice to the developer and refers to the law. The EU's AI Act (Article 50) asks for one on pictures that look like real people, places or events and could be mistaken for authentic ones. Ours are real screenshots and plain drawings that nobody would take for photos, so no label is needed by that rule. The question came again with the new icon on 24 December, and the answer stayed the same, because it is a plain drawing, too. To be open about it: the icon, the banner and the sample videos in the screenshots come from programs that an AI assistant wrote ([`../art/`](../art/)), not from an image generator. Some people read Google's question as meaning any help from AI.
3. **Find the testers.** A personal account opened after 13 November 2023 needs a closed test with at least 12 people who stay in it for 14 days in a row. Someone who leaves and comes back starts again, so a few more are safer. They need a Google account and a phone or tablet with Android 10 or later. Play Console takes a list of up to 2,000 email addresses, which works for all apps of the account, or a Google Group. 6 people are on the list since 24 December 2026, and looking for more is put off for now. Invitations are in `../texts.md`. Don't use the internal test for these people: whoever is in it can't join the closed one before leaving it.
4. **Agree to sending it to Google.** Agreed on 23 December 2026, and sent on 24 December. The button in Publishing overview sends the store page, the forms and the test version together. Google says that a review can take seven days, or longer in exceptional cases. The first one took about two hours.
5. **Apply for production after the 14 days.** Google asks how easy it was to find testers, whether they used every feature and behaved like real users, what they said and how it was collected, who the app is for, what it does for them, how many installs you expect in the first year, what you changed because of the test, and how you know that it's ready. So keep the testers' mails, and write down what changed because of them. The answer usually takes up to seven days. Too few testers, or testers who hardly use the app, can mean more testing.
6. **Declare whether you're a trader** under the laws of the European Economic Area and the United Kingdom, by 1 February 2027. This counts for all your apps together, wherever they are offered. Without it, Google removes them. Google doesn't decide this for you. It says that a personal hobby is unlikely to make you a trader. From 1 March 2027, it shows everyone the contact details of traders. For someone with a personal account, these include an address and a phone number.
7. **Keep a backup of the lasting key**, which exists since 21 December 2026. Without it, nobody can ever update the GitHub version. Keep two copies in different places, and the password apart from them.

**What everyone can see** with a personal account: the developer name, the legal name, the country and the developer email address. This is how Google showed another app of a personal account on 22 December 2026. The street address is only added for accounts that earn money on Google Play, and address and phone number for traders.

An organization account isn't part of this plan any more. It would need a website, a D-U-N-S number and a public address and phone number, and can't be turned back.

**The GitHub version** has to be registered with Google, too. Google has announced this for all countries from 2027 on. Otherwise people would have to allow it in a separate setup that includes a one-day wait. Creating the app in Play Console did this: under Manage account > Android developer verification, our application id is registered and the fingerprint of our key is verified. It also lists three keys that aren't ours.

## App content forms

| Form | Answer | Why |
|---|---|---|
| Privacy policy | `https://github.com/lowkeyspectator/simple_video_editor/blob/main/PRIVACY.md` | It has to be a public web page, not a PDF. |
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

**Content rating.** These are the questions for All Other App Types, from two public guides (see the sources), compared with the code of 1.1.1 on 23 December 2026. Every answer is No:
- Ratings-relevant content (sex, violence, language) in the download: the app contains no videos, pictures of scenes or music, only drawn icons and its texts.
- User content sharing, which means people meeting or exchanging things inside the app: there are no other people in it. A finished video goes to Android's own Share menu.
- Online content, which means things that aren't part of the download, such as films, songs or products: the app has no internet permission and no web view. It opens the person's own files. The link to the privacy policy opens in the browser.
- Promoting or selling things with an age limit, such as cigarettes, alcohol, firearms or gambling.
- Showing the person's precise location to others: it has no location permission.
- Buying digital goods, or rewards: it has no shop.
- Being a web browser or search engine.
- Being mainly a news or educational product.

**Target age.** This is your decision. Nothing in the app is made for children, and choosing a younger group can bring in Google's rules for family apps. Leave Restrict Minor Access off, because the app isn't unsuitable for younger people. Don't use pictures of children or childlike drawings on the store page. Google can reject an app whose store page seems made for children when the form says otherwise.

## Foreground services

This form asks about each kind of background work. The app has one service, `ExportService`. Android 15 and later call its work media processing. Older versions don't know that type, so there it runs as data sync, which the manifest allows only up to Android 14.

| | Media processing | Data sync |
|---|---|---|
| Permission | `FOREGROUND_SERVICE_MEDIA_PROCESSING` | `FOREGROUND_SERVICE_DATA_SYNC` |
| Use case to choose | Media transcoding | Local processing: Media transcoding |

For both, the form only asked for a link to a video, which is [`google-play/exporting-in-the-background.md`](https://github.com/lowkeyspectator/simple_video_editor/blob/store-files/google-play/exporting-in-the-background.md) on the branch `store-files`. GitHub offers a video file only as a download, so that page shows the three parts of the recording as moving pictures and links to the whole one. If Google asks for more, these are the texts:

- **What it does:** "When the person taps Export, the app joins the clips they chose into one video, with the music and fades they added. This can take several minutes. A notification shows the progress and has a Cancel button. The service only starts after that tap, and stops as soon as the video is saved or the export is cancelled or fails."
- **If it starts later:** "The person is waiting for the video they just asked for. If nothing happens right away, the Export button seems broken."
- **If it's interrupted:** "An unfinished video can't be used or continued. The app starts the export again by itself, but from the beginning, so the person waits much longer." (From 1.2 on. In 1.1.1, the person has to start it again.)
- **Add for data sync:** "Used only on Android 10 to 14, which don't have the media processing type. Everything happens on the phone. Nothing is transferred."

**Video:** open a video, add clips of a minute or more altogether, tap Export, choose 1080p, start and allow notifications when the app asks. It only asks once an export has run for 1.5 seconds, and a short one can be over before that. Go to the home screen, open the notifications, show the progress and the Cancel button, wait until it's done and tap the notification, which shows the finished video. Google wants to see the person start the work themselves. The recording of 1.1.1 shows all of this in 2:19 minutes, with a film of 48 seconds.

This matches Google's conditions in the code (`Exports.kt`): it's a main feature, it starts with a tap, it's visible, it can be stopped, and it ends when the work is done. Since Android 15, an app gets six hours of this a day. When they run out, the app cancels the export and deletes the unfinished file.

## Our own signing key

Android only installs an update that has the same application id, the same key and at least the same version code. For new apps, Google Play makes new keys of its own. People with the GitHub version would then have to uninstall it, which deletes their clips. So Google Play has to use our key, and since 22 December 2026 it does:

1. **The key exists** since 21 December 2026. It's an RSA key with 4096 bits, valid until 2056. Google Play takes RSA keys with 2048 bits or more that are valid past 22 October 2033, and recommends at least 25 years. The file has one password, so `RELEASE_KEYSTORE_PASSWORD` and `RELEASE_KEY_PASSWORD` are the same.
2. **Sign the GitHub version with it.** `release-android.sh` does this, and signs the `.aab` for Google Play with the same key.
3. **Google has an encrypted copy.** In Play Console, this is under Protected with Play > Play Store distribution > Go to Play app signing > Change key. The page offers a small program (PEPK) and the exact command. We read its source code, tried it with a throwaway key and ran it without network access, so nothing but the encrypted file could leave the Mac. That file was deleted after the upload.
4. **The fingerprints match.** Play Console shows the same SHA-256 fingerprint for the app signing key as `check-apk.sh` does for the GitHub version.

The key is fixed once a version reaches open testing or production. If you ever lose it, Google Play can go on with its copy, but the GitHub version can't be updated any more.

## Trying the exact file before it goes out

Google Play doesn't hand out the `.aab` file. It makes packages for each phone from it, and those can be tried first. Google's program for this, bundletool, is already on a Mac that has built the app: it's in Gradle's cache, together with the parts that it needs.

1. `build-apks --bundle=FILE.aab --output=phone.apks --aapt2=… --device-spec=phone.json` makes the packages. The small file describes the phone: `{"supportedAbis":["arm64-v8a"],"supportedLocales":["en-US"],"screenDensity":420,"sdkVersion":37}`.
2. Unpack `phone.apks` and sign every package with our key, as Google does.
3. Install the version from GitHub on an emulator, add clips, and then install the packages over it with `adb install-multiple -r`.

For 1.1.1, this was done on 22 December 2026 on emulators with Android 10 and 17. The clips stayed on both. On Android 17, exports in the best quality, in 1080p and in 720p square played to the end, and on Android 10 one in the best quality. The program code is the same as in the APK on GitHub. What this can't show is Google's own protection, which it adds later, and a real phone.

## Moving from GitHub to Google Play

- With the same key, people open the app's page in Google Play and tap the button there once. Their clips stay. After that, Google Play updates the app.
- Google Play only offers an update if its version code is higher than the installed one. Raise the number with every release, and never let GitHub's newest version have a higher one than Google Play's.
- Automatic protection is on, as Google suggests. It adds a check to the copies that Google Play hands out: if someone passes such a copy on, it asks that person to get the app from Google Play. It doesn't touch the APK on GitHub. The check works offline, but it can ask for a connection if the Play Store app was offline for a long time. It can be turned off for each release.

## Google's pages used

Play Console Help, `https://support.google.com/googleplay/android-developer/answer/` followed by:

- Signing and releases: 9842756, 9859348, 9859152, 9859751, 10183279, 11926878
- App content: 9898842, 9859455, 10787469, 10144311, 13392821, 13315670, 9867159, 9859655, 9898843, 13849271, 14738291, 6048248, 16558241
- Account, testing and registration: 9845334, 10788890, 10840893, 10841920, 13628312, 13634081, 13634885, 14151465, 16260648, 16761053, 16984799, 17594752
- Store page: 9866151, 9859673, 17262077 (pictures made with AI)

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

These pages aren't from Google:

- Samsung phones have a block of their own: `https://www.samsung.com/us/support/answer/ANS10003636/`
- Terms for the content rating: `https://web.iarcservices.com/terms`
- Questions of the content rating: `https://develop.kde.org/docs/packaging/android/googleplay/adding-to-google-play/` (with pictures of each page) and `https://docs.nandbox.com/nandbox-app-builder/publish-on-google-play-console/configure-android-app-content`
- Label for AI pictures in the EU: `https://ai-act-service-desk.ec.europa.eu/en/ai-act/article-50` and `https://digital-strategy.ec.europa.eu/en/faqs/transparency-obligations-under-article-50-ai-act`. A broader reading of Google's question: `https://phiture.com/asostack/eu-ai-act-aso-strategy/`
