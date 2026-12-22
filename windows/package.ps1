# Makes the zip people can download: one folder with the app in it, compiled ahead of time, that needs nothing installed.
# Run it on a Windows PC from the repository's folder. The result is for that PC's kind of processor.
# setup.ps1 makes the installer from the zips for both kinds.
$ErrorActionPreference = 'Stop'
$arch = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'arm64' } else { 'x64' }
$version = ([xml](Get-Content windows\Directory.Build.props)).Project.PropertyGroup.Version -replace '\.0$'
$place = 'windows\artifacts\package'
$out = "$place\simple_video_editor"
$zip = "$place\simple_video_editor-$version-windows-$arch.zip"
if (Test-Path $place) { Remove-Item $place -Recurse -Force }
dotnet publish windows/App -c Release -r win-$arch -o $out --nologo -v quiet -clp:'NoSummary' @args
if ($LASTEXITCODE) { exit 1 }
# These only help to find mistakes.
Get-ChildItem $out -Recurse -Filter *.pdb | Remove-Item

# The app is built on the work of others, whose terms have to come with it. Tools that only help to build it stay out.
$built = Get-Content windows\artifacts\obj\App\project.assets.json -Raw | ConvertFrom-Json -AsHashtable
$store = @($built.packageFolders.Keys)[0]
$parts = @((Get-ChildItem (Join-Path $store "microsoft.netcore.app.runtime.nativeaot.win-$arch") -Directory | Sort-Object LastWriteTime | Select-Object -Last 1).FullName)
$parts += $built.libraries.Values | Where-Object { $_.type -eq 'package' -and $_.path -notmatch 'buildtools|illink|ilcompiler|cswin32|win32metadata|win32docs' } | ForEach-Object { Join-Path $store $_.path }
$terms = foreach ($part in $parts) {
    foreach ($file in Get-ChildItem $part -File | Where-Object Name -Match '^(licen[sc]e|notice|third-?party-?notices)[^.]*(\.txt|\.md)?$') {
        [pscustomobject]@{ From = "$((Split-Path (Split-Path $part) -Leaf) -replace '\.win-(x64|arm64)$') $(Split-Path $part -Leaf)"; Text = (Get-Content $file.FullName -Raw).Trim() }
    }
}
foreach ($must in 'The MIT License \(MIT\)\s+Copyright \(c\) \.NET Foundation', 'MICROSOFT WINDOWS APP SDK', 'incorporates material from third parties') {
    if (!($terms.Text -match $must)) { "The terms are not complete: nothing says $must"; exit 1 }
}
$lines = @(@'
simple_video_editor for Windows is free and open source, under the MIT License, which is the first text below.

It stands on the work of others and brings parts of it along: .NET and the Windows App SDK by Microsoft, which contain
the work of many more people. Their terms are below too. Microsoft lets apps pass on the Windows App SDK if the people
who use them accept its terms, so by using simple_video_editor you do. The part of .NET that calls Windows comes from the
Windows SDK, and its terms are at https://aka.ms/WinSDKLicenseURL
'@, ('=' * 100), 'simple_video_editor', '', (Get-Content LICENSE -Raw).Trim())
foreach ($text in $terms.Text | Select-Object -Unique) { $lines += ('=' * 100), ((($terms | Where-Object Text -CEQ $text).From | Select-Object -Unique) -join "`n"), '', $text }
Set-Content "$out\Licenses.txt" (($lines -join "`n") -replace "`r?`n", "`r`n")

$files = Get-ChildItem $out -Recurse -File
'{0} files, {1:0.0} MB, with the terms of {2} packages:' -f $files.Count, (($files | Measure-Object Length -Sum).Sum / 1MB), @($terms.From | Select-Object -Unique).Count
$files | Sort-Object Length -Descending | ForEach-Object { '  {0,9:N0}  {1}' -f $_.Length, [IO.Path]::GetRelativePath((Resolve-Path $out).Path, $_.FullName) }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory((Resolve-Path $out).Path, "$pwd\$zip", 'SmallestSize', $true)
'{0}: {1:0.0} MB' -f (Split-Path $zip -Leaf), ((Get-Item $zip).Length / 1MB)
