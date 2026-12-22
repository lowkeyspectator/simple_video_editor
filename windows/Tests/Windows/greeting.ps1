# Opens the finished zip the way a person does after downloading it, and takes pictures of what Windows says about it.
# Only for GitHub's throwaway machines, after package.ps1.
if ($env:GITHUB_ACTIONS -ne 'true') { exit 1 }
$pictures = New-Item -ItemType Directory -Force windows\artifacts\greeting
Add-Type -AssemblyName System.Drawing, System.Windows.Forms
function Picture($name) {
    $area = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $picture = [System.Drawing.Bitmap]::new($area.Width, $area.Height)
    [System.Drawing.Graphics]::FromImage($picture).CopyFromScreen($area.Location, [System.Drawing.Point]::Empty, $area.Size)
    $picture.Save("$pictures\$name.png")
}
'Settings: ' + (Get-ItemProperty HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer).SmartScreenEnabled
Get-ItemProperty HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System | Format-List EnableLUA, ConsentPromptBehaviorAdmin, EnableSmartScreen
Get-ItemProperty HKLM:\SYSTEM\CurrentControlSet\Control\CI\Policy -ErrorAction Ignore | Format-List VerifiedAndReputablePolicyState

# The mark a browser leaves on a download. Explorer passes it on to what it unpacks.
$zip = Get-Item windows\artifacts\package\*.zip
Set-Content $zip.FullName -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3`r`nHostUrl=https://github.com/"
$to = New-Item -ItemType Directory -Force (Join-Path $env:TEMP "unpacked-$(Get-Random)")
$shell = New-Object -ComObject Shell.Application
$shell.Namespace($to.FullName).CopyHere($shell.Namespace($zip.FullName).Items(), 0x14)
$exe = "$to\simple_video_editor\simple_video_editor.exe"
for ($i = 0; $i -lt 60 -and !(Test-Path $exe); $i++) { Start-Sleep 1 }
Start-Sleep 5
'Mark on the program: ' + ((Get-Content $exe -Stream Zone.Identifier -ErrorAction Ignore) -join ' ')

Picture 'before'
$env:SIMPLE_VIDEO_EDITOR_HOME = "$to\home"
$shell.ShellExecute($exe)
foreach ($seconds in 4, 8) {
    Start-Sleep $seconds
    Picture "after-$seconds"
    Get-Process | Where-Object MainWindowTitle | ForEach-Object { "  $($_.ProcessName): $($_.MainWindowTitle)" }
}
