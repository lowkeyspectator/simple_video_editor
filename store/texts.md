# Store texts

What the store pages say. The App Store texts are those of version 2.1.3, which went to Apple's review on 22 December 2026. They say the same as [the privacy policy](https://github.com/lowkeyspectator/simple_video_editor/blob/main/PRIVACY.md).

## App Store, for iPhone and iPad

| Field | Text | Limit |
|---|---|---|
| Name | Simple Video Highlights | 30 characters |
| Subtitle | Keep only the best moments | 30 characters |
| Promotional text | Turn long videos into one highlights film. Tap when something good happens, trim it to the frame and export it in full quality. No account, no ads. | 170 characters |
| Keywords | editor,clips,trim,cut,join,merge,reel,moments,sports,slow motion,lossless,montage,combine,film | 100 bytes |
| Category | Photo & Video | one, and a second if you like |
| Support link | https://github.com/lowkeyspectator/simple_video_editor/blob/main/PRIVACY.md#contact | has to show a way to write to you |
| Privacy policy link | https://github.com/lowkeyspectator/simple_video_editor/blob/main/PRIVACY.md | |
| Price | Free, in all countries except mainland China | |
| Primary language | English (U.S.) | |
| Bundle ID | io.github.lowkeyspectator.simplevideoeditor | can't be changed |

### Description

```text
Pick the best moments out of long videos and join them into one highlights film.

ADD A MOMENT WITH ONE TAP
Watch your video. When something good has just happened, tap “Add last 8 seconds”. The video keeps playing and the moment is saved.

TRIM IT TO THE FRAME
Drag the yellow edges, move one frame at a time and zoom in for an exact cut.

FIND THE LOUD PARTS
Tap the waveform button to mark cheers, laughter and other loud moments on the timeline. Then jump from one to the next.

CHANGE SPEED AND SOUND
Slow a clip down, speed it up, make it quieter or mute it.

ADD MUSIC AND FADES
Put a song from Files under the whole film. It repeats if it’s too short and fades out at the end. Let one clip fade into the next, or fade through black.

EXPORT IT YOUR WAY
“Original” copies your clips as they were recorded, so they keep their full quality. Only the pictures right after a cut are compressed again. It’s there when your clips have the same shape, normal speed and volume, and no music or fades. Or choose 1080p, 720p or 480p (4K for 4K footage), 24 to 60 frames a second, and a wide, upright, square or 4:5 picture. Save the film to Photos or share it.

KEEP YOUR FOOTAGE SAFE
The app keeps its own copy of the footage in your highlights, so you can delete the long originals when you need the space.

PRIVATE
No account, no ads and no tracking. The app never goes online. Your videos stay on your device unless you share them or back them up.

Made for sport, family videos, concerts, gaming, talks and travel.
```

### Note for Apple's reviewer

```text
Simple Video Highlights picks the best moments out of long videos and joins them into one film. Everything happens on the device. There is no account, no purchase, no advertising, and the app makes no network connections.

SAMPLE VIDEO TO IMPORT
A 78-second video is attached to this submission (Sunday-match.mp4). On the test device you can also download it in Safari. It goes to Files > Downloads:
https://github.com/lowkeyspectator/simple_video_editor/raw/sample-video/Sunday-match.mp4
We made it ourselves. It shows no real people or places.

HOW TO TRY THE APP (about 2 minutes)
1. Tap + (Add videos), then Files, and choose Sunday-match.mp4. Videos from the photo library work too.
2. Tap "Watch video". When it has played for 8 seconds, tap "Add last 8 seconds". Do this again later in the video, so that you have two or three clips.
3. Tap the clip counter at the top right to see your clips. Tap a clip to trim it.
4. Tap "Export…", choose a quality and tap "Export". Then save the film to Photos or share it.

"Find moments" (the waveform button) marks loud parts. The crowd in the sample video cheers three times every 24 seconds.

The app is our own work. It is written in Swift and SwiftUI, uses only Apple's frameworks, contains no third-party code and isn't based on a template.
```

### Answers to Apple's questions

- **Data collection:** No, we do not collect data from this app.
- **Age rating:** no to every question, including the ones about social media, chat, shared location and dating. That gives the lowest rating.
- **Encryption:** the app doesn't encrypt anything.
- **Third-party content:** none.
- **Sign-in for the reviewer:** not needed.

### The next update, version 2.2.1

