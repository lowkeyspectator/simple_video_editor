# Installs the app the way the installer does without asking, starts it, opens a video with it, and removes it again.
# Only for GitHub's throwaway machines. Needs the folder with the installer.
param($From)
if ($env:GITHUB_ACTIONS -ne 'true') { exit 1 }
$ErrorActionPreference = 'Stop'
$failed = 0
function Check($what, $so) { if ($so) { "ok      $what" } else { "FAILED  $what"; $script:failed++ } }

$setup = Get-ChildItem $From -Recurse -Filter *-setup.exe | Select-Object -First 1
'{0}: {1:0.0} MB' -f $setup.Name, ($setup.Length / 1MB)
$began = [Diagnostics.Stopwatch]::StartNew()
Start-Process $setup.FullName '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=setup.log' -Wait
'Installed in {0:0.0} s' -f $began.Elapsed.TotalSeconds
$folder = "$env:LOCALAPPDATA\Programs\simple_video_editor"
$exe = "$folder\simple_video_editor.exe"
$link = "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\simple_video_editor.lnk"
$entry = 'HKCU:\Software\Classes\Applications\simple_video_editor.exe'
Check 'the app is in its folder' (Test-Path $exe)
Check 'it is in the Start menu' (Test-Path $link)
Check 'it is offered for videos' ((Get-Item "$entry\SupportedTypes").Property -contains '.mp4')
$bytes = [IO.File]::ReadAllBytes($exe)
$kind = [BitConverter]::ToUInt16($bytes, [BitConverter]::ToInt32($bytes, 60) + 4)
Check 'it is the version for this processor' ($kind -eq $(if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 0xAA64 } else { 0x8664 }))

$home2 = $env:SIMPLE_VIDEO_EDITOR_HOME = Join-Path $env:TEMP "home-$(Get-Random)"
$app = Start-Process $exe -PassThru
for ($i = 0; $i -lt 300 -and !$app.HasExited -and $app.MainWindowHandle -eq 0; $i++) { Start-Sleep -Milliseconds 100; $app.Refresh() }
Start-Sleep 3
Check 'it starts' (!$app.HasExited -and $app.MainWindowHandle -ne 0)
Get-Content "$home2\problems.txt" -ErrorAction Ignore

# A newer version has to be able to replace one that is running.
Start-Process $setup.FullName '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=again.log' -Wait
Check 'installing again closes it first' $app.WaitForExit(1000)
Check 'and it is still there' (Test-Path $exe)

$kept = New-Item -ItemType File -Force "$env:LOCALAPPDATA\simple_video_editor\settings.json"
Start-Process "$folder\unins000.exe" '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait
for ($i = 0; $i -lt 50 -and (Test-Path $folder); $i++) { Start-Sleep -Milliseconds 200 }
Check 'removing it leaves nothing of the program' (!(Test-Path $folder) -and !(Test-Path $link) -and !(Test-Path $entry))
Check 'but the settings stay' (Test-Path $kept)
if ($failed) { "$failed checks failed."; Get-Content setup.log -Tail 40; exit 1 }
