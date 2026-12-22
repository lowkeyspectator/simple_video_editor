# Makes the installer for every kind of PC. Needs Inno Setup 6, and the zips that package.ps1 made on both kinds of PC.
param($Zips)
$ErrorActionPreference = 'Stop'
$both = 'windows\artifacts\both'
if (Test-Path $both) { Remove-Item $both -Recurse -Force }
$null = New-Item -ItemType Directory $both
foreach ($zip in Get-ChildItem $Zips -Filter simple_video_editor-*-windows-*.zip) {
    if ($zip.Name -notmatch '-(?<version>[\d.]+)-windows-(?<arch>x64|arm64)\.zip$') { continue }
    $version, $arch = $Matches.version, $Matches.arch
    # GitHub hands it over in a folder of the same name, and usually unpacks it.
    $from = $zip.FullName
    if ($file = Get-ChildItem $from -Filter *.zip -File) { $from = "$both\$arch-unpacked"; Expand-Archive $file.FullName $from }
    Move-Item "$from\simple_video_editor" "$both\$arch"
}
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" /Qp "/DVersion=$version" "/DFrom=$(Resolve-Path $both)" windows\setup.iss
if ($LASTEXITCODE) { exit 1 }
Get-ChildItem windows\artifacts\package\*-setup.exe | ForEach-Object { '{0}: {1:0.0} MB' -f $_.Name, ($_.Length / 1MB) }
