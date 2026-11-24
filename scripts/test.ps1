$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
Set-Location -LiteralPath $projectRoot
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.runtime/dotnet-home'
$env:MSBuildEnableWorkloadResolver = 'false'
$env:NUGET_PACKAGES = Join-Path $projectRoot '.runtime/nuget'
dotnet build tests/Voicemole.SelfTest/Voicemole.SelfTest.csproj -c Release --disable-build-servers -p:UseSharedCompilation=false -m:1
if ($LASTEXITCODE -ne 0) { throw 'Native self-test build failed.' }
& 'tests/Voicemole.SelfTest/bin/Release/net10.0-windows/Voicemole.SelfTest.exe' --integration
if ($LASTEXITCODE -ne 0) { throw 'Native self-tests failed.' }
dotnet build tests/Voicemole.AudioTests/Voicemole.AudioTests.csproj -c Release -o artifacts/audio-tests/unit-runner --disable-build-servers -p:UseSharedCompilation=false -m:1
if ($LASTEXITCODE -ne 0) { throw 'Audio behavior test build failed.' }
& 'artifacts/audio-tests/unit-runner/Voicemole.AudioTests.exe'
if ($LASTEXITCODE -ne 0) { throw 'Audio behavior tests failed.' }
$pytestBase = Join-Path ([System.IO.Path]::GetTempPath()) ('vm-tests-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
Write-Host "Isolated Python test files: $pytestBase"
& '.runtime/tools/Scripts/python.exe' -m pytest tests/test_workers.py tests/test_reference_import.py tests/test_import_training_recovery.py tests/test_live_session.py tests/test_stage2.py tests/test_improvement.py tests/test_relocation.py -q --basetemp $pytestBase
if ($LASTEXITCODE -ne 0) { throw 'Python tests failed.' }
if (Test-Path -LiteralPath '.runtime/tts/Scripts/python.exe') {
 & '.runtime/tts/Scripts/python.exe' tests/test_training_losses.py
 if ($LASTEXITCODE -ne 0) { throw 'Training alignment checks failed.' }
 & '.runtime/tts/Scripts/python.exe' tests/test_checkpoint_recovery.py
 if ($LASTEXITCODE -ne 0) { throw 'Checkpoint recovery checks failed.' }
}
