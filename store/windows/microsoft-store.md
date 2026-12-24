# The Windows app in the Microsoft Store

**Not planned for now.** Decided on 24 December 2026: the Windows app is only offered on GitHub. There is no account and no entry. This page keeps what is known, in case that changes. If so: Microsoft wants a company account for a publisher name that sounds like a business ([policy 10.14](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)), and an individual account can't be changed into one later.

The package is made on the branch `windows-store`: `windows/Store/` has its manifest, pictures and `pack.ps1`, and `windows/Tests/Windows/store.ps1` tests it. The workflow `windows-store.yml` runs both, and only for that branch. Microsoft signs the package, so it needs no certificate.

## Tested on 22 December 2026

[This run](https://github.com/lowkeyspectator/simple_video_editor/actions/runs/51086210287) (commit `ae4dc66`: version 1.1, as released, and two changed lines in the test) used virtual machines with Windows Server 2025 (x64) and Windows 11 (Arm). The package installs, starts from the Start menu, shows its licences, opens a video whether it's closed or already open, plays it, adds a clip, exports it and can be removed. Its settings go away with it, and the highlights in Videos stay.

A Store copy and a downloaded copy use the same highlights list. So only one of them stays open: the one that was started second ends and brings the other to the front.

Microsoft's certification kit passes it on x64. The Arm machine doesn't have the kit. Two optional tests fail, which don't count for the Store: the app leaves out WebView2, which Microsoft's own files mention, and it can start other programs.

Not tried: Windows 10, Windows 11 on x64, S mode, sharing, an update from one version to the next, and the icons on a real screen.

## Before it can go out

- The Store version keeps its settings in `%LOCALAPPDATA%\Packages\<package>\LocalCache\Local\simple_video_editor\`.
- The package is called "Simple Video Highlights", like the app in the other stores, and since version 1.1 its window shows that name too. The download from GitHub still calls itself simple_video_editor.
- For each new version, merge it into `windows-store` and let the run pass again. The branch still has the old icon. The new one is in `native-windows` since 6166d93; draw the tile for the store page again, too: `../art/make.sh microsoft-tile`.

## Pictures

The branch `windows-store-pictures` takes the five store pictures (2432 × 1368) on one of GitHub's Windows machines in about five minutes; start with `windows/Pictures/README.md` there. It stays a branch of its own because its films take 57 MB. The machine makes the Store package from the released zips and installs it, because only that one shows the app's name from the Store. [This run](https://github.com/lowkeyspectator/simple_video_editor/actions/runs/51089726863) made those of version 1.1. GitHub keeps them for 90 days. For a new version, change the release and its two checksums in the workflow and push.

## Steps in Partner Center

1. Open an account, which is free. An Individual account can't become a Company account later.
2. Click New product, then MSIX or PWA app, and reserve the name. Microsoft gives it up after three months without a release. It has to be the same as both `DisplayName`s of the manifest: Simple Video Highlights.
3. Product management, Product identity shows three values. Put them into the repository's secrets `STORE_NAME` (Package/Identity/Name), `STORE_PUBLISHER` (Package/Identity/Publisher) and `STORE_PUBLISHER_NAME` (Package/Properties/PublisherDisplayName). From then on, they are inside the package that each run offers for download, and anyone who is signed in to GitHub can read them there. Ask the owner first.
4. Upload the `.msixbundle`. Explain `runFullTrust` under Submission options: the app is a normal desktop app that reads the videos people choose and saves the exported ones.
5. Add the link to the privacy policy, the age rating and at least one screenshot of 1366 × 768 or more. If some videos need one of Microsoft's codec extensions, the description has to begin with that (store policy 10.2.4).

Each upload needs a higher version in `windows/Directory.Build.props`. The manifest's Application Id must never change once the app is out.

Microsoft's pages: [accounts](https://learn.microsoft.com/en-us/windows/apps/publish/partner-center/open-a-developer-account), [names](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/reserve-your-apps-name), [product identity](https://learn.microsoft.com/en-us/windows/apps/publish/view-app-identity-details), [store policies](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies).
