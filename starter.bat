@echo off
setlocal DisableDelayedExpansion
rem Use this checkout's directory, even when called from another drive or through the PATH shim.
pushd "%~dp0" || exit /b 1
set "NoDefaultCurrentDirectoryInExePath=1"
rem No arguments: start the complete local demo. Pass switches only to override it.
set "PS_EXE=%~dp0.tools\powershell-7.7.1\pwsh.exe"
if exist "%PS_EXE%" goto run
set "PS_EXE=%~dp0.local\toolchains\powershell-7.7.1\pwsh.exe"
if exist "%PS_EXE%" goto run
where $PATH:pwsh.exe >nul 2>&1
if errorlevel 1 (
    echo PowerShell 7.4 or later is required. Install pwsh or use a portable build.
    popd
    exit /b 1
)
set "PS_EXE=pwsh.exe"
:run
"%PS_EXE%" -NoProfile -NonInteractive -File "%~dp0infra\start-demo.ps1" %*
set "STARTER_EXIT=%ERRORLEVEL%"
popd
exit /b %STARTER_EXIT%
