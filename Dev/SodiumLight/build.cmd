@echo off
setlocal
call "%~dp0..\NativeToolchain.cmd" || exit /b 1
set "PATH=%VSINSTALLDIR%Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin;%VSINSTALLDIR%Common7\IDE\CommonExtensions\Microsoft\CMake\Ninja;%PATH%"
if not exist "%~dp0..\obj\SodiumLight" mkdir "%~dp0..\obj\SodiumLight"
cd /d "%~dp0..\obj\SodiumLight" || exit /b 1
if not exist reshade\.git git clone --depth 1 -b v6.8.0 https://github.com/crosire/reshade.git reshade || exit /b 1
cd reshade || exit /b 1
if /i "%~1"=="controls-only" (
    python "%~dp0prepare.py" controls-only || exit /b 1
    goto controls
)
git submodule update --init --depth 1 --jobs 4 deps/minhook deps/stb deps/utfcpp deps/fpng deps/jxl_simple_lossless deps/spirv deps/d3d12 || exit /b 1
python "%~dp0prepare.py" || exit /b 1
if not exist res\shaders\copy_ps.cso fxc /nologo /T ps_4_0 /Fo res\shaders\copy_ps.cso res\shaders\copy_ps.hlsl || exit /b 1
if not exist res\shaders\fullscreen_vs.cso fxc /nologo /T vs_4_0 /Fo res\shaders\fullscreen_vs.cso res\shaders\fullscreen_vs.hlsl || exit /b 1
if not exist res\shaders\mipmap_cs_5_0.cso fxc /nologo /T cs_5_0 /Fo res\shaders\mipmap_cs_5_0.cso res\shaders\mipmap_cs_5_0.hlsl || exit /b 1
cmake -S . -B ..\build -G Ninja -DCMAKE_BUILD_TYPE=Release || exit /b 1
cmake --build ..\build --parallel 8 -- -k 20 || exit /b 1
copy /y ..\build\ReShade64.dll ..\SodiumLight.dll || exit /b 1
link /nologo /dll /noentry /machine:x64 /Brepro /def:..\SodiumLightApi.def /out:..\SodiumLightApi.dll || exit /b 1
:controls
cl /nologo /std:c++17 /O2 /EHsc /MT /LD /DNOMINMAX /Iinclude /I.. "%~dp0Control.cpp" /Fo:..\Control.obj /link /Brepro /out:..\SodiumLightControl.addon64 || exit /b 1
python "%~dp0package.py" %1 || exit /b 1
