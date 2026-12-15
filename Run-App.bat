@echo off
set "VTMC_APP=%~dp0publish\portable\VTMediaConvert.exe"
if not exist "%VTMC_APP%" (
    echo Ban Portable chua duoc build. Hay chay installer\build_installer.ps1.
    pause
    exit /b 1
)
start "" /D "%~dp0publish\portable" "%VTMC_APP%"
