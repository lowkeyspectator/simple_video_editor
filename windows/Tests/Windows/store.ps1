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

# How Windows hands a file to an app from the Store, for example when somebody chooses it under "Open with".
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class Hand
{
    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IApplicationActivationManager
    {
        void ActivateApplication();
        void ActivateForFile([MarshalAs(UnmanagedType.LPWStr)] string app, IntPtr files, [MarshalAs(UnmanagedType.LPWStr)] string verb, out uint process);
    }
    [DllImport("shell32", CharSet = CharSet.Unicode, PreserveSig = false)] static extern void SHCreateItemFromParsingName(string path, IntPtr context, in Guid kind, out IntPtr file);
    [DllImport("shell32", PreserveSig = false)] static extern void SHCreateShellItemArrayFromShellItem(IntPtr file, in Guid kind, out IntPtr files);

    public static uint Over(string file, string app)
    {
        SHCreateItemFromParsingName(file, IntPtr.Zero, new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), out var one);
        SHCreateShellItemArrayFromShellItem(one, new Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), out var all);
        var windows = (IApplicationActivationManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("45ba127d-10a8-46ea-8ab7-56ea9078943c")));
        windows.ActivateForFile(app, all, "open", out var process);
        return process;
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

"`nOpening a video with it"
$offered = [Desk]::Offered('.mp4')
$offered | ForEach-Object { "        $_" }
Check '"Open with" offers it for videos' ($offered -match '^simple_video_editor ')
$sample = Get-Item 'windows\App\Tour\videos\Final*.mp4'
$video = Join-Path ([Environment]::GetFolderPath('MyVideos')) $sample.Name
Copy-Item -LiteralPath $sample.FullName $video
"        handed over to process $([Hand]::Over($video, $id)), the open one is $($app.Id)"
$shown = Wait-For { (App).MainWindowTitle -like 'Final*simple_video_editor' } 15
"NOTE    the open window shows that video: $([bool]$shown), its title: $((App).MainWindowTitle)"
Check 'without opening the app twice' (Wait-For { @(Get-Process simple_video_editor).Count -eq 1 -and (App).Id -eq $app.Id } 5)
if ($app) { $null = $app.CloseMainWindow(); Check 'it closes' $app.WaitForExit(5000) }
$null = [Hand]::Over($video, $id)
Check 'closed, it opens and shows that video' (Wait-For { (App).MainWindowTitle -like 'Final*simple_video_editor' } 30)
"        its title: $((App).MainWindowTitle)"

"`nFinding out"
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
    Get-Content "$env:TEMP\said.txt", "$env:TEMP\who.txt" -ErrorAction Ignore
    Remove-Item "$env:TEMP\said.txt", "$env:TEMP\who.txt" -ErrorAction Ignore
}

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
