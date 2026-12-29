@echo off
call "%~dp0..\NativeToolchain.cmd" || exit /b 1
cd /d "%~dp0..\obj\FsrCheck"
set opts=/nologo /O2 /MT /std:c++20 /EHsc /D_WINDOWS /DNOMINMAX /I"FFXIVRender-b75ffba246beb16d9c8d3abdb944d2c2fb92560f\external\fsr"
if /i "%~2"=="dlssg" (
    cl /nologo /O2 /MT /std:c++20 /EHsc /D_WINDOWS /DNOMINMAX /I"..\sl-probe\include" /LD ..\..\DlssG\StreamlineHost.cpp /Fe:SodiumStreamlineHost.dll /link /Brepro || exit /b 1
    set opts=%opts% /DSODIUM_DLSSG
)
pwsh.exe -NoProfile -File "%~dp0..\XeMfg\Prepare.ps1" || exit /b 1
set opts=%opts% /DSODIUM_XEMFG /I"..\XeMfg\src" /I"..\XeSS\inc\xess_fg" /I"..\XeSS\inc\xell"
set mfg=..\..\XeMfg\Port.cpp ..\XeMfg\src\xess\host_unlock.cpp bcrypt.lib
set libs=d3d12.lib d3d11.lib d3dcompiler.lib dxgi.lib dxguid.lib user32.lib
if /i "%~1"=="build-only" goto bridge
cl %opts% ..\..\FlipTest\Pair.cpp /Fe:Pair.exe %libs% || exit /b 1
.\Pair.exe || exit /b 1
cl %opts% ..\..\FsrCheck\Smoke.cpp %mfg% /Fe:Smoke.exe %libs% || exit /b 1
.\Smoke.exe || exit /b 1
.\Smoke.exe --tint || exit /b 1
.\Smoke.exe rgb10 || exit /b 1
.\Smoke.exe --issue11 || exit /b 1
cl %opts% ..\..\FsrCheck\ColorSmoke.cpp %mfg% /Fe:ColorSmoke.exe %libs% || exit /b 1
.\ColorSmoke.exe rgb10 fsr || exit /b 1
.\ColorSmoke.exe pq fsr || exit /b 1
.\ColorSmoke.exe sdr fsr --issue4 || exit /b 1
.\ColorSmoke.exe sdr fsr --issue4-padded || exit /b 1
.\ColorSmoke.exe rgb10 fsr --issue5 || exit /b 1
.\ColorSmoke.exe sdr fsr --issue10 || exit /b 1
.\ColorSmoke.exe scrgb fsr || exit /b 1
:bridge
cl %opts% /LD ..\..\FsrCheck\Bridge.cpp %mfg% /Fe:FpFg.dll %libs%

