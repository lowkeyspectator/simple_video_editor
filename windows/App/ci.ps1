# Run by GitHub on a Windows machine, from the repository's root. What it leaves in windows\artifacts\out can be downloaded.
$ErrorActionPreference = 'Stop'
$arch = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'arm64' } else { 'x64' }
$out = 'windows\artifacts\out'
New-Item -ItemType Directory -Force $out | Out-Null
$failed = $false

function Step($what, $do) {
    $began = Get-Date
    & $do
    if ($LASTEXITCODE) { Write-Host "$what failed"; $script:failed = $true }
    Write-Host ("{0}: {1:0} s" -f $what, ((Get-Date) - $began).TotalSeconds)
}

Step 'Build the tour' { dotnet build windows/App/Tour -c Release --nologo -v quiet -clp:'NoSummary;ErrorsOnly' }
Step 'Build the app' { dotnet build windows/App -c Release -r win-$arch --nologo -v quiet -clp:'NoSummary;ErrorsOnly' -p:PublishAot=false -p:Standin=true }
if ($failed) { exit 1 }

# GitHub's Windows 11 machines are so new that they still ask Windows' first questions, over every other window. The
# screen is closed without answering them. Never outside GitHub, where the machine is somebody's.
if ($env:GITHUB_ACTIONS -eq 'true') {
    Get-Process | Where-Object MainWindowHandle -ne 0 | ForEach-Object { Write-Host "On the screen: $($_.ProcessName) ($($_.MainWindowTitle))" }
    New-Item HKLM:\SOFTWARE\Policies\Microsoft\Windows\OOBE -Force | New-ItemProperty -Name DisablePrivacyExperience -Value 1 -PropertyType DWord -Force | Out-Null
    foreach ($name in 'WWAHost', 'UserOOBEBroker', 'CloudExperienceHostBroker') {
        if ($shown = Get-Process $name -ErrorAction Ignore) { $shown | Stop-Process -Force; Write-Host "Ended $name"; Start-Sleep 2; break }
    }
}

$exe = Get-ChildItem windows\artifacts\bin\App -Recurse -Filter simple_video_editor.exe | Select-Object -First 1
$tour = Get-ChildItem windows\artifacts\bin\Tour -Recurse -Filter tour.exe | Select-Object -First 1
Step 'Tour' { & $tour.FullName $exe.FullName windows\App\Tour\videos $out }
if ($failed) { exit 1 }
