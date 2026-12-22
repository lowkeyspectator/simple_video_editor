# Opens the installer the way a person does after downloading it, and takes pictures of what Windows says about it.
# Needs the folder with the installer.
param($From)
$ErrorActionPreference = 'Stop'
. $PSScriptRoot\desk.ps1
[Desk]::Limit(150)
"SmartScreen for apps: $((Get-ItemProperty HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer).SmartScreenEnabled)"
"SmartScreen by policy: $((Get-ItemProperty HKLM:\SOFTWARE\Policies\Microsoft\Windows\System -ErrorAction Ignore).EnableSmartScreen)"
"Smart App Control (0 off, 1 on, 2 evaluating): $((Get-ItemProperty HKLM:\SYSTEM\CurrentControlSet\Control\CI\Policy -ErrorAction Ignore).VerifiedAndReputablePolicyState)"
"User Account Control: $((Get-ItemProperty HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System).EnableLUA)"

# The mark that a browser leaves on a download
$setup = Get-ChildItem $From -Recurse -Filter *-setup.exe | Select-Object -First 1
$downloads = New-Item -ItemType Directory -Force "$env:USERPROFILE\Downloads"
$setup = Copy-Item $setup.FullName $downloads -PassThru
Set-Content $setup.FullName -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3`r`nHostUrl=https://github.com/"
"Mark: $((Get-Content $setup.FullName -Stream Zone.Identifier) -join ' ')"

# Explorer opens it, so that a question from Windows doesn't hold this up.
$before = [Desk]::Windows().Handle
Start-Process explorer.exe "`"$($setup.FullName)`""
foreach ($second in 4, 8, 14) {
    Start-Sleep $(if ($second -eq 14) { 6 } else { 4 })
    "After $second s:"
    $new = [Desk]::Windows() | Where-Object Handle -NotIn $before
    $new | ForEach-Object { "  $_" }
    Save-Picture "greeting-$second"
}
foreach ($window in $new) {
    "What $window says:"
    [Windows.Automation.AutomationElement]::FromHandle($window.Handle).FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition) |
        ForEach-Object { "  $($_.Current.ControlType.ProgrammaticName) $($_.Current.Name)" } | Select-Object -First 40
    if (Find-Part $window 'More info') {
        try { Invoke-Click $window 'More info' | Out-Null } catch { "  $_" }
        Start-Sleep 2
        Save-Picture 'greeting-more'
    }
}
