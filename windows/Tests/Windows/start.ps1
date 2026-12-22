# Unpacks the zip that package.ps1 made and starts the app from it, as on a PC that has never seen it.
$ErrorActionPreference = 'Stop'
$new = Join-Path $env:TEMP "simple_video_editor-$(Get-Random)"
Expand-Archive (Get-Item windows\artifacts\package\*.zip) $new
$env:SIMPLE_VIDEO_EDITOR_HOME = "$new\home"
$notes = "$new\home\problems.txt"
foreach ($try in 1..3) {
    $began = [Diagnostics.Stopwatch]::StartNew()
    $app = Start-Process "$new\simple_video_editor\simple_video_editor.exe" -PassThru
    while (!$app.HasExited -and $app.MainWindowHandle -eq 0 -and $began.Elapsed.TotalSeconds -lt 30) { Start-Sleep -Milliseconds 20; $app.Refresh() }
    $took = $began.ElapsedMilliseconds
    if (!$app.HasExited) { Start-Sleep 3; $app.Refresh() }
    if ($app.HasExited) { 'It stopped by itself with code 0x{0:X8}.' -f $app.ExitCode; Get-Content $notes -ErrorAction Ignore; exit 1 }
    'Window after {0} ms, {1:0} MB of memory 3 s later' -f $took, ($app.PrivateMemorySize64 / 1MB)
    if ($try -eq 1) { 'It brought {0} of its files into memory.' -f @($app.Modules | Where-Object FileName -Like "$new*").Count }
    $app.CloseMainWindow() | Out-Null
    if (!$app.WaitForExit(5000)) { 'It did not close.'; $app.Kill(); exit 1 }
}
if (Test-Path $notes) { 'It noted a problem:'; Get-Content $notes; exit 1 }
