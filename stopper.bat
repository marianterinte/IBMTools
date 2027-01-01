@echo off
setlocal DisableDelayedExpansion
call "%~dp0starter.bat" -Stop %*
exit /b %ERRORLEVEL%
