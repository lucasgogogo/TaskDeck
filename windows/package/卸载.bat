@echo off
rem TaskDeck uninstall: copies uninstall.ps1 to TEMP and runs it there in a new window, because this folder will be deleted.
set "PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if exist "%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe" set "PS=%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe"
copy /y "%~dp0uninstall.ps1" "%TEMP%\TaskDeck-uninstall.ps1" >nul
start "TaskDeck" /D "%TEMP%" "%PS%" -NoProfile -ExecutionPolicy Bypass -File "%TEMP%\TaskDeck-uninstall.ps1" -Target "%~dp0." -Pause %*
exit /b
