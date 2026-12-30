@echo off
rem Builds native\PhoticStart\bin\PhoticStart.dll (starts the game on DirectX 12 without changing its files).
call "C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
cd /d "%~dp0..\native\PhoticStart"
if not exist bin mkdir bin
cl /nologo /std:c++17 /O2 /W3 /LD /MT start.cpp /Fo:bin\ /Fe:bin\PhoticStart.dll || exit /b 1
