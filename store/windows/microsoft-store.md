# The Windows app in the Microsoft Store

The package is made on the branch `windows-store`: `windows/Store/` has its manifest, pictures and `pack.ps1`, and `windows/Tests/Windows/store.ps1` tests it. The workflow `windows-store.yml` runs both, and only for that branch. Microsoft signs the package, so it needs no certificate.

## Tested on 22 December 2026

[This run](https://github.com/lowkeyspectator/simple_video_editor/actions/runs/51057657509) (commit `92d7f26`, with version 1.0 of the app and the start of 1.1, whose new parts are still switched off) used virtual machines with Windows Server 2025 (x64) and Windows 11 (Arm). The package installs, starts from the Start menu, shows its licences, opens a video whether it's closed or already open, plays it, adds a clip, exports it and can be removed. Its settings go away with it, and the highlights in Videos stay.

A Store copy and a downloaded copy use the same highlights list. So only one of them stays open: the one that was started second ends and brings the other to the front.

Microsoft's certification kit passes it on x64. The Arm machine doesn't have the kit. Two optional tests fail, which don't count for the Store: the app leaves out WebView2, which Microsoft's own files mention, and it can start other programs.

Not tried: Windows 10, Windows 11 on x64, S mode, sharing, an update from one version to the next, and the icons on a real screen.

## Before it can go out

- `windows-store` was merged into `native-windows` on 22 December 2026 (`82ea109`). The Store version keeps its settings in `%LOCALAPPDATA%\Packages\<package>\LocalCache\Local\simple_video_editor\`.
- The package is called "Simple Video Highlights", like the app in the other stores. From version 1.1 on, the window of the Store version shows that name too. When 1.1 comes into `windows-store`, the two window titles in `windows/Tests/Windows/store.ps1` (lines 102 and 108) have to change from "Final*simple_video_editor" to "Final*Simple Video Highlights".
- For each new version, merge it into `windows-store` and let the run pass again.

## Pictures

The branch `windows-store-pictures` takes the five store pictures (2432 × 1368) on GitHub's Windows machines in about two minutes; start with `windows/Pictures/README.md` there. It stays a branch of its own because its films take 57 MB. [This run](https://github.com/lowkeyspectator/simple_video_editor/actions/runs/51072407677) made those of version 1.0. They show the old name at the top of the window, so take them again with the version that goes into the Store: change the release and its checksum in the workflow and push.

## Steps in Partner Center

1. Open an account, which is free. An Individual account can't become a Company account later.
2. Click New product, then MSIX or PWA app, and reserve the name. Microsoft gives it up after three months without a release. It has to be the same as both `DisplayName`s of the manifest: Simple Video Highlights.
3. Product management, Product identity shows three values. Put them into the repository's secrets `STORE_NAME` (Package/Identity/Name), `STORE_PUBLISHER` (Package/Identity/Publisher) and `STORE_PUBLISHER_NAME` (Package/Properties/PublisherDisplayName). From then on, they are inside the package that each run offers for download, and anyone who is signed in to GitHub can read them there. Ask the owner first.
4. Upload the `.msixbundle`. Explain `runFullTrust` under Submission options: the app is a normal desktop app that reads the videos people choose and saves the exported ones.
5. Add the link to the privacy policy, the age rating and at least one screenshot of 1366 × 768 or more. If some videos need one of Microsoft's codec extensions, the description has to begin with that (store policy 10.2.4).

Each upload needs a higher version in `windows/Directory.Build.props`. The manifest's Application Id must never change once the app is out.

Microsoft's pages: [accounts](https://learn.microsoft.com/en-us/windows/apps/publish/partner-center/open-a-developer-account), [names](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/reserve-your-apps-name), [product identity](https://learn.microsoft.com/en-us/windows/apps/publish/view-app-identity-details), [store policies](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies).
