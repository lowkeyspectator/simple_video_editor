# Run by GitHub on a Windows machine, from the repository's root. What it leaves in windows\artifacts\out can be downloaded.
$ErrorActionPreference = 'Stop'
$arch = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'arm64' } else { 'x64' }
$out = 'windows\artifacts\out'
New-Item -ItemType Directory -Force $out | Out-Null

function Step($what, $do) {
    $began = Get-Date
    & $do
    if ($LASTEXITCODE) { Write-Host "$what failed"; exit 1 }
    Write-Host ("{0}: {1:0} s" -f $what, ((Get-Date) - $began).TotalSeconds)
}

Step 'Build' { dotnet build windows/App -c Release -r win-$arch --nologo -v quiet -clp:'NoSummary;ErrorsOnly' -p:PublishAot=false }
