param([string]$Executable)
$ErrorActionPreference='Stop'
$projectRoot=Split-Path $PSScriptRoot -Parent
if([string]::IsNullOrWhiteSpace($Executable)) { $Executable=Join-Path $projectRoot 'artifacts/app/Voicemole.exe' }
$qaRoot=Join-Path $projectRoot 'artifacts/live-workflow-qa'
New-Item -ItemType Directory -Force -Path $qaRoot | Out-Null
Set-Content -LiteralPath (Join-Path $qaRoot 'live-qa.marker') -Value 'Isolated real live audio workflow test'
Copy-Item -LiteralPath (Join-Path $projectRoot 'workers') -Destination $qaRoot -Recurse -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'artifacts/fixtures/reference.wav') -Destination (Join-Path $qaRoot 'reference.wav') -Force
$runtimeLink=Join-Path $qaRoot '.runtime'
if(-not(Test-Path -LiteralPath $runtimeLink)) { New-Item -ItemType Junction -Path $runtimeLink -Target (Join-Path $projectRoot '.runtime') | Out-Null }
$previousRoot=$env:VOICEMOLE_ROOT
try {
 $env:VOICEMOLE_ROOT=$qaRoot
 $process=Start-Process -FilePath $Executable -ArgumentList '--live-workflow-test' -WindowStyle Hidden -PassThru -RedirectStandardError (Join-Path $qaRoot 'stderr.log')
 $null=$process.Handle
 if(-not $process.WaitForExit(240000)) { $process.Kill();throw 'Live audio workflow timed out. Inspect isolated logs.' }
 $process.WaitForExit()
 $process.Refresh()
 @{exit_code=$process.ExitCode;has_exited=$process.HasExited} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $qaRoot 'process-exit.json')
 if($process.ExitCode -ne 0) { throw ("Live process failed ($($process.ExitCode)): "+(Get-Content -LiteralPath (Join-Path $qaRoot 'stderr.log') -Raw)) }
 $report=Get-Content -LiteralPath (Join-Path $qaRoot 'artifacts/live-workflow.json') -Raw | ConvertFrom-Json
 if(-not $report.passed) { throw $report.failure }
 Write-Host "$(@($report.checks.PSObject.Properties).Count) real live workflow checks passed. Human listening remains unverified."
} finally { $env:VOICEMOLE_ROOT=$previousRoot }
