# Only once: tells GitHub, while it happens, what Setup writes into its log and what takes the processor. If the machine dies, that stays.
(Get-Process -Id $PID).PriorityClass = 'High'
$clock = [Diagnostics.Stopwatch]::StartNew()
function Send($text) {
    $body = @{ state = 'success'; context = $env:VARIANT; description = $text.Substring(0, [Math]::Min(138, $text.Length)) } | ConvertTo-Json
    try { Invoke-RestMethod -Method Post -TimeoutSec 5 -Uri "https://api.github.com/repos/$env:GITHUB_REPOSITORY/statuses/$env:GITHUB_SHA" -Headers @{ Authorization = "Bearer $env:TOKEN"; Accept = 'application/vnd.github+json' } -Body $body | Out-Null } catch { }
}
$told = 0; $before = @{}; $then = 0
while ($clock.Elapsed.TotalSeconds -lt 230) {
    Start-Sleep -Milliseconds 400
    $now = $clock.Elapsed.TotalSeconds
    if (Test-Path again.log) {
        $file = [IO.File]::Open("$PWD\again.log", 'Open', 'Read', 'ReadWrite, Delete')
        $lines = [IO.StreamReader]::new($file).ReadToEnd() -split "`r?`n" | Where-Object { $_ }
        $file.Dispose()
        $new = @($lines | Select-Object -Skip $told | ForEach-Object { $_ -replace '^\S+ (\S+)\s+', '$1 ' })
        $told = @($lines).Count
        # The files and registry entries one by one say little, so only the last of them
        $say = @($new | Where-Object { $_ -match 'RestartManager|Restart|using|Shutting|shut|The app|Starting|succeeded|Fail|error|abort|Closing|Stopp' }) + @($new | Select-Object -Last 1) | Select-Object -Unique
        foreach ($line in $say) { Send ('{0:0.0} log: {1}' -f $now, $line) }
    }
    if ($now - $then -ge 2) {
        $all = @(Get-Process | Where-Object Id -NE 0)
        $shares = $all | Where-Object { $before.ContainsKey($_.Id) } | ForEach-Object { [pscustomobject]@{ Name = $_.ProcessName -replace 'simple_video_editor', 'app'; Share = 100 * ($_.CPU - $before[$_.Id]) / ($now - $then) } } | Sort-Object Share -Descending
        $here = ($all | Where-Object ProcessName -Match 'simple_video|explorer|dwm').ProcessName -replace 'simple_video_editor', 'app' -join '+'
        Send ('{0:0.0} {1:0}%: {2} [{3}]' -f $now, ($shares | Measure-Object Share -Sum).Sum, (($shares | Select-Object -First 3 | ForEach-Object { '{0} {1:0}' -f $_.Name, $_.Share }) -join ', '), $here)
        $before = @{}; $all | ForEach-Object { $before[$_.Id] = $_.CPU }; $then = $now
    }
}
