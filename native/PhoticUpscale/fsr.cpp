// FSR upscaling, for cards that can't run DLSS. AMD's loader picks the version that suits the card.
#include "framegen.h"
#include "ffx_functions.h"
#include "ffx_upscale.h"
#include <cstdlib>
#include <string>
#include <vector>

FfxFunctions ffx;
bool LoadFfx(const wchar_t* folder)
{
    using framegen::Log; if (ffx.Create) return true;
    std::wstring at = std::wstring(folder) + L"\\amd_fidelityfx_loader_dx12.dll";
    HMODULE m = LoadLibraryExW(at.c_str(), nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
    if (!m) { Log("AMD's files could not be loaded (%lu)", GetLastError()); return false; }
    FfxFunctions f; f.Create = (PfnFfxCreateContext)GetProcAddress(m, "ffxCreateContext"); f.Destroy = (PfnFfxDestroyContext)GetProcAddress(m, "ffxDestroyContext"); f.Configure = (PfnFfxConfigure)GetProcAddress(m, "ffxConfigure");
    f.Query = (PfnFfxQuery)GetProcAddress(m, "ffxQuery"); f.Dispatch = (PfnFfxDispatch)GetProcAddress(m, "ffxDispatch");
    if (!f.Create || !f.Destroy || !f.Configure || !f.Query || !f.Dispatch) { Log("AMD's loader is not what was expected"); return false; }
    ffx = f; return true;
}

namespace fsr
{
    static ffxContext g_context; static uint32_t g_w, g_h, g_W, g_H, g_turn;
    struct Old { ffxContext context; uint32_t at; };
    static std::vector<Old> g_old;              // still used by frames on their way to the card

    static void Message(uint32_t type, const wchar_t* text) { char b[400]; WideCharToMultiByte(CP_UTF8, 0, text, -1, b, sizeof b, nullptr, nullptr); b[399] = 0; framegen::Log("FSR %s: %s", type == FFX_API_MESSAGE_TYPE_ERROR ? "error" : "warning", b); }

    uint32_t Draw(ID3D12GraphicsCommandList* list, ID3D12Device* device, const Settings& s, bool& made)
    {
        g_turn++; made = false;
        for (size_t i = 0; i < g_old.size();) if (g_turn - g_old[i].at > 8) { ffx.Destroy(&g_old[i].context, nullptr); g_old.erase(g_old.begin() + i); } else i++;
        if (!g_context || g_w != s.smallW || g_h != s.smallH || g_W != s.fullW || g_H != s.fullH)
        {
            if (g_context) g_old.push_back({ g_context, g_turn });
            g_context = nullptr;
            ffxCreateBackendDX12Desc b = {}; b.header.type = FFX_API_CREATE_CONTEXT_DESC_TYPE_BACKEND_DX12; b.device = device;
            ffxCreateContextDescUpscaleVersion v = {}; v.header.type = FFX_API_CREATE_CONTEXT_DESC_TYPE_UPSCALE_VERSION; v.header.pNext = &b.header; v.version = FFX_UPSCALER_VERSION;
            ffxCreateContextDescUpscale c = {}; c.header.type = FFX_API_CREATE_CONTEXT_DESC_TYPE_UPSCALE; c.header.pNext = &v.header; c.fpMessage = Message;
            c.flags = FFX_UPSCALE_ENABLE_HIGH_DYNAMIC_RANGE | FFX_UPSCALE_ENABLE_DEPTH_INVERTED | FFX_UPSCALE_ENABLE_AUTO_EXPOSURE; c.maxRenderSize = { s.smallW, s.smallH }; c.maxUpscaleSize = { s.fullW, s.fullH };
            ffxReturnCode_t r = ffx.Create(&g_context, &c.header, nullptr); if (r != FFX_API_RETURN_OK) { g_context = nullptr; return r; }
            g_w = s.smallW; g_h = s.smallH; g_W = s.fullW; g_H = s.fullH; made = true;
            ffxQueryGetProviderVersion q = {}; q.header.type = FFX_API_QUERY_DESC_TYPE_GET_PROVIDER_VERSION; ffx.Query(&g_context, &q.header);
            framegen::Log("FSR made: %s, %ux%u to %ux%u", q.versionName ? q.versionName : "?", g_w, g_h, g_W, g_H);
        }
        ffxDispatchDescUpscale d = {}; d.header.type = FFX_API_DISPATCH_DESC_TYPE_UPSCALE; d.commandList = list;
        d.color = ffxApiGetResourceDX12(s.color, FFX_API_RESOURCE_STATE_COMPUTE_READ); d.depth = ffxApiGetResourceDX12(s.depth, FFX_API_RESOURCE_STATE_COMPUTE_READ);
        d.motionVectors = ffxApiGetResourceDX12(s.motion, FFX_API_RESOURCE_STATE_COMPUTE_READ); d.output = ffxApiGetResourceDX12(s.output, FFX_API_RESOURCE_STATE_UNORDERED_ACCESS);
        d.jitterOffset = { s.jitterX, s.jitterY }; d.motionVectorScale = { s.motionX, s.motionY }; d.renderSize = { s.smallW, s.smallH }; d.upscaleSize = { s.fullW, s.fullH };
        d.enableSharpening = s.sharpness > 0; d.sharpness = s.sharpness; d.frameTimeDelta = s.deltaMs; d.preExposure = 1; d.reset = s.reset || made;
        d.cameraNear = s.nearest; d.cameraFar = s.farthest; d.cameraFovAngleVertical = s.tall; d.viewSpaceToMetersFactor = 1;
        return ffx.Dispatch(&g_context, &d.header);
    }
}
