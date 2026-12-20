@echo off
setlocal
set "PS_EXE=%~dp0.tools\powershell-7.7.1\pwsh.exe"
if exist "%PS_EXE%" goto run
where pwsh.exe >nul 2>&1
if errorlevel 1 (
    echo PowerShell 7 is required. Install pwsh or use the portable SDK in .tools.
    exit /b 1
)
set "PS_EXE=pwsh.exe"
:run
"%PS_EXE%" -NoProfile -File "%~dp0infra\start-demo.ps1" %*
exit /b %errorlevel%
