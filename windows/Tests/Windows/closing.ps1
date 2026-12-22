# Only once: what happens when the app is closed, or updated, in the middle of playing?
param($From)
$ErrorActionPreference = 'Stop'
. $PSScriptRoot\desk.ps1
(Get-Process -Id $PID).PriorityClass = 'High'
[Desk]::Limit(270)
$setup = Get-ChildItem $From -Recurse -Filter *-setup.exe | Select-Object -First 1
Start-Process $setup.FullName '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait
$exe = "$env:LOCALAPPDATA\Programs\simple_video_editor\simple_video_editor.exe"
"The app: $((Get-Item $exe).VersionInfo.ProductVersion)"
$video = (Get-Item 'windows\App\Tour\videos\Sunset*.mp4').FullName

# What takes the processor, in shares of one core
function Show-Load($seconds) {
    $before = @{}
    Get-Process | Where-Object Id -NE 0 | ForEach-Object { $before[$_.Id] = $_.CPU }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    Start-Sleep $seconds
    $time = $clock.Elapsed.TotalSeconds
    $all = Get-Process | Where-Object { $before.ContainsKey($_.Id) } | ForEach-Object { [pscustomobject]@{ Name = $_.ProcessName; Share = 100 * ($_.CPU - $before[$_.Id]) / $time } } | Sort-Object Share -Descending
    '        in {0:0.0} s: {1:0} % of {2} cores: {3}' -f $time, ($all | Measure-Object Share -Sum).Sum, [Environment]::ProcessorCount, (($all | Select-Object -First 6 | ForEach-Object { '{0} {1:0}' -f $_.Name, $_.Share }) -join ', ')
}
function Show-Threads($app) {
    $app.Refresh()
    $app.Threads | Sort-Object TotalProcessorTime -Descending | Select-Object -First 14 | ForEach-Object {
        '        thread {0}: priority {1} ({2}), {3:0.0} s, {4} {5}' -f $_.Id, $_.CurrentPriority, $_.PriorityLevel, $_.TotalProcessorTime.TotalSeconds, $_.ThreadState, $(if ($_.ThreadState -eq 'Wait') { $_.WaitReason })
    }
}
function Start-Playing {
    Start-Process $exe "`"$video`""
    $app = Wait-For { Get-Process simple_video_editor -ErrorAction Ignore | Where-Object MainWindowTitle -Like 'Sunset*' }
    if (!$app) { throw 'It does not show the video.' }
    $app
}

foreach ($after in 1, 2, 5) {
    "`nClosed after playing for $after s"
    $app = Start-Playing
    Show-Load $after
    $clock = [Diagnostics.Stopwatch]::StartNew()
    [void]$app.CloseMainWindow()
    if ($app.WaitForExit(15000)) { '        gone after {0:0.00} s' -f $clock.Elapsed.TotalSeconds; continue }
    '        STILL THERE after 15 s'
    Show-Load 2
    Show-Threads $app
    $app.Kill()
}

"`nUpdated while it plays"
$app = Start-Playing
Show-Load 2
$clock = [Diagnostics.Stopwatch]::StartNew()
$again = Start-Process $setup.FullName '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=again.log' -PassThru
while (!$again.WaitForExit(100) -and $clock.Elapsed.TotalSeconds -lt 60) {
    if ($clock.Elapsed.TotalSeconds -gt 6) { Show-Load 4; if (!$app.HasExited) { Show-Threads $app } }
}
'        the installer: {0} after {1:0.0} s; the app: {2}' -f $(if ($again.HasExited) { "ended with $($again.ExitCode)" } else { 'STILL BUSY' }), $clock.Elapsed.TotalSeconds, $(if ($app.HasExited) { 'closed' } else { 'STILL THERE' })
Select-String 'The app' again.log -ErrorAction Ignore | ForEach-Object { "        $($_.Line)" }
Get-Process simple_video_editor -ErrorAction Ignore | Stop-Process -Force
"`nDone."
