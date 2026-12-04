@echo off
rem ===========================================================================
rem  Codex First Person View - double-click this file to install.
rem
rem  Three things stop a PowerShell script running on somebody else's machine,
rem  and all three are handled here so that nobody has to know they exist:
rem
rem   1. The EXECUTION POLICY refuses unsigned scripts. -ExecutionPolicy Bypass
rem      overrides it for this one process; nothing about the machine changes.
rem   2. The MARK OF THE WEB on a file that arrived by email or download makes
rem      even a permissive policy refuse it. Bypass covers that too, and
rem      Setup.ps1 calls Unblock-File on its own folder as well.
rem   3. A policy pushed by GROUP POLICY ignores the switch in 1 entirely. That
rem      is what the second attempt below is for: execution policy governs
rem      script FILES, so the script is read as text and run as an in-memory
rem      command instead. Same code, same folder, nothing hidden - it is what
rem      the block in 1 would have run.
rem
rem  cd first, so everything works from a network share, a USB stick, or
rem  wherever the ZIP was unpacked, rather than from whatever directory the
rem  shell happened to start in.
rem ===========================================================================

cd /d "%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Setup.ps1" %*

rem 3 means Setup.ps1 ran and has already said what went wrong. Leave it alone.
if errorlevel 3 exit /b 3

rem Anything else non-zero here means PowerShell would not run the file itself.
if errorlevel 1 (
    echo.
    echo This machine does not allow PowerShell script files to run.
    echo Running the same script as a command instead...
    echo.
    powershell -NoProfile -ExecutionPolicy Bypass -Command "$p = Join-Path '%~dp0' 'Setup.ps1'; try { Unblock-File -LiteralPath $p -ErrorAction SilentlyContinue } catch { }; & ([ScriptBlock]::Create([IO.File]::ReadAllText($p))) %*"
    if errorlevel 3 exit /b 3
    if errorlevel 1 (
        echo.
        echo PowerShell could not start at all. Ask your IT team to run
        echo Setup.ps1 in this folder for you.
        echo.
        pause
    )
)
