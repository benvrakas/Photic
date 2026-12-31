// FSR upscaling, for cards that can't run DLSS. FSR 3 is built in: PhoticFrames.dll, from AMD's published source (see tools/build-frames.sh).
// If AMD's own signed files are there, they are used instead: their loader picks FSR 4 or 3 by the card. Both take the same calls.
#include "framegen.h"
#include <d3d12.h>
#include "ffx_api.h"
#include "dx12/ffx_api_dx12.h"
#include "ffx_upscale.h"
#include <cstdlib>
#include <string>
#include <vector>

namespace fsr
{
    struct Functions { PfnFfxCreateContext Create; PfnFfxDestroyContext Destroy; PfnFfxQuery Query; PfnFfxDispatch Dispatch; };
    static Functions g_own, g_signed; static bool g_refused; // built in, and AMD's signed files, which may turn out not to run here
    static bool Load(const std::wstring& file, Functions& f)
    {
        if (f.Create) return true;
        HMODULE m = LoadLibraryExW(file.c_str(), nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS); if (!m) return false;
        Functions n = { (PfnFfxCreateContext)GetProcAddress(m, "ffxCreateContext"), (PfnFfxDestroyContext)GetProcAddress(m, "ffxDestroyContext"), (PfnFfxQuery)GetProcAddress(m, "ffxQuery"), (PfnFfxDispatch)GetProcAddress(m, "ffxDispatch") };
        if (!n.Create || !n.Destroy || !n.Query || !n.Dispatch) return false;
        f = n; return true;
    }
    bool Load(const wchar_t* folder, bool withSigned)
    {
        std::wstring at = folder; if (!Load(at + L"\\PhoticFrames.dll", g_own)) framegen::Log("PhoticFrames.dll could not be loaded (%lu)", GetLastError());
        if (withSigned && !Load(at + L"\\amd_fidelityfx_loader_dx12.dll", g_signed)) framegen::Log("AMD's files could not be loaded (%lu)", GetLastError());
        return Ready();
    }
    bool Ready() { return g_own.Create || g_signed.Create; }

    static ffxContext g_context; static Functions* g_by; static uint32_t g_w, g_h, g_W, g_H, g_turn;   // g_by: who made it
    struct Old { ffxContext context; Functions* by; uint32_t at; };
    static std::vector<Old> g_old;              // still used by frames on their way to the card

    static void Message(uint32_t type, const wchar_t* text) { char b[400]; WideCharToMultiByte(CP_UTF8, 0, text, -1, b, sizeof b, nullptr, nullptr); b[399] = 0; framegen::Log("FSR %s: %s", type == FFX_API_MESSAGE_TYPE_ERROR ? "error" : "warning", b); }

    uint32_t Draw(ID3D12GraphicsCommandList* list, ID3D12Device* device, const Settings& s, bool& made)
    {
        g_turn++; made = false;
        for (size_t i = 0; i < g_old.size();) if (g_turn - g_old[i].at > 8) { g_old[i].by->Destroy(&g_old[i].context, nullptr); g_old.erase(g_old.begin() + i); } else i++;
        Functions* by = g_signed.Create && !g_refused && !(s.own && g_own.Create) ? &g_signed : &g_own;
        if (!g_context || g_by != by || g_w != s.smallW || g_h != s.smallH || g_W != s.fullW || g_H != s.fullH)
        {
            if (g_context) g_old.push_back({ g_context, g_by, g_turn });
            g_context = nullptr;
            ffxCreateBackendDX12Desc b = {}; b.header.type = FFX_API_CREATE_CONTEXT_DESC_TYPE_BACKEND_DX12; b.device = device;
            ffxCreateContextDescUpscaleVersion v = {}; v.header.type = FFX_API_CREATE_CONTEXT_DESC_TYPE_UPSCALE_VERSION; v.header.pNext = &b.header; v.version = FFX_UPSCALER_VERSION;
            ffxCreateContextDescUpscale c = {}; c.header.type = FFX_API_CREATE_CONTEXT_DESC_TYPE_UPSCALE; c.header.pNext = by == &g_signed ? &v.header : &b.header; c.fpMessage = Message;
            c.flags = FFX_UPSCALE_ENABLE_HIGH_DYNAMIC_RANGE | FFX_UPSCALE_ENABLE_DEPTH_INVERTED | FFX_UPSCALE_ENABLE_AUTO_EXPOSURE; c.maxRenderSize = { s.smallW, s.smallH }; c.maxUpscaleSize = { s.fullW, s.fullH };
            ffxReturnCode_t r = by->Create(&g_context, &c.header, nullptr);
            if (r != FFX_API_RETURN_OK && by == &g_signed && g_own.Create)
            {
                framegen::Log("AMD's files do not work here (%u), the built-in FSR 3 is used", r); g_refused = true; by = &g_own; c.header.pNext = &b.header; r = by->Create(&g_context, &c.header, nullptr);
            }
            if (r != FFX_API_RETURN_OK) { g_context = nullptr; return r; }
            g_by = by; g_w = s.smallW; g_h = s.smallH; g_W = s.fullW; g_H = s.fullH; made = true;
            ffxQueryGetProviderVersion q = {}; q.header.type = FFX_API_QUERY_DESC_TYPE_GET_PROVIDER_VERSION; by->Query(&g_context, &q.header);
            framegen::Log("FSR made: %s (%s), %ux%u to %ux%u", q.versionName ? q.versionName : "?", by == &g_own ? "built in" : "AMD's signed files", g_w, g_h, g_W, g_H);
        }
        ffxDispatchDescUpscale d = {}; d.header.type = FFX_API_DISPATCH_DESC_TYPE_UPSCALE; d.commandList = list;
        d.color = ffxApiGetResourceDX12(s.color, FFX_API_RESOURCE_STATE_COMPUTE_READ); d.depth = ffxApiGetResourceDX12(s.depth, FFX_API_RESOURCE_STATE_COMPUTE_READ);
        d.motionVectors = ffxApiGetResourceDX12(s.motion, FFX_API_RESOURCE_STATE_COMPUTE_READ); d.output = ffxApiGetResourceDX12(s.output, FFX_API_RESOURCE_STATE_UNORDERED_ACCESS);
        d.jitterOffset = { s.jitterX, s.jitterY }; d.motionVectorScale = { s.motionX, s.motionY }; d.renderSize = { s.smallW, s.smallH }; d.upscaleSize = { s.fullW, s.fullH };
        d.enableSharpening = s.sharpness > 0; d.sharpness = s.sharpness; d.frameTimeDelta = s.deltaMs; d.preExposure = 1; d.reset = s.reset || made;
        d.cameraNear = s.nearest; d.cameraFar = s.farthest; d.cameraFovAngleVertical = s.tall; d.viewSpaceToMetersFactor = 1;
        return g_by->Dispatch(&g_context, &d.header);
    }
}
