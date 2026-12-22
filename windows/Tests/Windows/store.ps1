# Installs the signed copy of the Store package, starts it the way the Start menu does, opens its licenses and a video,
# exports a clip, tries it beside a copy from the zip and removes it again. Needs the folder with that copy and its certificate.
param($From)
$ErrorActionPreference = 'Stop'
. $PSScriptRoot\desk.ps1
[Desk]::Limit(330)
# These commands only work in Windows PowerShell.
Import-Module Appx -UseWindowsPowerShell -WarningAction Ignore
$failed = 0
function Check($what, $so) { if ($so) { "ok      $what" } else { "FAILED  $what"; $script:failed++ } }
function App { Get-Process simple_video_editor -ErrorAction Ignore | Where-Object MainWindowHandle -NE 0 }
function Running { "$((Get-Process simple_video_editor -ErrorAction Ignore).Id)" }
# The copy that was started last needs a moment to pass its video on and to end.
function One($what) {
    $from = Get-Date
    $one = Wait-For { (Running) -eq $app.Id } 10
    Check ('{0} ({1:0.0} s)' -f $what, ((Get-Date) - $from).TotalSeconds) $one
    if (!$one) { Get-Process simple_video_editor -ErrorAction Ignore | ForEach-Object { "        $($_.Id) $($_.Path) since $($_.StartTime)" } }
}
$began = Get-Date

