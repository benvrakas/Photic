@echo off
rem The C++ half of build-frames.sh. Needs Visual Studio 2022 with C++ and the Windows SDK.
call "C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
cd /d "%~dp0..\native\PhoticFrames"
set S=..\..\sdk\fidelityfx-source
set D=%S%\sdk\src\backends\dx12
if not exist bin\obj mkdir bin\obj
cl /nologo /std:c++17 /O2 /EHsc /W1 /LD /MT /MP6 /DUNICODE /D_UNICODE /DNDEBUG /DNOMINMAX /FIlimits /FIalgorithm /DFFX_FI /DFFX_OF /DFFX_FSR3UPSCALER /DFFX_BACKEND_DX12 /D_DISABLE_CONSTEXPR_MUTEX_CONSTRUCTOR /D_SILENCE_CXX17_CODECVT_HEADER_DEPRECATION_WARNING ^
 /I %S%\ffx-api\include /I %S%\sdk\include /I %S%\sdk\src\shared /I %S%\sdk\src\components /I %S%\sdk\src\backends\shared /I %S%\sdk\src\backends\dx12 /I bin\shaders ^
 %S%\ffx-api\src\ffx_api.cpp %S%\ffx-api\src\ffx_provider.cpp %S%\ffx-api\src\ffx_provider_framegeneration.cpp %S%\ffx-api\src\ffx_provider_fsr3upscale.cpp %S%\ffx-api\src\backends.cpp %S%\ffx-api\src\validation.cpp %S%\ffx-api\src\dx12\ffx_provider_framegenerationswapchain_dx12.cpp ^
 %S%\sdk\src\components\frameinterpolation\ffx_frameinterpolation.cpp %S%\sdk\src\components\opticalflow\ffx_opticalflow.cpp %S%\sdk\src\components\fsr3upscaler\ffx_fsr3upscaler.cpp %S%\sdk\src\shared\ffx_assert.cpp %S%\sdk\src\shared\ffx_message.cpp %S%\sdk\src\shared\ffx_object_management.cpp %S%\sdk\src\shared\ffx_breadcrumbs_list.cpp ^
 %S%\sdk\src\backends\shared\ffx_shader_blobs.cpp %S%\sdk\src\backends\shared\blob_accessors\ffx_frameinterpolation_shaderblobs.cpp %S%\sdk\src\backends\shared\blob_accessors\ffx_opticalflow_shaderblobs.cpp %S%\sdk\src\backends\shared\blob_accessors\ffx_fsr3upscaler_shaderblobs.cpp ^
 %D%\ffx_dx12.cpp %D%\FrameInterpolationSwapchain\FrameInterpolationSwapchainDX12.cpp %D%\FrameInterpolationSwapchain\FrameInterpolationSwapchainDX12_Helpers.cpp %D%\FrameInterpolationSwapchain\FrameInterpolationSwapchainDX12_UiComposition.cpp %D%\FrameInterpolationSwapchain\FrameInterpolationSwapchainDX12_DebugPacing.cpp ^
 /Fo:bin\obj\ /Fe:bin\PhoticFrames.dll /link /PDB:bin\PhoticFrames.pdb d3d12.lib dxgi.lib dxguid.lib user32.lib advapi32.lib winmm.lib > bin\build.log 2>&1
set R=%ERRORLEVEL%
findstr /C:"error" bin\build.log
if %R%==0 echo frames ok
exit /b %R%
