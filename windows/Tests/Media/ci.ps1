# Run by GitHub on a Windows machine, from the repository's root. The test videos are in .\videos.
$ErrorActionPreference = 'Stop'
dotnet build windows/Media -c Release
if ($LASTEXITCODE) { exit $LASTEXITCODE }
