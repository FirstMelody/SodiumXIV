@echo off
call "%~dp0..\NativeToolchain.cmd" || exit /b 1
cd /d "%~dp0..\obj\FsrCheck"
cl /nologo /O2 /std:c++20 /EHsc /D_WINDOWS /DNOMINMAX /I"%~1" ..\..\FsrCheck\Probe.cpp /Fe:Probe.exe d3d12.lib d3d11.lib dxgi.lib user32.lib

