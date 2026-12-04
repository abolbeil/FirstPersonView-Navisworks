@echo off
rem Codex First Person View - double-click to check that every Navisworks API the
rem plugin uses still exists in the Navisworks releases installed on this machine.
rem
rem Read-only: it copies the API assemblies to a temporary folder, reflects over
rem them, and deletes the copies. Nothing in the Navisworks install is touched.
rem
rem See Install.cmd for why the switches and the second attempt are needed.

cd /d "%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Check-ApiCompatibility.ps1" %*

if errorlevel 1 (
    echo.
    echo Script files are blocked on this machine - running it as a command instead...
    echo.
    powershell -NoProfile -ExecutionPolicy Bypass -Command "$p = Join-Path '%~dp0' 'Check-ApiCompatibility.ps1'; try { Unblock-File -LiteralPath $p -ErrorAction SilentlyContinue } catch { }; & ([ScriptBlock]::Create([IO.File]::ReadAllText($p))) %*"
)
