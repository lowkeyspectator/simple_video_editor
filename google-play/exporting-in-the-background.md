# Exporting in the background

Why the Android app **Simple Video Highlights** uses `FOREGROUND_SERVICE_MEDIA_PROCESSING` (Android 15 and later) and `FOREGROUND_SERVICE_DATA_SYNC` (only on Android 10 to 14, which don't have the first one). Both do the same work: they make the film that the person has asked for. Everything happens on the phone, and nothing is transferred.

| 1. The person taps Export | 2. They use other apps meanwhile | 3. The film is ready |
|---|---|---|
| <img src="background/1-start.webp" width="270" alt="The person taps Export, looks at the choices, taps Export again and allows notifications. The app shows the progress."> | <img src="background/2-background.webp" width="270" alt="On the home screen, a notification shows the progress and has a Cancel button."> | <img src="background/3-ready.webp" width="270" alt="The notification says that the highlights are ready. A tap opens the finished film in the app."> |
| The app joins the clips they chose into one film. The work only starts after this tap. | A notification shows the progress and has a Cancel button. This part is shown faster: it took about 100 seconds. | The work stops as soon as the film is saved, or when the export is cancelled or fails. A tap on the notification shows the film, ready to watch or share. |

- **If the work started later:** the person is waiting for the film they just asked for. If nothing happened right away, the Export button would seem broken.
- **If it were interrupted:** an unfinished film can't be used or continued. The person would have to start again and wait again.

The whole recording is also here [as a video](exporting-in-the-background.mp4), 2:19 minutes at normal speed. It shows version 1.1.1 on an emulator with Android 17.
