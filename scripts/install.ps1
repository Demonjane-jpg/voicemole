param([switch]$DesktopShortcut)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
& (Join-Path $PSScriptRoot 'build.ps1') -Publish
if ($DesktopShortcut) {
 $shell = New-Object -ComObject WScript.Shell
 $shortcut = $shell.CreateShortcut((Join-Path ([Environment]::GetFolderPath('Desktop')) 'Voicemole.lnk'))
 $shortcut.TargetPath = Join-Path $projectRoot 'Start-Voicemole.cmd'
 $shortcut.WorkingDirectory = $projectRoot
 $shortcut.Save()
}
Write-Host "Installed in $projectRoot. Run Start-Voicemole.cmd. Your library stays in data/."
