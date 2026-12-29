@echo off
call "%~dp0..\NativeToolchain.cmd" || exit /b 1
cd /d "%~dp0..\obj\FsrCheck"
if /i "%~1"=="focus" if exist SodiumStreamlineHost.dll (
    cl /nologo /EHsc /std:c++20 /MT /O2 /DNOMINMAX ..\..\DlssG\TestDiscovery.cpp /Fe:TestDiscovery.exe || exit /b 1
    .\TestDiscovery.exe SodiumStreamlineHost.dll || exit /b 1
    cl /nologo /EHsc /std:c++20 /MT /O2 /DNOMINMAX /I"..\sl-probe\include" ..\..\DlssG\TestBinding.cpp /Fe:TestBinding.exe dxgi.lib || exit /b 1
    .\TestBinding.exe || exit /b 1
)
set opts=/nologo /O2 /MT /std:c++20 /EHsc /D_WINDOWS /DNOMINMAX /I"FFXIVRender-b75ffba246beb16d9c8d3abdb944d2c2fb92560f\external\fsr"
pwsh.exe -NoProfile -File "%~dp0..\XeMfg\Prepare.ps1" || exit /b 1
set opts=%opts% /DSODIUM_XEMFG /I"..\XeMfg\src" /I"..\XeSS\inc\xess_fg" /I"..\XeSS\inc\xell" /I"..\sl-probe\include"
if /i "%~1"=="focus" set opts=%opts% /DSODIUM_DLSSG
set mfg=..\..\XeMfg\Port.cpp ..\XeMfg\src\xess\host_unlock.cpp bcrypt.lib
set libs=d3d12.lib d3d11.lib d3dcompiler.lib dxgi.lib dxguid.lib user32.lib
cl %opts% /DXE_TEST ..\..\FsrCheck\Combo.cpp ..\..\Xe\Xe.cpp %mfg% /Fe:Combo.exe %libs% || exit /b 1
.\Combo.exe %1
exit /b %errorlevel%
