@echo off
setlocal
if not defined LW_FIXTURES (
    echo Set LW_FIXTURES to a directory containing the Lightwarden ZIP in runtimes.json and ReShade.fxh.
    exit /b 1
)
for %%I in ("%LW_FIXTURES%") do set "LW_FIXTURES=%%~fI"
call "%~dp0..\NativeToolchain.cmd" || exit /b 1
cd /d "%~dp0..\obj\SodiumLight" || exit /b 1
cl /nologo /std:c++17 /EHsc /I. /Ireshade\include ..\..\SodiumLight\Smoke.cpp /Fe:Smoke.exe d3d11.lib dxgi.lib user32.lib || exit /b 1
python "%~dp0smoke.py" %*
exit /b %errorlevel%
