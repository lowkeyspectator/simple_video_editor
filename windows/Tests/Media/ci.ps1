# Run by GitHub on a Windows machine, from the repository's root. The test videos are in .\videos.
$ErrorActionPreference = 'Stop'
dotnet run --project windows/Tests/Media -c Release -- .\videos
exit $LASTEXITCODE
