param([switch]$RealResearch, [string]$Executable)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
if ([string]::IsNullOrWhiteSpace($Executable)) { $Executable = Join-Path $projectRoot 'artifacts/app/Voicemole.exe' }
$featureQaRoot = Join-Path $projectRoot 'artifacts/feature-qa'
New-Item -ItemType Directory -Force -Path (Join-Path $featureQaRoot 'workers') | Out-Null
Set-Content -LiteralPath (Join-Path $featureQaRoot 'feature-qa.marker') -Value 'Isolated feature UI audit'
$previousReport=Join-Path $featureQaRoot 'artifacts/feature-checks.json'
if(Test-Path -LiteralPath $previousReport) { Remove-Item -LiteralPath $previousReport }
# Each audit gets a fresh library; preserve unrelated test files and diagnostics.
$featureData = Join-Path $featureQaRoot 'data'
foreach ($name in @('voices.json','settings.json')) {
 $file = Join-Path $featureData $name
 if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file }
}
$previousRoot = $env:VOICEMOLE_ROOT
try {
 $env:VOICEMOLE_ROOT = $featureQaRoot
 $arguments = @('--feature-test')
 if ($RealResearch) { $arguments += '--feature-test-real-research' }
 $process = Start-Process -FilePath $Executable -ArgumentList $arguments -WindowStyle Hidden -PassThru
 if (-not $process.WaitForExit(90000)) { $process.Kill(); throw 'Feature UI checks timed out.' }
 if ($process.ExitCode -ne 0) { throw "Feature UI checks exited with code $($process.ExitCode)." }
 $report = Get-Content -LiteralPath (Join-Path $featureQaRoot 'artifacts/feature-checks.json') -Raw | ConvertFrom-Json
 if (-not $report.passed) { throw "Feature check failed: $($report.failure)" }
 Write-Host "$(@($report.checks.PSObject.Properties).Count) UI feature checks passed; $($report.exercised_buttons.Count) button actions exercised. Read report boundaries before treating handoff checks as backend/hardware tests."
} finally { $env:VOICEMOLE_ROOT = $previousRoot }
