# Makes the installer, one file for every kind of PC, from the zips that package.ps1 made on both. Needs Inno Setup 6.
# Run it from the repository's folder, with the folder that holds the zips.
param($Zips)
$ErrorActionPreference = 'Stop'
$both = 'windows\artifacts\both'
if (Test-Path $both) { Remove-Item $both -Recurse -Force }
foreach ($arch in 'x64', 'arm64') {
    $zip = Get-Item "$Zips\simple_video_editor-*-windows-$arch.zip"
    Expand-Archive $zip "$both\unpacked"
    Move-Item "$both\unpacked\simple_video_editor" "$both\$arch"
}
$version = $zip.Name -replace '^simple_video_editor-(.+)-windows-.*', '$1'
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" /Qp "/DVersion=$version" "/DFrom=$(Resolve-Path $both)" windows\setup.iss
if ($LASTEXITCODE) { exit 1 }
Get-Item windows\artifacts\package\*-setup.exe | ForEach-Object { '{0}: {1:0.0} MB' -f $_.Name, ($_.Length / 1MB) }
