# Installs the signed copy of the Store package, starts it the way the Start menu does, opens its licenses and a video,
# and removes it again. Needs the folder with that copy and its certificate.
param($From)
$ErrorActionPreference = 'Stop'
. $PSScriptRoot\desk.ps1
# These commands only work in Windows PowerShell.
Import-Module Appx -UseWindowsPowerShell -WarningAction Ignore
$failed = 0
function Check($what, $so) { if ($so) { "ok      $what" } else { "FAILED  $what"; $script:failed++ } }
function App { Get-Process simple_video_editor -ErrorAction Ignore | Where-Object MainWindowHandle -NE 0 }
$began = Get-Date

# Presses something in the app. Its menus are windows of their own, so all its windows are searched.
function Press($name) {
    $mine = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ProcessIdProperty, [int]$app.Id)
    $named = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, [string]$name)
    $part = Wait-For {
        $windows = [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', $mine)
        $windows | ForEach-Object { $_.FindAll('Descendants', $named) } | Where-Object { !$_.Current.IsOffscreen } | Select-Object -First 1
    }
    if ($part) { $part.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() } else { "        there is no `"$name`" to press" }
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
Check 'a second start leaves it at one copy' ("$((Get-Process simple_video_editor -ErrorAction Ignore).Id)" -eq $app.Id)

"`nOpening its licenses, which are in its package, with another program"
Press 'More options'
Press 'Licenses'
$reader = Wait-For { [Desk]::Windows() | Where-Object Title -Like 'Licenses*' | Select-Object -First 1 }
Check "they are shown: $reader" $reader
if ($reader) { Stop-Process -Name $reader.Program } else { [Desk]::Windows() | ForEach-Object { "        $_" } }

"`nOpening a video with it"
$offered = [Desk]::Offered('.mp4')
$offered | ForEach-Object { "        $_" }
Check '"Open with" offers it for videos' ($offered -match '^simple_video_editor ')
$classes = 'HKCU:\Software\Classes'
$kinds = (Get-Item "$classes\.mp4\OpenWithProgids").Property
$kind = $kinds | Where-Object { (Get-ItemProperty "$classes\$_\Application" -ErrorAction Ignore).AppUserModelID -eq $id }
$sample = Get-Item 'windows\App\Tour\videos\Final*.mp4'
$video = Join-Path ([Environment]::GetFolderPath('MyVideos')) $sample.Name
Copy-Item -LiteralPath $sample.FullName $video
[Hand]::Over($video, $kind)
$shown = Wait-For { (App).MainWindowTitle -like 'Final*simple_video_editor' } 12
# Only a note, until App.xaml.cs takes the files that Windows hands to a packaged app.
"NOTE    while it runs, it changes to that video: $([bool]$shown)"
Check 'it is still one copy' ("$((Get-Process simple_video_editor -ErrorAction Ignore).Id)" -eq $app.Id)
$null = $app.CloseMainWindow()
Check 'it closes' $app.WaitForExit(5000)
[Hand]::Over($video, $kind)
Check 'closed, it opens and shows that video' (Wait-For { (App).MainWindowTitle -like 'Final*simple_video_editor' } 30)

"`nRemoving it"
if ($app = App) { $null = $app.CloseMainWindow(); Check 'it closes' $app.WaitForExit(5000) }
Get-ChildItem $own -Recurse -File -Force -ErrorAction Ignore | ForEach-Object { "        $($_.FullName.Replace($own, '')) $($_.Length)" }
$usual = "$env:LOCALAPPDATA\simple_video_editor"
Check 'its settings are in its own folder' ((Test-Path "$own\LocalCache\Local\simple_video_editor\settings.json") -and !(Test-Path $usual))
$notes = Get-ChildItem $own -Recurse -Filter problems.txt -ErrorAction Ignore | Get-Content
$crashes = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Id = 1000, 1026; StartTime = $began } -ErrorAction Ignore |
    Where-Object Message -Match simple_video_editor
Check 'it had no problems' (!$notes -and !$crashes)
$notes
Remove-AppxPackage $package.PackageFullName
Check 'it can be removed' (!(Get-AppxPackage | Where-Object Publisher -EQ $trusted.Subject))
Check 'its settings went with it' (!(Test-Path $own))

# Microsoft advises this check before a package is sent to the Store. GitHub's Arm machines don't have it.
$kit = "${env:ProgramFiles(x86)}\Windows Kits\10\App Certification Kit\appcert.exe"
if (Test-Path $kit) {
    "`nWindows App Certification Kit"
    $said = "$env:TEMP\certification.xml"
    & $kit reset | Out-Null
    & $kit test -appxpackagepath $copy -reportoutputpath $said | Out-Null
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
