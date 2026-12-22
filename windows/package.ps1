# Makes what people download: a zip with one folder in it, the app compiled ahead of time, that needs nothing installed.
# Run it on a Windows PC from the repository's folder. The result is for that PC's kind of processor.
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

# The app is built on the work of others, whose terms have to come with it.
$built = Get-Content windows\artifacts\obj\App\project.assets.json -Raw | ConvertFrom-Json -AsHashtable
$store = @($built.packageFolders.Keys)[0]
$used = @($built.libraries.Keys | Where-Object { $built.libraries[$_].type -eq 'package' } | ForEach-Object { Join-Path $store $built.libraries[$_].path })
$used += @(Get-ChildItem (Join-Path $store "runtime.win-$arch.microsoft.dotnet.ilcompiler") -Directory | Sort-Object LastWriteTime | Select-Object -Last 1).FullName
$terms = foreach ($folder in $used) {
    foreach ($file in Get-ChildItem $folder -File | Where-Object Name -Match '^(licen[sc]e|notice|third-?party-?notices)[^.]*(\.txt|\.md)?$') {
        [pscustomobject]@{ From = "$(Split-Path (Split-Path $folder) -Leaf) $(Split-Path $folder -Leaf)"; Text = (Get-Content $file.FullName -Raw).Trim() }
    }
}
$lines = @((Get-Content LICENSE -Raw).Trim())
$terms | Group-Object Text | ForEach-Object { $lines += ('=' * 100), (($_.Group.From | Select-Object -Unique) -join "`r`n"), '', $_.Name }
Set-Content "$out\Licenses.txt" ($lines -join "`r`n")

$files = Get-ChildItem $out -Recurse -File
'{0} files, {1:0} MB, with the terms of {2} packages. The biggest:' -f $files.Count, (($files | Measure-Object Length -Sum).Sum / 1MB), @($terms.From | Select-Object -Unique).Count
$files | Sort-Object Length -Descending | Select-Object -First 12 | ForEach-Object { '  {0,7:0.0} MB  {1}' -f ($_.Length / 1MB), $_.Name }
Compress-Archive $out $zip -CompressionLevel Optimal
'{0}: {1:0.0} MB' -f (Split-Path $zip -Leaf), ((Get-Item $zip).Length / 1MB)

# It has to start on a PC that has never seen it, from the zip.
$new = Join-Path $env:TEMP "simple_video_editor-$(Get-Random)"
Expand-Archive $zip $new
$env:SIMPLE_VIDEO_EDITOR_HOME = "$new\home"
foreach ($try in 1..3) {
    $began = [Diagnostics.Stopwatch]::StartNew()
    $app = Start-Process "$new\simple_video_editor\simple_video_editor.exe" -PassThru
    while (!$app.HasExited -and $app.MainWindowHandle -eq 0 -and $began.Elapsed.TotalSeconds -lt 30) { Start-Sleep -Milliseconds 20; $app.Refresh() }
    $took = $began.ElapsedMilliseconds
    if (!$app.HasExited) { Start-Sleep 3; $app.Refresh() }
    if ($app.HasExited) { "It stopped by itself with code 0x{0:X8}." -f $app.ExitCode; Get-Content "$env:SIMPLE_VIDEO_EDITOR_HOME\problems.txt" -ErrorAction Ignore; exit 1 }
    'Window after {0} ms, {1:0} MB of memory 3 s later' -f $took, ($app.PrivateMemorySize64 / 1MB)
    $app.CloseMainWindow() | Out-Null
    if (!$app.WaitForExit(5000)) { 'It did not close.'; $app.Kill() }
}
Get-Content "$env:SIMPLE_VIDEO_EDITOR_HOME\problems.txt" -ErrorAction Ignore
