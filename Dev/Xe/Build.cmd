@echo off
call "C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\VC\Auxiliary\Build\vcvars64.bat" >nul
cd /d "%~dp0..\obj\XeSS"
set opts=/nologo /O2 /MT /std:c++20 /EHsc /DNOMINMAX
set libs=d3d11.lib d3d12.lib dxgi.lib d3dcompiler.lib user32.lib
cl %opts% ..\..\Xe\Test.cpp /Fe:Test.exe %libs% || exit /b 1
cl %opts% /LD ..\..\Xe\Xe.cpp /Fe:FpXe.dll %libs% || exit /b 1
Test.exe