# Presses something in the app. Its menus are windows of their own, so all its windows are searched.
function Press($name) {
    $mine = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, [int]$app.Id)
    $button = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::IsInvokePatternAvailableProperty, $true)
    $part = Wait-For {
        $windows = [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', $mine)
        $all = $windows | ForEach-Object { $_.FindAll('Descendants', $button) }
        $all | Where-Object { $_.Current.Name -like $name -and !$_.Current.IsOffscreen } | Select-Object -Last 1
    }
    try { $part.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() } catch { "        can't press `"$name`": $_" }
}

# Opens a file with one of the apps that Windows lists for it, as File Explorer does under "Open with".
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class Hand
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Request
    {
        public int Size; public uint Mask; public IntPtr Window; public string Verb, File, Parameters, Folder;
        public int Show; public IntPtr Instance, List; public string Kind; public IntPtr Key; public uint HotKey; public IntPtr Icon, Process;
    }
    [DllImport("shell32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool ShellExecuteExW(ref Request request);

    /// <param name="kind">Under which name the app is listed in the registry.</param>
    public static void Over(string file, string kind)
    {
        var request = new Request { Size = Marshal.SizeOf<Request>(), Mask = 0x501, File = file, Kind = kind, Show = 1 };
        if (!ShellExecuteExW(ref request)) throw new System.ComponentModel.Win32Exception();
    }
}
'@

"`nInstalling"
# The machine is told to trust the certificate the copy was signed with. What comes from the Store needs nothing like it.
$trusted = Import-Certificate (Get-Item "$From\*.cer").FullName -CertStoreLocation Cert:\LocalMachine\TrustedPeople
$copy = (Get-Item "$From\*.msixbundle").FullName
Add-AppxPackage $copy
$package = Get-AppxPackage | Where-Object Publisher -EQ $trusted.Subject
Check "it is installed: $($package.PackageFullName)" $package
'        after {0:0.0} s' -f ((Get-Date) - $began).TotalSeconds
$folder = $package.InstallLocation
$id = "$($package.PackageFamilyName)!App"
$own = "$env:LOCALAPPDATA\Packages\$($package.PackageFamilyName)"
Check 'it is the version for this processor' ("$($package.Architecture)" -eq ($env:PROCESSOR_ARCHITECTURE -replace 'AMD64', 'X64'))

"`nStarting it from the Start menu"
Start-Process "shell:AppsFolder\$id"
$app = Wait-For { App } 30
Check 'it opens' $app
Check "from its package: $($app.Path)" ($app.Path -like "$folder\*")
Start-Sleep 10
Check 'it stays open' ($app -and !$app.HasExited)
[Desk]::Windows() | Where-Object Program -EQ simple_video_editor | ForEach-Object { "        $_" }
Start-Process "shell:AppsFolder\$id"
Start-Sleep 5
One 'a second start leaves it at one copy'

"`nOpening its licenses, which are in its package, with another program"
Press 'More options'
Press 'Licenses'
$reader = Wait-For { [Desk]::Windows() | Where-Object Title -Like 'Licenses*' | Select-Object -First 1 }
Check "they are shown: $reader" $reader
if ($reader) { Stop-Process -Name $reader.Program } else { [Desk]::Windows() | ForEach-Object { "        $_" } }

"`nOpening a video with it"
$offered = [Desk]::Offered('.mp4')
$offered | ForEach-Object { "        $_" }
Check '"Open with" offers it for videos' ($offered -match '^Simple Video Highlights ')
$classes = 'HKCU:\Software\Classes'
$kinds = (Get-Item "$classes\.mp4\OpenWithProgids").Property
$kind = $kinds | Where-Object { (Get-ItemProperty "$classes\$_\Application" -ErrorAction Ignore).AppUserModelID -eq $id }
$sample = Get-Item 'windows\App\Tour\videos\Final*.mp4'
$videos = [Environment]::GetFolderPath('MyVideos')
$video = Join-Path $videos $sample.Name
Copy-Item -LiteralPath $sample.FullName $video
[Hand]::Over($video, $kind)
$shown = Wait-For { (App).MainWindowTitle -like 'Final*Simple Video Highlights' } 12
Check 'while it runs, it changes to that video' $shown
One 'it is still one copy'
$null = $app.CloseMainWindow()
Check 'it closes' $app.WaitForExit(5000)
[Hand]::Over($video, $kind)
Check 'closed, it opens and shows that video' (Wait-For { (App).MainWindowTitle -like 'Final*Simple Video Highlights' } 30)

"`nPlaying it, adding it to the highlights and exporting them"
Add-Type -AssemblyName System.Windows.Forms
Start-Sleep 5
# A click stops the video, and the keys that follow go to the window that was clicked.
$window = [Desk]::Windows() | Where-Object Program -EQ simple_video_editor | Select-Object -First 1
if (![Desk]::Click($window, $window.X + $window.Width / 2, $window.Y + $window.Height / 3)) { throw "Can't click on $window" }
Start-Sleep 1
$at = (Find-Part $window 'Position in video').GetCurrentPattern([Windows.Automation.RangeValuePattern]::Pattern).Current.Value
Check "it plays, and a click stops it after $([Math]::Round($at, 1)) s" ($at -gt 1)
# A video as short as this one is selected as a whole, and Enter adds what is selected.
[Windows.Forms.SendKeys]::SendWait('{ENTER}')
$list = "$videos\simple_video_editor\highlights.json"
Check 'its highlights are in Videos' (Wait-For { Test-Path $list })
[Windows.Forms.SendKeys]::SendWait('^e')
$null = Wait-For { Find-Part $window 'Export highlights' }
Start-Sleep 1
[Windows.Forms.SendKeys]::SendWait('{ENTER}')
$place = Wait-For { [Desk]::Windows() | Where-Object { $_.Program -eq 'simple_video_editor' -and $_.Kind -eq '#32770' } }
Check "Windows asks where to save the video: $place" $place
Start-Sleep 1
[Windows.Forms.SendKeys]::SendWait('{ENTER}')
$made = Wait-For { Get-Item "$videos\Highlights *.mp4" } 60
Check "the video is there: $($made.Name), $($made.Length) bytes" $made
if ($failed) { [Desk]::Windows() | ForEach-Object { "        $_" } }

"`nClosing it"
if ($app = App) { $null = $app.CloseMainWindow(); Check 'it closes' $app.WaitForExit(5000) }
Check 'its settings are in its own folder' ((Test-Path "$own\LocalCache\Local\simple_video_editor\settings.json") -and !(Test-Path "$env:LOCALAPPDATA\simple_video_editor"))

"`nTogether with a copy from the zip, because both use the same highlights"
Expand-Archive (Get-Item "zips\simple_video_editor-*-windows-$($package.Architecture).zip").FullName "$env:TEMP\plain"
$plain = "$env:TEMP\plain\simple_video_editor\simple_video_editor.exe"
Start-Process "shell:AppsFolder\$id"
$app = Wait-For { App } 30
$second = Start-Process $plain -PassThru
Check 'beside the one from the Store, the other one ends' ($second.WaitForExit(15000) -and (Running) -eq $app.Id -and $app.Path -like "$folder\*")
$null = $app.CloseMainWindow()
Check 'it closes' $app.WaitForExit(5000)
Start-Process $plain
$app = Wait-For { App } 30
Start-Process "shell:AppsFolder\$id"
Start-Sleep 5
One 'beside the other one, the one from the Store ends'
Check "that was $($app.Path)" ($app.Path -like '*\plain\simple_video_editor\simple_video_editor.exe')
$null = $app.CloseMainWindow()
Check 'it closes' $app.WaitForExit(5000)
Remove-Item "$env:LOCALAPPDATA\simple_video_editor" -Recurse -ErrorAction Ignore

"`nRemoving it"
$notes = Get-ChildItem $own -Recurse -Filter problems.txt -ErrorAction Ignore | Get-Content
$crashes = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Id = 1000, 1026; StartTime = $began } -ErrorAction Ignore |
    Where-Object Message -Match simple_video_editor
Check 'it had no problems' (!$notes -and !$crashes)
$notes
Remove-AppxPackage $package.PackageFullName
Check 'it can be removed' (!(Get-AppxPackage | Where-Object Publisher -EQ $trusted.Subject))
Check 'its settings went with it, and the highlights stayed' (!(Test-Path $own) -and (Test-Path $list))

# Microsoft advises this check before a package is sent to the Store. GitHub's Arm machines don't have it.
$kit = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\App Certification Kit" -Recurse -Filter appcert.exe | Select-Object -First 1
if ($kit) {
    "`nWindows App Certification Kit $($kit.VersionInfo.ProductVersion)"
    $said = "$env:TEMP\certification.xml"
    & $kit.FullName reset | Out-Null
    & $kit.FullName test -appxpackagepath $copy -reportoutputpath $said | Out-Null
    $report = New-Object xml
    $report.Load($said)
    foreach ($test in $report.SelectNodes('//TEST')) {
        $result = $test.SelectSingleNode('RESULT').InnerText.Trim()
        if ($result -ne 'PASS') { "        $result$(if ($test.GetAttribute('OPTIONAL') -eq 'TRUE') { ', but optional' }): $($test.GetAttribute('NAME'))" }
    }
    Check 'it passes' ($report.DocumentElement.GetAttribute('OVERALL_RESULT') -eq 'PASS')
}
Remove-Item "Cert:\LocalMachine\TrustedPeople\$($trusted.Thumbprint)"
if ($failed) {
    "`n$failed checks failed. What Windows has to say:"
    foreach ($log in 'Application', 'Microsoft-Windows-TWinUI/Operational', 'Microsoft-Windows-AppXDeploymentServer/Operational') {
        Get-WinEvent -FilterHashtable @{ LogName = $log; Level = 1, 2; StartTime = $began } -MaxEvents 5 -ErrorAction Ignore | Format-List TimeCreated, ProviderName, Message
    }
    exit 1
}
