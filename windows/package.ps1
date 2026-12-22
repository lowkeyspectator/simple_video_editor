# Makes what people download: a folder with the app, compiled ahead of time, that needs nothing installed.
# Run it on a Windows PC from the repository's folder. The result is for that PC's kind of processor.
$ErrorActionPreference = 'Stop'
$arch = if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { 'arm64' } else { 'x64' }
$out = 'windows\artifacts\package\simple_video_editor'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
dotnet publish windows/App -c Release -r win-$arch -o $out --nologo -v quiet -clp:'NoSummary' @args
if ($LASTEXITCODE) { exit 1 }
# These only help to find mistakes.
Get-ChildItem $out -Recurse -Filter *.pdb | Remove-Item
$files = Get-ChildItem $out -Recurse -File
'{0} files, {1:0} MB. The biggest:' -f $files.Count, (($files | Measure-Object Length -Sum).Sum / 1MB)
$files | Sort-Object Length -Descending | Select-Object -First 12 | ForEach-Object { '  {0,7:0.0} MB  {1}' -f ($_.Length / 1MB), $_.Name }

# It has to start on a PC that has never seen it.
$env:SIMPLE_VIDEO_EDITOR_HOME = Join-Path $env:TEMP "simple_video_editor-$(Get-Random)"
foreach ($try in 1..3) {
    $began = [Diagnostics.Stopwatch]::StartNew()
    $app = Start-Process "$out\simple_video_editor.exe" -PassThru
    while (!$app.HasExited -and $app.MainWindowHandle -eq 0 -and $began.Elapsed.TotalSeconds -lt 30) { Start-Sleep -Milliseconds 20; $app.Refresh() }
    $took = $began.ElapsedMilliseconds
    if (!$app.HasExited) { Start-Sleep 3; $app.Refresh() }
    if ($app.HasExited) { "It stopped by itself with code 0x{0:X8}." -f $app.ExitCode; Get-Content "$env:SIMPLE_VIDEO_EDITOR_HOME\problems.txt" -ErrorAction Ignore; exit 1 }
    'Window after {0} ms, {1:0} MB of memory 3 s later' -f $took, ($app.PrivateMemorySize64 / 1MB)
    $app.CloseMainWindow() | Out-Null
    if (!$app.WaitForExit(5000)) { 'It did not close.'; $app.Kill() }
}
Get-Content "$env:SIMPLE_VIDEO_EDITOR_HOME\problems.txt" -ErrorAction Ignore
