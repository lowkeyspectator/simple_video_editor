# The App Store pictures

How the pictures of version 2.1 were made on 22 December 2026. The finished ones are on the branch `store-files`. Apple takes 1206 × 2622 pixels for an iPhone and 2752 × 2064 for an iPad on its side, as RGB without transparency.

## Setting up a simulator

1. Make the sample videos: `footage/make.sh FOLDER` for an iPhone. On an iPad's screen they look soft, so use `footage/make.sh FOLDER ipad` there.
2. Install the release build and open it once. Close it.
3. `python3 ios-clips.py "$(xcrun simctl get_app_container DEVICE io.github.lowkeyspectator.simplevideoeditor data)" FOLDER` puts the videos and six clips into the app. Add `slow` for one clip in slow motion and `crossfade` for fades.
4. Dark, with a neutral clock and battery. After a restart of the simulator, check them again:

       xcrun simctl ui DEVICE appearance dark
       xcrun simctl status_bar DEVICE override --time "9:41" --dataNetwork wifi --wifiMode active --wifiBars 3 --cellularMode active --cellularBars 4 --batteryState discharging --batteryLevel 100

5. Take a picture, and save it without transparency. An iPad on its side gives an upright picture, so turn it:

       xcrun simctl io DEVICE screenshot --type=png raw.png
       python3 -c "from PIL import Image; i = Image.open('raw.png').convert('RGB'); (i if i.width > 2000 or i.height == 2622 else i.rotate(90, expand=True)).save('picture.png', optimize=True)"

The song in the clip list is our own: `footage/tune.py` makes it.

## The five pictures

| | iPhone | iPad, on its side |
|---|---|---|
| 1 Library | "Balloon festival" on top | the same, scrolled up a little, so that the dates in the second row are whole |
| 2 Watching | Sunday match, paused at 4:12 when the ball is in the net, after "Find moments" | the same |
| 3 Trimming | Harbor lights, with the sound wave | Fireworks over the bay at 1:22 |
| 4 Clip list | music, Crossfade, clip 2 at half speed | over the library, Crossfade, all at normal speed: "16.0 s · 0.5×" wraps there |
| 5 Export | no music and no fades, so that "Original" is offered; 1080p chosen | the same, over the sunset at 0:28 |

## Good to know

- After `simctl launch`, a grey bar can stay at the bottom of the iPad's screen. Turn the iPad upright and back, and it's gone.
- To pause without the buttons fading away, tap the picture, wait 0.7 seconds, then tap pause.
- The small grey arc at the lower right of the iPad belongs to iPadOS.
- "Play all" stays black in the simulator with fades, or with upright and wide clips together (error -11800, -19230). Apple's own video composition fails there in the same way: [`checks/CompTest.swift`](checks/CompTest.swift) shows it without any of our code. On a Mac, the same engine plays them.
- Exports to 1080p are slow in the simulator, because it compresses without the chip's help.
