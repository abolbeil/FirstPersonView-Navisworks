@echo off
rem Codex First Person View - double-click to see which of the plugin's keys
rem Navisworks already uses for something else.
rem
rem This reads Navisworks' own shortcut table and changes nothing. To actually
rem change a key, open the panel in Navisworks, press "Keys & conflicts", and
rem either reassign one yourself or press Auto assign.
rem
rem See Install.cmd for why the switches and the second attempt are needed.

cd /d "%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -Command "$p = Join-Path '%~dp0' 'Check-KeyConflicts.ps1'; try { Unblock-File -LiteralPath $p -ErrorAction SilentlyContinue } catch { }; & ([ScriptBlock]::Create([IO.File]::ReadAllText($p))); Write-Host ''; Read-Host '  Press Enter to close' | Out-Null"

if errorlevel 1 (
    echo.
    echo PowerShell could not start.
    echo.
    pause
)
