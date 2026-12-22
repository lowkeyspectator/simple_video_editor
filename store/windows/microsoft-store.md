# The Windows app in the Microsoft Store

The package is made on the branch `windows-store`: `windows/Store/` has its manifest, pictures and `pack.ps1`, and `windows/Tests/Windows/store.ps1` tests it. The workflow `windows-store.yml` runs both, and only for that branch. Microsoft signs the package, so it needs no certificate.

## Tested on 22 December 2026

[This run](https://github.com/lowkeyspectator/simple_video_editor/actions/runs/51005892034) (commit `8c9855e`) used virtual machines with Windows Server 2025 (x64) and Windows 11 (Arm). The package installs, starts from the Start menu, shows its licences, opens a video, plays it, adds a clip, exports it and can be removed. Its settings go away with it, and the highlights in Videos stay.

Microsoft's certification kit passes it on x64. The Arm machine doesn't have the kit. Two optional tests fail, which don't count for the Store: the app leaves out WebView2, which Microsoft's own files mention, and it can start other programs.

Not tried: Windows 10, Windows 11 on x64, S mode, sharing, an update from one version to the next, and the icons on a real screen.

## Before it can go out

- **"Open with" while the app is open** does nothing. A package hands over files (`IFileActivatedEventArgs`), and the handler in `windows/App/App.xaml.cs` only accepts `ILaunchActivatedEventArgs`. `store.ps1` prints this as a note. Once the note says True, make it a check.
- **A Store copy and a downloaded copy can run at the same time**, and both write the same highlights list. `FindOrRegisterForKey` in `windows/App/Program.cs` only sees copies that were started from the same place.
- **The settings folder** is another one in the Store version: `%LOCALAPPDATA%\Packages\<package>\LocalCache\Local\simple_video_editor\`. `windows/README.md` has to say so.

## Steps in Partner Center

1. Open an account, which is free. An Individual account can't become a Company account later.
2. Click New product, then MSIX or PWA app, and reserve the name. Microsoft gives it up after three months without a release. The name goes into both `DisplayName`s of the manifest.
3. Product management, Product identity shows three values. Put them into the repository's secrets `STORE_NAME` (Package/Identity/Name), `STORE_PUBLISHER` (Package/Identity/Publisher) and `STORE_PUBLISHER_NAME` (Package/Properties/PublisherDisplayName). From then on, they are inside the package that each run offers for download, and anyone who is signed in to GitHub can read them there. Ask the owner first.
4. Upload the `.msixbundle`. Explain `runFullTrust` under Submission options: the app is a normal desktop app that reads the videos people choose and saves the exported ones.
5. Add the link to the privacy policy, the age rating and at least one screenshot of 1366 × 768 or more. If some videos need one of Microsoft's codec extensions, the description has to begin with that (store policy 10.2.4).

Each upload needs a higher version in `windows/Directory.Build.props`. The manifest's Application Id must never change once the app is out.

Microsoft's pages: [accounts](https://learn.microsoft.com/en-us/windows/apps/publish/partner-center/open-a-developer-account), [names](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/msix/reserve-your-apps-name), [product identity](https://learn.microsoft.com/en-us/windows/apps/publish/view-app-identity-details), [store policies](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies).
