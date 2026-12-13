@echo off
if defined VCToolsInstallDir if /i "%VSCMD_ARG_TGT_ARCH%"=="x64" exit /b 0
set "sodiumVS="
for /f "usebackq tokens=*" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "sodiumVS=%%i"
if not defined sodiumVS exit /b 1
call "%sodiumVS%\VC\Auxiliary\Build\vcvars64.bat" >nul
exit /b %errorlevel%
