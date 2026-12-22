# Store material

What the App Store, Google Play and the Microsoft Store need besides the apps themselves. The store texts say the same as [the privacy policy](../PRIVACY.md) on the `main` branch: if an app starts to store or send something new, change the policy first.

- **`footage/`** makes the sample videos that the pictures show. Everything in them is drawn by `scenes.metal`, so no picture shows anything that belongs to someone else. `footage/make.sh FOLDER` makes all eight in about 3 minutes.
- **`art/`** makes the icon and banner for Google Play and the pictures for the Microsoft Store: `art/make.sh`.
- **`check-ios.sh APP`** checks a built iPhone app for what Apple's upload check rejects: the icon, the privacy file, missing explanations for permissions, private names left inside, and more.

## Screenshots

The app looks for new videos when it opens. On a simulator, copy the sample videos into the app's `Documents/Videos` and keep their file dates, because the app shows them. Set a neutral clock and battery first:

    xcrun simctl status_bar DEVICE override --time "9:41" --batteryState discharging --batteryLevel 100 --wifiBars 3 --cellularBars 4
    xcrun simctl io DEVICE screenshot --type=png picture.png

Apple takes 1206 × 2622 pixels for an iPhone and 2752 × 2064 for an iPad on its side, without transparency. For Google Play, use the landscapes and not the football match: Google can reject an app whose pictures look made for children.
