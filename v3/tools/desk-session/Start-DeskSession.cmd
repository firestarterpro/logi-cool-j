@echo off
rem Opens the Logi Cool J desk session runner in its own PowerShell window. Default mode: Setup.
start "Logi Cool J desk session" powershell.exe -NoExit -NoProfile -ExecutionPolicy Bypass -File "%~dp0Start-DeskSession.ps1" %*
