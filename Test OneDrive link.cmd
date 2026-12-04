@echo off
rem Codex First Person View - double-click to find out whether a program can
rem download the installer from your OneDrive share.
rem
rem It downloads to your temp folder, reports what it got, and deletes it.
rem Nothing is uploaded, nothing is installed, no sign-in is needed.
rem
rem See Install.cmd for why the switches and the second attempt are needed.

cd /d "%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -Command "$p = Join-Path '%~dp0' 'Test-OneDriveLink.ps1'; try { Unblock-File -LiteralPath $p -ErrorAction SilentlyContinue } catch { }; & ([ScriptBlock]::Create([IO.File]::ReadAllText($p))); Write-Host ''; Read-Host '  Press Enter to close' | Out-Null"

if errorlevel 1 (
    echo.
    echo PowerShell could not start.
    echo.
    pause
)
