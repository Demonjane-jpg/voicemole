param([string]$Executable)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
if ([string]::IsNullOrWhiteSpace($Executable)) { $Executable = Join-Path $projectRoot 'artifacts/app/Voicemole.exe' }
if (-not (Test-Path -LiteralPath $executable)) { throw 'Publish the app with scripts/build.ps1 -Publish first.' }
$themeQaRoot = Join-Path $projectRoot 'artifacts/theme-qa'
New-Item -ItemType Directory -Force -Path (Join-Path $themeQaRoot 'workers') | Out-Null
Set-Content -LiteralPath (Join-Path $themeQaRoot 'theme-qa.marker') -Value 'Isolated theme UI checks'
$previousReport=Join-Path $themeQaRoot 'artifacts/theme-checks.json'
if(Test-Path -LiteralPath $previousReport) { Remove-Item -LiteralPath $previousReport }
$previousVoicemoleRoot = $env:VOICEMOLE_ROOT
try {
 $env:VOICEMOLE_ROOT = $themeQaRoot
 $themeTestProcess = Start-Process -FilePath $executable -ArgumentList '--theme-test' -WindowStyle Hidden -PassThru
 if (-not $themeTestProcess.WaitForExit(30000)) { $themeTestProcess.Kill(); throw 'Theme checks timed out.' }
 if ($themeTestProcess.ExitCode -ne 0) { throw "Theme check process exited with code $($themeTestProcess.ExitCode)." }
 $report = Get-Content -LiteralPath (Join-Path $themeQaRoot 'artifacts/theme-checks.json') -Raw | ConvertFrom-Json
 if (-not $report.passed) { throw 'A theme UI check failed. Inspect artifacts/theme-qa/artifacts/theme-checks.json.' }
 $themeCheckCount = @($report.checks.PSObject.Properties).Count
 Write-Host "$themeCheckCount theme UI checks passed. Test preferences stayed in the isolated QA workspace."
} finally { $env:VOICEMOLE_ROOT = $previousVoicemoleRoot }
