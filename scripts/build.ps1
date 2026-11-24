param([switch]$Publish,[string]$ExecutableName='Voicemole.exe')
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
Set-Location -LiteralPath $projectRoot
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.runtime/dotnet-home'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:MSBuildEnableWorkloadResolver = 'false'
$env:NUGET_PACKAGES = Join-Path $projectRoot '.runtime/nuget'
dotnet build src/Voicemole.App/Voicemole.App.csproj -c Release --disable-build-servers -p:UseSharedCompilation=false -m:1
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
if ($Publish) {
 if ([System.IO.Path]::GetFileName($ExecutableName) -ne $ExecutableName -or -not $ExecutableName.EndsWith('.exe',[System.StringComparison]::OrdinalIgnoreCase)) { throw 'ExecutableName must be a filename ending in .exe.' }
 dotnet publish src/Voicemole.App/Voicemole.App.csproj -c Release -r win-x64 --self-contained true -o artifacts/app --disable-build-servers -p:UseSharedCompilation=false -m:1
 if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
 dotnet publish src/Voicemole.App/Voicemole.App.csproj -c Release -r win-x64 --self-contained true -o artifacts/single-file --disable-build-servers -p:UseSharedCompilation=false -m:1 -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false
 if ($LASTEXITCODE -ne 0) { throw 'Single-file executable publish failed.' }
 $publishedExe = Join-Path $projectRoot 'artifacts/single-file/Voicemole.exe'
 try {
  Copy-Item -LiteralPath $publishedExe -Destination (Join-Path $projectRoot $ExecutableName) -Force
  Write-Host "Single-file Windows executable: $ExecutableName"
 } catch [System.IO.IOException] {
  $alternateExe = Join-Path $projectRoot 'Voicemole-Updated.exe'
  Copy-Item -LiteralPath $publishedExe -Destination $alternateExe -Force
  Write-Warning "$ExecutableName is locked by a running process. The fresh build is available as Voicemole-Updated.exe."
 }
}
