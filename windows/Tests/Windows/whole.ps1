# Uses the app from the zip like a person does, from choosing a video to the finished highlights, and checks every
# picture on the way. Needs the zips in .\zips, the test videos in .\videos and watch.exe, which watch.cmd builds.
$ErrorActionPreference = 'Stop'
$arch = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'arm64' } else { 'x64' }
$new = Join-Path $env:TEMP "simple_video_editor-$(Get-Random)"
Expand-Archive (Get-Item "zips\*-$arch.zip") $new
dotnet build windows/Tests/Whole -c Release --nologo -v quiet -clp:'NoSummary;ErrorsOnly'
if ($LASTEXITCODE) { exit 1 }
$whole = Get-ChildItem windows\artifacts\bin\Whole -Recurse -Filter whole.exe | Select-Object -First 1
& $whole.FullName "$new\simple_video_editor\simple_video_editor.exe" videos watch.exe windows\artifacts\pictures @args
exit $LASTEXITCODE
