@echo off
rem Builds native\PhoticNative\bin\PhoticNative.dll. With "code" behind it only the C++ part, for when no shader changed. Needs Visual Studio 2022 with C++ and the Windows SDK.
call "C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
cd /d "%~dp0..\native\PhoticNative"
if not exist bin mkdir bin
if "%~1"=="code" goto code
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0native-shaders.ps1" || exit /b 1
:code
cl /nologo /std:c++17 /O2 /EHsc /W3 /LD /MT /I bin /I "C:\Program Files\Unity\Hub\Editor\2019.4.36f1\Editor\Data\PluginAPI" /DPHOTIC_MARKER_X=59 plugin.cpp ..\PhoticUpscale\frame_hooks.cpp /Fo:bin\ /Fe:bin\PhoticNative.dll /link /PDB:bin\PhoticNative.pdb dxguid.lib || exit /b 1