For build 14, commit b6c33fa, once 2.1.3 is in the App Store: Apple takes a new version only when the one before it is ["Ready for Distribution"](https://developer.apple.com/help/app-store-connect/update-your-app/create-a-new-version/), so 2.1.3 has to be released first. It holds everything that was planned for 2.1.4 and 2.2.0. "What's New in This Version" takes 4,000 characters:

```text
See what an export is doing: how much time is left, and how much memory and processor power it takes.
On iOS 26 or iPadOS 26 and later, an export can go on while you use other apps. The app tells you when you can leave it. If the system stops the export, it starts again when you come back.
More room when you hold your iPhone sideways: the clip list shows several clips at once, and the big picture reaches the edges.
Search results stay above the keyboard.
Small text is easier to read.
After you remove all your clips, the app soon frees the space their footage took.
```

**Description:** in "EXPORT IT YOUR WAY", the first sentence becomes: “Original” copies your clips as they were recorded, for the best quality. A new last sentence says: On iOS 26 or later, an export can go on while you use other apps.

"Original" makes a few pictures again at each cut, so the app says "Best quality" from this version on, and the store page should say the same:

- **Keywords:** `editor,clips,trim,cut,join,merge,reel,moments,sports,slow motion,music,fade,montage,combine,film`. "lossless" is gone.
- **Promotional text:** Turn long videos into one highlights film. Tap when something good happens, trim it to the frame and export it in the best quality. No account, no ads.
- **Picture 5** for the iPhone: replace the one at Apple with the new one on the branch `store-files`. There, "Original" says "Best quality", too. The iPad page has no picture of the export window.

Add this to the note for Apple's reviewer:

```text
NEW IN THIS VERSION
On iOS 26 and later, an export can go on in the background (BGContinuedProcessingTask). It only starts when you tap "Export", and iOS shows its progress. To try it, start an export and go to the Home Screen.
```

**Privacy policy:** this version deletes the last copies when it is opened twice in a row with an empty list. The policy says so for Mac, Android and Windows. Add iPhone and iPad when the update comes out.

## Google Play

These texts are for version 1.1.1, the first one on Google Play. They were compared with the code of 1.1, commit 1c93218, on 22 December 2026. What changed in 1.1.1 (commit aec8a43) doesn't touch them.

| Field | Text | Limit |
|---|---|---|
| Name | Simple Video Highlights | 30 characters |
| Short description | Pick moments from long videos and join them into one film. | 80 characters |
| Category | Video Players & Editors | one |
| What's new | Music under the whole film, crossfades, fades through black, and a button that adds 3 to 60 seconds. | 500 characters |

### Full description

Up to 4,000 characters. It follows the App Store description, but only says what the Android app can do. Google doesn't want words such as "best", which sound like a ranking, in a name, and warns of capitals there. To be safe, this text has neither.

```text
Pick moments out of long videos and join them into one highlights film.

Add a moment with one tap
Watch your video. When something good has just happened, tap “Add last 8 seconds”. The video keeps playing and the moment is saved. You can set the button to other lengths, from 3 to 60 seconds.

Trim it to the frame
Drag the yellow edges, move one frame at a time and zoom in for an exact cut.

Find the loud parts
Tap “Loud moments” to mark cheers, laughter and other loud moments on the timeline. Then jump from one to the next.

Change speed and sound
Slow a clip down, speed it up, make it quieter or mute it.

Add music and fades
Put a song under the whole film. It repeats if it’s too short and fades out at the end. Let one clip fade into the next, or fade through black.

Export it your way
“Original” copies your clips as they were recorded, so they keep their full quality. Only the few pictures next to each cut are compressed again. It’s there when your clips were recorded in the same way, have normal speed and volume, and there’s no music or fade. Or choose 1080p, 720p or 480p (1440p and 4K if your footage is that sharp and your phone can make it), up to 60 frames a second, and a wide, upright, square or 4:5 picture. You can use other apps meanwhile. The film is saved in your gallery, and you can share it right from the app.

Keep your footage safe
The app keeps its own copy of the footage in your highlights, so you can delete the long originals when you need the space. While a copy is still being saved, the app tells you to keep the original.

Private
No account, no ads and no tracking. The app never goes online. Your videos stay on your phone unless you share them or move them to a new one.

Made for sport, family videos, concerts, gaming, talks and travel. For phones and tablets with Android 10 or later.
```

### Note for testers

This comes with the test version, up to 500 characters:

```text
Thank you for testing! Please try it with your own videos:
• Add a long video and tap “Add last 8 seconds” when something good has just happened.
• Trim the clips, put them in order, and try music or a fade.
• Export the film and share it.
Does something not work, or isn’t it clear? Write to devaraventures@gmail.com.
```

### Invitation for testers

To send to people you know. The link to join comes later, after Google's first review.

```text
Would you help me test an app? It’s called Simple Video Highlights and picks the best moments out of long videos and joins them into one film. Google wants at least 12 people to test it for two weeks before it can go public.

You need a phone or tablet with Android 10 or later and a Google account. The app is free and has no ads, and your videos stay on your phone.

1. Send me the email address you use in the Play Store.
2. I’ll send you a link as soon as Google has checked the app. Open it, agree to be a tester and install the app from Google Play.
3. Please stay in the test for at least 14 days without leaving it. Use the app now and then with your own videos.
4. Tell me what works, what doesn’t and what’s missing: devaraventures@gmail.com

Thank you!
```

The answers to Google's questions are in [`android/play-answers.md`](android/play-answers.md).

## Microsoft Store

The name is the same, and so is the description, adjusted to the Windows app. The steps are in [`windows/microsoft-store.md`](windows/microsoft-store.md). There is no entry yet: the Windows app is offered on GitHub only for now.
