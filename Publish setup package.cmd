@echo off
rem Codex First Person View - double-click to build the plugin and pack the
rem installer ZIP to send to other people.
rem
rem Needs the .NET SDK, so this is the developer's button, not the user's.
rem Produces dist\Codex-FirstPersonView-<version>-Setup.zip
rem See Install.cmd for why the switches and the second attempt are needed.

cd /d "%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Publish-Setup.ps1" %*

if errorlevel 1 (
    echo.
    echo Script files are blocked on this machine - running it as a command instead...
    echo.
    powershell -NoProfile -ExecutionPolicy Bypass -Command "$p = Join-Path '%~dp0' 'Publish-Setup.ps1'; try { Unblock-File -LiteralPath $p -ErrorAction SilentlyContinue } catch { }; & ([ScriptBlock]::Create([IO.File]::ReadAllText($p))) %*"
)

echo.
pause
