# Uses the installer the way a person does, in three parts that build on each other. Each is a step of its own on GitHub,
# which shows where it stopped even if the whole machine hangs. Needs the folder with the installer.
param($From, [ValidateSet('install', 'use', 'remove')] $Part)
$ErrorActionPreference = 'Stop'
. $PSScriptRoot\desk.ps1
[Desk]::Limit(150)
$failed = 0
function Check($what, $so) { if ($so) { "ok      $what" } else { "FAILED  $what"; $script:failed++ } }

$setup = Get-ChildItem $From -Recurse -Filter *-setup.exe | Select-Object -First 1
'{0}: {1:0.0} MB' -f $setup.Name, ($setup.Length / 1MB)
$folder = "$env:LOCALAPPDATA\Programs\simple_video_editor"
$exe = "$folder\simple_video_editor.exe"
$link = "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\simple_video_editor.lnk"
$entry = 'HKCU:\Software\Classes\Applications\simple_video_editor.exe'
$listed = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{C16E2285-1FA9-40A3-B6F5-1A3636144B6C}_is1'
$own = "$env:LOCALAPPDATA\simple_video_editor"
$highlights = "$([Environment]::GetFolderPath('MyVideos'))\simple_video_editor"
function App { Get-Process simple_video_editor -ErrorAction Ignore | Where-Object MainWindowHandle -NE 0 }

function Open-Setup {
    Start-Process $setup.FullName
    $window = Wait-For { [Desk]::Windows() | Where-Object Kind -EQ TWizardForm } 40
    if (!$window) { Save-Picture 'no-window'; [Desk]::Windows(); throw 'The installer has no window.' }
    Start-Sleep 1
    [Desk]::Windows() | Where-Object Kind -EQ TWizardForm
}

if ($Part -eq 'install') {
    "usual=$([Desk]::Usual('.mp4'))" >> $env:GITHUB_ENV
    [Desk]::Dark($true)
    $window = Open-Setup
    Save-Picture 'setup-dark' $window
    Get-Process $window.Program | Stop-Process
    [Desk]::Dark($false)
    $window = Open-Setup
    Save-Picture 'setup' $window
    $began = [Diagnostics.Stopwatch]::StartNew()
    $clicks = Invoke-Click $window 'Install'
    Start-Sleep -Milliseconds 400
    Save-Picture 'setup-installs' $window
    Check 'one click on Install is enough, and the app opens' ((Wait-For { App } 90) -and $clicks -eq 1)
    '        after {0:0.0} s' -f $began.Elapsed.TotalSeconds
    Check 'the installer has closed itself' (Wait-For { !([Desk]::Windows() | Where-Object Kind -EQ TWizardForm) } 10)
    if ($failed) { Save-Picture 'failed'; [Desk]::Windows() | ForEach-Object { "        $_" } }
    Start-Sleep 3
    Save-Picture 'installed'
    $bytes = [IO.File]::ReadAllBytes($exe)
    $kind = [BitConverter]::ToUInt16($bytes, [BitConverter]::ToInt32($bytes, 60) + 4)
    Check 'it is the version for this processor' ($kind -eq $(if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 0xAA64 } else { 0x8664 }))
    Check 'its terms came with it' (Test-Path "$folder\Licenses.txt")
    Check 'it is in the Start menu' (Test-Path $link)
    $about = Get-ItemProperty $listed -ErrorAction Ignore
    Check "Windows lists it among the installed apps: $($about.DisplayName) $($about.DisplayVersion) by $($about.Publisher), $([Math]::Round($about.EstimatedSize / 1KB)) MB" $about
}

