// AMD's FidelityFX, reached through its loader, which finds the other files next to itself.
#pragma once
#include <d3d12.h>
#include <dxgi1_6.h>
#include "ffx_api.h"
#include "dx12/ffx_api_dx12.h"
struct FfxFunctions { PfnFfxCreateContext Create; PfnFfxDestroyContext Destroy; PfnFfxConfigure Configure; PfnFfxQuery Query; PfnFfxDispatch Dispatch; };
extern FfxFunctions ffx;
bool LoadFfx(const wchar_t* folder);            // in fsr.cpp
