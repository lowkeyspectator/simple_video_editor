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
# Compiled ahead of time, like the one people get, because some mistakes only show there.
Step 'Build the app' { dotnet publish windows/App -c Release -r win-$arch -o windows\artifacts\tour --nologo -v quiet -clp:'NoSummary;ErrorsOnly' -p:Drive=true }
if ($failed) { exit 1 }

# If the app crashes, Windows keeps what it was doing.
$dumps = (New-Item -ItemType Directory -Force windows\artifacts\dumps).FullName
if ($env:GITHUB_ACTIONS) {
    foreach ($name in 'simple_video_editor.exe', 'rundll32.exe') {
        $key = "HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\$name"
        New-Item -Force $key | Out-Null
        New-ItemProperty $key DumpFolder -Value $dumps -Force | Out-Null
        New-ItemProperty $key DumpType -Value 1 -PropertyType DWord -Force | Out-Null
    }
    # Only once: does it?
    Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting' | Out-String | Write-Host
    $crash = Start-Process rundll32.exe 'kernel32.dll,DebugBreak' -PassThru
    if (!$crash.WaitForExit(20000)) { $crash.Kill() }
    Write-Host ("a crash ended with 0x{0:X8}, and left {1}" -f $crash.ExitCode, ((Get-ChildItem $dumps).Name -join ', '))
}

$exe = Get-Item windows\artifacts\tour\simple_video_editor.exe
$tour = Get-ChildItem windows\artifacts\bin\Tour -Recurse -Filter tour.exe | Select-Object -First 1
Step 'Tour' { & $tour.FullName $exe.FullName windows\App\Tour\videos $out }
Step 'Often' { & $tour.FullName $exe.FullName windows\App\Tour\videos $out often }

$cdb = "${env:ProgramFiles(x86)}\Windows Kits\10\Debuggers\$arch\cdb.exe"
Write-Host "The debugger is $(if (Test-Path $cdb) { 'there' } else { 'missing' })."
foreach ($dump in Get-ChildItem $dumps -Filter simple_video_editor*.dmp | Select-Object -First 2) {
    Write-Host "`nWhat the app was doing when it crashed, $($dump.Name):"
    Copy-Item $dump.FullName $out
    if (!(Test-Path $cdb)) { continue }
    $symbols = "srv*$env:TEMP\symbols*https://msdl.microsoft.com/download/symbols;$pwd\windows\artifacts\tour"
    & $cdb -z $dump.FullName -y $symbols -c '.ecxr; kL 60; !analyze -v; ~*kL 16; q' 2>&1 | Select-Object -First 420 | Out-Host
}
if ($failed) { exit 1 }
