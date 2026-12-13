@echo off
call "C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\VC\Auxiliary\Build\vcvars64.bat" >nul
cd /d "%~dp0..\obj\FsrCheck"
cl /nologo /O2 /std:c++20 /EHsc /D_WINDOWS /DNOMINMAX /I"%~1" ..\..\FsrCheck\Probe.cpp /Fe:Probe.exe d3d12.lib d3d11.lib dxgi.lib user32.lib

