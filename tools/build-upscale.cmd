@echo off
rem Builds native\PhoticUpscale\bin\PhoticUpscale.dll (DLSS, FSR upscaling and FSR frame generation). Needs Visual Studio 2022 with C++, the Windows SDK, NVIDIA's DLSS files in sdk\dlss and AMD's FidelityFX in sdk\fidelityfx.
call "C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
cd /d "%~dp0..\native\PhoticUpscale"
if not exist bin mkdir bin
set F=/nologo /std:c++17 /O2 /EHsc /W3 /MT /c /Fo:bin\
set K=..\..\sdk\fidelityfx\Kits\FidelityFX
fxc /nologo /O3 /T cs_5_1 /E Main /Vn g_Main /Fh bin\hdr_shader.h hdr.hlsl >nul || exit /b 1
fxc /nologo /O3 /T cs_5_1 /E Main /Vn g_Through /Fh bin\see_through_shader.h see_through.hlsl >nul || exit /b 1
rem Frame generation is written against AMD's open version 1.1.4 (see build-frames.sh), upscaling against the signed files of 2.x. Their headers have the same names, so they are compiled apart.
cl %F% /I ..\..\sdk\fidelityfx-source\ffx-api\include framegen.cpp || exit /b 1
cl %F% /I ..\..\sdk\dlss\include dlssg.cpp frame_hooks.cpp hdr.cpp screen_watch.cpp || exit /b 1
cl %F% /I ..\..\sdk\dlss\include /I "C:\Program Files\Unity\Hub\Editor\2019.4.36f1\Editor\Data\PluginAPI" /I %K%\api\include /I %K%\framegeneration\include /I %K%\upscalers\include upscale.cpp fsr.cpp || exit /b 1
link /nologo /DLL /OUT:bin\PhoticUpscale.dll /PDB:bin\PhoticUpscale.pdb bin\upscale.obj bin\framegen.obj bin\dlssg.obj bin\fsr.obj bin\frame_hooks.obj bin\hdr.obj bin\screen_watch.obj winmm.lib ..\..\sdk\dlss\lib\Windows_x86_64\x64\nvsdk_ngx_s.lib dxguid.lib user32.lib advapi32.lib || exit /b 1
echo upscale ok
