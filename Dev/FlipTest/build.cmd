@echo off
call "C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\VC\Auxiliary\Build\vcvars64.bat" >nul
cl /nologo /O2 /EHsc /std:c++17 FlipTest.cpp /Fo..\obj\FlipTest.obj /Fe..\obj\FlipTest.exe d3d11.lib dxgi.lib user32.lib
