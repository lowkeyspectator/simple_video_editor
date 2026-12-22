# Makes the file to upload to the Microsoft Store: one bundle with the app for both kinds of processor, from the zips
# that package.ps1 made on both. The Store signs it. Needs nothing but the Windows SDK. Run it from the repository's folder
# with the folder the zips are in.
# With -Test it also makes a copy to try out. Windows wants a signature it trusts before it installs a package, so that
# copy is signed with a certificate that is made here and thrown away right after.
# The three names come from Partner Center. Passed in from outside, they needn't be in this public repository.
param($Zips, [switch]$Test, $Name = $env:STORE_NAME, $Publisher = $env:STORE_PUBLISHER, $PublisherName = $env:STORE_PUBLISHER_NAME)
$ErrorActionPreference = 'Stop'
$store = "$PWD\windows\Store"
$out = "$PWD\windows\artifacts\store"
$work = "$out\work"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
$null = New-Item -ItemType Directory "$work\bundle"

# The newest SDK that has MakePri, which not every one does.
$tools = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\10.*\x64\makepri.exe" |
    Sort-Object { [version]$_.Directory.Parent.Name } | Select-Object -Last 1 -ExpandProperty DirectoryName
if (!$tools) { throw 'This needs the Windows SDK, with MakePri.' }
function Run($tool) {
    $said = & "$tools\$tool.exe" $args
    if ($LASTEXITCODE) { throw "$tool failed ($LASTEXITCODE):`n$($said -join "`n")" }
}

# Everything a .pri file lists, without the name of the list itself.
function Listed($pri) {
    Run makepri dump /if $pri /of "$work\listed.xml" /o
    [regex]::Matches([IO.File]::ReadAllText("$work\listed.xml"), 'uri="ms-resource://[^/"]*/([^"]+)"') | ForEach-Object { $_.Groups[1].Value }
}

# How MakePri reads a folder. The part that is taken out would put some languages and sizes into packages of their own.
Run makepri createconfig /cf "$work\index.xml" /dq lang-en-US /pv 10.0.0 /o
$index = New-Object xml
$index.Load("$work\index.xml")
foreach ($part in @($index.SelectNodes('/resources/packaging'))) { $null = $part.ParentNode.RemoveChild($part) }
$index.Save("$work\index.xml")

$both = @(foreach ($arch in 'x64', 'arm64') { Get-Item "$Zips\simple_video_editor-*-windows-$arch.zip" })
$version = @($both.Name -replace '^simple_video_editor-(.+)-windows-.*', '$1' | Select-Object -Unique)
if ($both.Count -ne 2 -or $version.Count -ne 1) { throw "This needs a zip for x64 and one for arm64, of the same version. Found: $($both.Name -join ', ')" }
# Always four numbers, and the last one has to be 0: the Store keeps it for itself.
$full = (($version.Split('.') + '0', '0')[0..2] + '0') -join '.'

foreach ($zip in $both) {
    $arch = $zip.BaseName -replace '.*-'
    $app = "$work\$arch"
    Expand-Archive $zip.FullName "$work\unpacked"
    Move-Item "$work\unpacked\simple_video_editor" $app
    Copy-Item "$store\Logos" $app -Recurse

    $manifest = New-Object xml
    $manifest.Load("$store\AppxManifest.xml")
    $identity = $manifest.Package.Identity
    if ($Name) { $identity.SetAttribute('Name', $Name) }
    if ($Publisher) { $identity.SetAttribute('Publisher', $Publisher) }
    if ($PublisherName) { $manifest.Package.Properties.PublisherDisplayName = $PublisherName }
    $identity.SetAttribute('Version', $full)
    $identity.SetAttribute('ProcessorArchitecture', $arch)
    $manifest.Save("$app\AppxManifest.xml")

    # Windows finds the sizes of a logo in resources.pri. As soon as there is one, XAML looks for its pages there too, and
    # no longer in the app's own .pri file. So it has to list both.
    $listing = "$work\$arch-listing"
    $null = New-Item -ItemType Directory $listing
    Copy-Item "$app\simple_video_editor.pri", "$store\Logos" $listing -Recurse
    Run makepri new /pr $listing /cf "$work\index.xml" /mn "$app\AppxManifest.xml" /of "$app\resources.pri" /o
    $needed = @(Listed "$app\simple_video_editor.pri")
    $needed += $manifest.SelectNodes("//@*[contains(., '.png')] | //text()[contains(., '.png')]") | ForEach-Object { 'Files/' + $_.Value.Replace('\', '/') }
    $listed = @(Listed "$app\resources.pri")
    $lost = @($needed | Where-Object { $listed -notcontains $_ })
    if ($lost) { throw "resources.pri lacks $($lost.Count) of $($needed.Count): $(($lost | Select-Object -First 10) -join ', ')" }

    # /l because the manifest names every logo without its size, and there is no file with that name. The check above has
    # made sure of them.
    Run makeappx pack /o /l /d $app /p "$work\bundle\simple_video_editor-$arch.msix"
}

$bundle = "$out\simple_video_editor-$version-windows-store.msixbundle"
Run makeappx bundle /o /bv $full /d "$work\bundle" /p $bundle
'{0}: version {1}, {2:0.0} MB' -f (Split-Path $bundle -Leaf), $full, ((Get-Item $bundle).Length / 1MB)
$given = $identity.GetAttribute('Name'), $identity.GetAttribute('Publisher'), $manifest.Package.Properties.PublisherDisplayName
if ($given -match 'PLACEHOLDER') { 'The Store will not take it yet, because the names from Partner Center are still missing.' }

if ($Test) {
    $null = New-Item -ItemType Directory "$out\test"
    Copy-Item $bundle "$out\test\simple_video_editor.msixbundle"
    # Windows compares the certificate's name with the publisher in the manifest.
    $signer = New-SelfSignedCertificate -Type Custom -Subject $identity.GetAttribute('Publisher') -KeyUsage DigitalSignature `
        -TextExtension '2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}' -NotAfter (Get-Date).AddDays(1) -CertStoreLocation Cert:\CurrentUser\My
    try {
        Run signtool sign /fd SHA256 /sha1 $signer.Thumbprint "$out\test\simple_video_editor.msixbundle"
        # Only the public half stays, for a PC that is told to trust it.
        [IO.File]::WriteAllBytes("$out\test\simple_video_editor.cer", $signer.RawData)
    } finally { Remove-Item "Cert:\CurrentUser\My\$($signer.Thumbprint)" -DeleteKey }
}
Remove-Item $work -Recurse -Force
