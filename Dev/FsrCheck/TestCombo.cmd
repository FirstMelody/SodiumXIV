@echo off
call "C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\VC\Auxiliary\Build\vcvars64.bat" >nul
cd /d "%~dp0..\obj\FsrCheck"
set opts=/nologo /O2 /MT /std:c++20 /EHsc /D_WINDOWS /DNOMINMAX /I"FFXIVRender-b75ffba246beb16d9c8d3abdb944d2c2fb92560f\external\fsr"
set libs=d3d12.lib d3d11.lib d3dcompiler.lib dxgi.lib user32.lib
cl %opts% ..\..\FsrCheck\Combo.cpp /Fe:Combo.exe %libs% || exit /b 1
Combo.exe %1
exit /b %errorlevel%
