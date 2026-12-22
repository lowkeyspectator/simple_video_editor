# Run by GitHub on a Windows machine, from the repository's root. The test videos are in .\videos.
$ErrorActionPreference = 'Stop'
dotnet build windows/Media -c Release -p:EmitCompilerGeneratedFiles=true -p:CompilerGeneratedFilesOutputPath="$PWD/generated"
if ($LASTEXITCODE) { exit $LASTEXITCODE }
if ($env:RUNNER_ARCH -eq 'ARM64') {
  Compress-Archive generated/* generated.zip
  '-----BEGIN GENERATED-----'
  [Convert]::ToBase64String([IO.File]::ReadAllBytes("$PWD/generated.zip"), 'InsertLineBreaks')
  '-----END GENERATED-----'
}
