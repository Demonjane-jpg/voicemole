@echo off
set "VOICEMOLE_ROOT=%~dp0"
cd /d "%~dp0"
if exist "%~dp0Voicemole-Updated.exe" (
 start "" "%~dp0Voicemole-Updated.exe"
) else if exist "%~dp0Voicemole.exe" (
 start "" "%~dp0Voicemole.exe"
) else if exist "%~dp0artifacts\app\Voicemole.exe" (
 start "" "%~dp0artifacts\app\Voicemole.exe"
) else if exist "%~dp0src\Voicemole.App\bin\Release\net10.0-windows\Voicemole.exe" (
 start "" "%~dp0src\Voicemole.App\bin\Release\net10.0-windows\Voicemole.exe"
) else (
 powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\build.ps1"
 if errorlevel 1 exit /b 1
 start "" "%~dp0src\Voicemole.App\bin\Release\net10.0-windows\Voicemole.exe"
)
