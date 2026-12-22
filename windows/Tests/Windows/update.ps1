# Updates the app the way it happens to people: installs the last release, adds clips with it, and installs the new version
# over that. Then the clips have to be there and play, although their videos are gone. Needs the folder with the new
# installer, the test videos in .\videos, watch.exe, which watch.cmd builds, and gh.
param($From)
$ErrorActionPreference = 'Stop'
$new = Get-ChildItem $From -Recurse -Filter *-setup.exe | Select-Object -First 1
$release = gh release list --limit 100 --json tagName,isDraft --jq '[.[] | select((.isDraft | not) and (.tagName | startswith("windows-v")))][0].tagName'
if (!$release) { throw 'There is no release to update from.' }
gh release download $release --pattern '*-windows-setup.exe' --dir last
$last = Get-ChildItem last -Filter *-setup.exe | Select-Object -First 1
$published = gh release view $release --json assets --jq '.assets[] | select(.name | endswith("-setup.exe")).digest'
foreach ($file in $last, $new) { '{0}  {1}' -f (Get-FileHash $file).Hash.ToLower(), $file.Name }
if ("sha256:$((Get-FileHash $last).Hash)" -ne $published) { throw "$($last.Name) is not the file that was published: $published" }

dotnet build windows/Tests/Whole -c Release --nologo -v quiet -clp:'NoSummary;ErrorsOnly'
if ($LASTEXITCODE) { exit 1 }
$whole = Get-ChildItem windows\artifacts\bin\Whole -Recurse -Filter whole.exe | Select-Object -First 1
$env:LAST_SETUP, $env:NEW_SETUP = $last.FullName, $new.FullName
& $whole.FullName "$env:LOCALAPPDATA\Programs\simple_video_editor\simple_video_editor.exe" videos watch.exe windows\artifacts\pictures update
exit $LASTEXITCODE
