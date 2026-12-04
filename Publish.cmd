@echo off
rem Codex First Person View - the same thing as "Publish setup package.cmd",
rem under a name with no spaces in it.
rem
rem WHY BOTH EXIST. The spaced name is the one to double-click: it says what it
rem does in the folder listing, which is what somebody opening this folder for
rem the first time needs. But a name with spaces has to be quoted and called
rem with & at a PowerShell prompt, and
rem
rem     .\Publish setup package.cmd
rem
rem fails there with "the term '.\Publish' is not recognized" - PowerShell reads
rem the space as the end of the command. This alias is the name you can type.
rem
rem It build the plugin and pack the installer to send to other people.

cd /d "%~dp0"
call "%~dp0Publish setup package.cmd" %*
