@echo off
rem Codex First Person View - double-click this file to remove the plugin.
rem See Install.cmd for why the switches and the second attempt are needed.

cd /d "%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Uninstall.ps1" %*

if errorlevel 3 exit /b 3

if errorlevel 1 (
    echo.
    echo This machine does not allow PowerShell script files to run.
    echo Running the same script as a command instead...
    echo.
    powershell -NoProfile -ExecutionPolicy Bypass -Command "$p = Join-Path '%~dp0' 'Uninstall.ps1'; try { Unblock-File -LiteralPath $p -ErrorAction SilentlyContinue } catch { }; & ([ScriptBlock]::Create([IO.File]::ReadAllText($p))) %*"
    if errorlevel 3 exit /b 3
    if errorlevel 1 (
        echo.
        echo PowerShell could not start at all.
        echo.
        pause
    )
)
