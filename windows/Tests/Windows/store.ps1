# Installs the signed copy of the Store package, starts it the way the Start menu does, opens a video with it and removes
# it again. Needs the folder with that copy and its certificate.
param($From)
$ErrorActionPreference = 'Stop'
. $PSScriptRoot\desk.ps1
# These commands only work in Windows PowerShell.
Import-Module Appx -UseWindowsPowerShell -WarningAction Ignore
$failed = 0
function Check($what, $so) { if ($so) { "ok      $what" } else { "FAILED  $what"; $script:failed++ } }
function App { Get-Process simple_video_editor -ErrorAction Ignore | Where-Object MainWindowHandle -NE 0 }
$began = Get-Date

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
Add-AppxPackage (Get-Item "$From\*.msixbundle").FullName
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

function Notes($after) { $n = Get-ChildItem $own -Recurse -Filter problems.txt -ErrorAction Ignore; "        problems noted after ${after}: $(if ($n) { "$($n.Length) bytes" } else { 'none' })" }
function Running { "        running: $((Get-Process simple_video_editor -ErrorAction Ignore | ForEach-Object { "$($_.Id) '$($_.MainWindowTitle)'" }) -join ', ')" }
Notes 'the start'

"`nStarting it again while it runs"
Start-Process "shell:AppsFolder\$id"
Start-Sleep 5
Running
"        in front: $([Desk]::Windows()[0])"
Notes 'the second start'

"`nOpening a video with it"
$offered = [Desk]::Offered('.mp4')
$offered | ForEach-Object { "        $_" }
Check '"Open with" offers it for videos' ($offered -match '^simple_video_editor ')
$classes = 'HKCU:\Software\Classes'
$kind = (Get-Item "$classes\.mp4\OpenWithProgids").Property | Where-Object { (Get-ItemProperty "$classes\$_\Application" -ErrorAction Ignore).AppUserModelID -eq $id }
"        its name in the registry: $kind"
if ($kind) { Get-ChildItem "$classes\$kind" -Recurse | ForEach-Object { $key = $_; "        $($key.Name)"; $key.Property | ForEach-Object { "            $_ = $($key.GetValue($_))" } } }
$sample = Get-Item 'windows\App\Tour\videos\Final*.mp4'
$video = Join-Path ([Environment]::GetFolderPath('MyVideos')) $sample.Name
Copy-Item -LiteralPath $sample.FullName $video
try {
    [Hand]::Over($video, $kind)
    $shown = Wait-For { (App).MainWindowTitle -like 'Final*simple_video_editor' } 12
    "NOTE    the open window shows that video: $([bool]$shown)"
    Running
    Notes 'a video while it runs'
} catch { "NOTE    $_" }
if ($app) { $null = $app.CloseMainWindow(); Check 'it closes' $app.WaitForExit(5000) }
Running
try {
    [Hand]::Over($video, $kind)
    Check 'closed, it opens and shows that video' (Wait-For { (App).MainWindowTitle -like 'Final*simple_video_editor' } 30)
    Running
    Get-CimInstance Win32_Process -Filter "Name = 'simple_video_editor.exe'" | ForEach-Object { "        started as: $($_.CommandLine)" }
    Notes 'a video while it was closed'
} catch { "NOTE    $_" }
"        crashes: $(@(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Id = 1000, 1026; StartTime = $began } -ErrorAction Ignore | Where-Object Message -Match simple_video_editor).Count)"

"`nFinding out"
try {
    $terms = "$folder\Licenses.txt"
    (Get-Acl -LiteralPath $terms).Sddl
    icacls $terms
    $seen = "$env:TEMP\seen.txt"
    foreach ($more in @(), @("/machine:$($env:PROCESSOR_ARCHITECTURE.ToLower())")) {
        Remove-Item $seen -ErrorAction Ignore
        "runas $more"
        runas /trustlevel:0x20000 @more "cmd /c whoami /groups > `"$env:TEMP\who.txt`" & copy /y `"$terms`" `"$seen`" > `"$env:TEMP\said.txt`" 2>&1"
        Start-Sleep 3
        "copied: $((Get-Item $seen -ErrorAction Ignore).Length) of $((Get-Item -LiteralPath $terms).Length) bytes"
        Get-Content "$env:TEMP\said.txt" -ErrorAction Ignore
        Get-Content "$env:TEMP\who.txt" -ErrorAction Ignore | Where-Object { $_ -match 'Admin|Users|Mandatory' }
        Remove-Item "$env:TEMP\said.txt", "$env:TEMP\who.txt" -ErrorAction Ignore
    }
} catch { "NOTE    $_" }

"`nRemoving it"
if ($last = App) { $null = $last.CloseMainWindow(); Check 'it closes' $last.WaitForExit(5000) }
Get-ChildItem $own -Recurse -File -Force -ErrorAction Ignore | ForEach-Object { "        $($_.FullName) $($_.Length)" }
Get-ChildItem "$env:LOCALAPPDATA\simple_video_editor" -Recurse -ErrorAction Ignore | ForEach-Object { "        NOT IN ITS OWN PLACE $($_.FullName)" }
$notes = Get-ChildItem $own -Recurse -Filter problems.txt -ErrorAction Ignore
Check 'it noted no problems' (!$notes)
if ($notes) { $notes | Get-Content }
Remove-AppxPackage $package.PackageFullName
Check 'it can be removed' (!(Get-AppxPackage | Where-Object Publisher -EQ $trusted.Subject))
"        its own folder is gone: $(!(Test-Path $own))"
Remove-Item "Cert:\LocalMachine\TrustedPeople\$($trusted.Thumbprint)"
if ($failed) {
    "`n$failed checks failed. What Windows has to say:"
    foreach ($log in 'Application', 'Microsoft-Windows-TWinUI/Operational', 'Microsoft-Windows-AppXDeploymentServer/Operational') {
        Get-WinEvent -FilterHashtable @{ LogName = $log; Level = 1, 2; StartTime = $began } -MaxEvents 5 -ErrorAction Ignore | Format-List TimeCreated, ProviderName, Message
    }
    exit 1
}
