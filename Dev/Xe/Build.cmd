@echo off
call "%~dp0..\NativeToolchain.cmd" || exit /b 1
cd /d "%~dp0..\obj\XeSS"
set opts=/nologo /O2 /MT /std:c++20 /EHsc /DNOMINMAX
set libs=d3d11.lib d3d12.lib dxgi.lib d3dcompiler.lib user32.lib
if /i "%~1"=="build-only" goto bridge
cl %opts% ..\..\Xe\Test.cpp /Fe:Test.exe %libs% || exit /b 1
:bridge
cl %opts% /LD ..\..\Xe\Xe.cpp /Fe:FpXe.dll %libs% || exit /b 1
if /i "%~1"=="build-only" exit /b 0
.\Test.exe || exit /b 1
.\Test.exe motion || exit /b 1
set SR_RUNTIME=..\FSR\signedbin\amd_fidelityfx_upscaler_dx12.dll
.\Test.exe || exit /b 1
.\Test.exe issue8 || exit /b 1
.\Test.exe presets
