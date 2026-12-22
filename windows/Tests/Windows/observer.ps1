# Only once: watches from above, at high priority, what takes the processor while the installer is tried, and stops the app
# if it leaves nothing to the others for 90 seconds.
(Get-Process -Id $PID).PriorityClass = 'High'
$log = "$PSScriptRoot\observer.log"
$clock = [Diagnostics.Stopwatch]::StartNew()
$busy = 0
$before = @{}; $then = 0
while ($clock.Elapsed.TotalSeconds -lt 400) {
    Start-Sleep 3
    $now = $clock.Elapsed.TotalSeconds
    $all = @(Get-Process | Where-Object Id -NE 0)
    $shares = $all | Where-Object { $before.ContainsKey($_.Id) } | ForEach-Object { [pscustomobject]@{ Name = $_.ProcessName; Share = 100 * ($_.CPU - $before[$_.Id]) / ($now - $then) } } | Sort-Object Share -Descending
    $total = ($shares | Measure-Object Share -Sum).Sum
    $title = ($all | Where-Object { $_.ProcessName -eq 'simple_video_editor' -and $_.MainWindowHandle -ne 0 }).MainWindowTitle
    $names = ($all | Where-Object ProcessName -Match 'simple_video|setup|unins').ProcessName -join '+'
    '{0:0} s: {1:0} %: {2}   [{3}] {4}' -f $now, $total, (($shares | Select-Object -First 5 | ForEach-Object { '{0} {1:0}' -f $_.Name, $_.Share }) -join ', '), $names, $title >> $log
    $before = @{}; $all | ForEach-Object { $before[$_.Id] = $_.CPU }; $then = $now
    $busy = if (($shares | Where-Object Name -EQ 'simple_video_editor' | Measure-Object Share -Sum).Sum -gt 200) { $busy + 1 } else { 0 }
    if ($busy -ge 30) {
        foreach ($app in $all | Where-Object ProcessName -EQ 'simple_video_editor') {
            "The app has hogged the machine for 90 s. Its threads:" >> $log
            $app.Threads | Sort-Object TotalProcessorTime -Descending | Select-Object -First 14 | ForEach-Object { '    priority {0} ({1}), {2:0.0} s, {3}' -f $_.CurrentPriority, $_.PriorityLevel, $_.TotalProcessorTime.TotalSeconds, $_.ThreadState >> $log }
            $app.Kill()
        }
        $busy = 0
    }
}
