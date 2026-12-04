@echo off
rem Codex First Person View - double-click this ON A MACHINE THAT HAS THE
rem NAVISWORKS VERSION WE NEED TO BUILD FOR.
rem
rem It copies three Autodesk reference assemblies from your Navisworks folder
rem onto your Desktop and zips them. It installs nothing, changes nothing in
rem Navisworks, and needs no licence beyond the one already on this machine.
rem
rem Send the ZIP back to whoever builds the plugin. They drop it in refs\ and
rem the installer they produce then covers your Navisworks version.
rem
rem See Install.cmd for why the switches and the second attempt are needed.

cd /d "%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -Command "$p = Join-Path '%~dp0' 'Collect-ApiAssemblies.ps1'; try { Unblock-File -LiteralPath $p -ErrorAction SilentlyContinue } catch { }; & ([ScriptBlock]::Create([IO.File]::ReadAllText($p))); Write-Host ''; Read-Host '  Press Enter to close' | Out-Null"

if errorlevel 1 (
    echo.
    echo PowerShell could not start.
    echo.
    pause
)
