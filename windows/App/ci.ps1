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
Step 'Build the app' { dotnet build windows/App -c Release -r win-$arch --nologo -v quiet -clp:'NoSummary;ErrorsOnly' -p:PublishAot=false -p:Standin=true -p:Drive=true }
if ($failed) { exit 1 }

$exe = Get-ChildItem windows\artifacts\bin\App -Recurse -Filter simple_video_editor.exe | Select-Object -First 1
$tour = Get-ChildItem windows\artifacts\bin\Tour -Recurse -Filter tour.exe | Select-Object -First 1
Step 'Tour' { & $tour.FullName $exe.FullName windows\App\Tour\videos $out }
if ($failed) { exit 1 }