if ($Part -eq 'use') {
    $offered = [Desk]::Offered('.mp4')
    $offered | ForEach-Object { "        $_" }
    Check '"Open with" offers it for videos' ($offered -match [Regex]::Escape($exe))
    $command = (Get-Item "$entry\shell\open\command" -ErrorAction Ignore)?.GetValue('')
    Check 'and would start it with the video' ($command -eq "`"$exe`" `"%1`"")
    Check "what opens videos by itself is as before: $env:usual" ([Desk]::Usual('.mp4') -eq $env:usual)
    $sample = Get-Item 'windows\App\Tour\videos\Final*.mp4'
    $video = Join-Path ([Environment]::GetFolderPath('MyVideos')) $sample.Name
    Copy-Item -LiteralPath $sample.FullName $video
    $first = (App).Id
    Start-Process $exe "`"$video`""
    Check 'the open window shows that video' (Wait-For { (App).MainWindowTitle -like 'Final*simple_video_editor' } 15)
    Check 'without opening the app twice' (Wait-For { @(Get-Process simple_video_editor).Count -eq 1 -and (App).Id -eq $first } 5)
    "        its title: $((App).MainWindowTitle)"
    Start-Sleep 2
    Save-Picture 'open-with'

    "`nUpdating in the middle of playing"
    # Soon after the app started, because the program that runs all this for GitHub still looks into the app's files then.
    # Setup must leave it alone.
    $running = App
    $again = Start-Process $setup.FullName '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=again.log' -Wait -PassThru
    Check "installing again works (code $($again.ExitCode))" ($again.ExitCode -eq 0 -and (Test-Path $exe))
    Check 'and closes the running app first, the way its own X does' ($running.HasExited -and (Select-String -Quiet 'The app has closed' again.log))
    if ($failed) { Get-Content again.log -Tail 60 -ErrorAction Ignore }

    "`nUpdating while the app can't close yet"
    Start-Process $link
    $running = Wait-For { App } 30
    Start-Sleep 2
    [Desk]::NtSuspendProcess($running.Handle) | Out-Null
    Invoke-Click (Open-Setup) 'Install' -Once | Out-Null
    $question = Wait-For { [Desk]::Windows() | Where-Object { $_.Program -like '*-setup*' -and $_.Kind -ne 'TWizardForm' } | Select-Object -First 1 } 25
    Check 'the installer says that it is still open' $question
    $button = 'Try again', 'Retry' | Where-Object { $question -and (Find-Part $question $_) }
    if ($question) { Save-Picture 'still-open' $question } else { Save-Picture 'failed'; [Desk]::Windows() | ForEach-Object { "        $_" } }
    [Desk]::NtResumeProcess($running.Handle) | Out-Null
    if ($button) { Invoke-Click $question $button | Out-Null }
    Check 'and goes on once it has closed' (Wait-For { $running.HasExited -and (App) } 60)
    (App)?.CloseMainWindow() | Out-Null
    Check 'the new one closes too' (Wait-For { !(Get-Process simple_video_editor -ErrorAction Ignore) } 15)
}

if ($Part -eq 'remove') {
    Start-Process $link
    Check 'it opens from the Start menu' (Wait-For { App } 30)
    Start-Sleep 2
    foreach ($file in "$highlights\highlights.json", "$highlights\Shots\one.mp4", "$own\Cache\one.jpg") { if (!(Test-Path $file)) { New-Item -ItemType File -Force $file | Out-Null } }
    $running = App
    Start-Process "$folder\unins000.exe"
    $question = Wait-For { [Desk]::Windows() | Where-Object Title -Match 'Uninstall' }
    Start-Sleep 1
    Save-Picture 'remove' $question
    Invoke-Click $question 'Yes' | Out-Null
    $done = Wait-For { [Desk]::Windows() | Where-Object { $_.Title -match 'Uninstall' -and $_.Handle -ne $question.Handle -and (Find-Part $_ 'OK') } } 40
    Check 'it says that it is done' $done
    if ($done) { Save-Picture 'removed' $done; Invoke-Click $done 'OK' | Out-Null } else { Save-Picture 'failed'; [Desk]::Windows() | ForEach-Object { "        $_" } }
    Check 'the running app was closed' $running.HasExited
    Check 'nothing of the program is left' (Wait-For { !(Test-Path $folder) -and !(Test-Path $link) -and !(Test-Path $entry) -and !(Test-Path $listed) } 15)
    Get-ChildItem $folder -Recurse -ErrorAction Ignore | ForEach-Object { "        left: $($_.FullName)" }
    Check 'the highlights, their footage and the settings are' ((Test-Path "$highlights\highlights.json") -and (Test-Path "$highlights\Shots\one.mp4") -and (Test-Path "$own\settings.json"))
    Check 'what can be made again is not' (!(Test-Path "$own\Cache"))
    Check 'it noted no problems' (!(Test-Path "$own\problems.txt"))
    Get-Content "$own\problems.txt" -ErrorAction Ignore
}

if ($failed) { "`n$failed checks failed."; exit 1 }
