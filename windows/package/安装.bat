@echo off
rem TaskDeck install: runs install.ps1 next to this file with 64-bit PowerShell. No admin rights needed.
set "PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if exist "%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe" set "PS=%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe"
if not exist "%~dp0install.ps1" (
  "%PS%" -NoProfile -EncodedCommand WwBDAG8AbgBzAG8AbABlAF0AOgA6AE8AdQB0AHAAdQB0AEUAbgBjAG8AZABpAG4AZwA9AFsAVABlAHgAdAAuAEUAbgBjAG8AZABpAG4AZwBdADoAOgBVAFQARgA4ADsAIABXAHIAaQB0AGUALQBPAHUAdABwAHUAdAAgACcAoWx+YjBSiVvFiBqBLGcCMPeLSFGKYnRlKk6LUyl/BVPjiYtTCP/zUy6VIACSISAAaFHokOOJi1Mpfwn/DP+NUcxT+1HjiYtT+lFlZ4R2JwA=
  pause
  exit /b 1
)
"%PS%" -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
pause
