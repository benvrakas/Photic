// See dlssg.h.
#include "dlssg.h"
#include "hdr.h"
#include "ngx_lock.h"
#include <vector>
#include <nvsdk_ngx.h>
#include <nvsdk_ngx_defs.h>
#include <nvsdk_ngx_helpers.h>
#include <nvsdk_ngx_defs_dlssg.h>
#include <nvsdk_ngx_helpers_dlssg.h>

namespace dlssg
{
    using framegen::Log;
    static NVSDK_NGX_Parameter* g_params; static NVSDK_NGX_Handle* g_handle; static UINT64 g_w; static UINT g_h, g_smallW, g_smallH, g_format; static uint32_t g_most, g_turn; // g_most: made frames for every real one that card and driver allow, 0 = none
    struct Old { NVSDK_NGX_Handle* handle; uint32_t at; }; static std::vector<Old> g_old; // the card may still be using it for some frames

    bool Started() { return g_params != nullptr; }
    uint32_t Start()
    {
        std::lock_guard<std::mutex> hold(NgxLock()); if (g_params) return g_most;
        if (NVSDK_NGX_FAILED(NVSDK_NGX_D3D12_GetCapabilityParameters(&g_params))) { g_params = nullptr; return 0; }
        int can = 0, old = 0, init = 0; unsigned most = 0, major = 0, minor = 0;
        g_params->Get(NVSDK_NGX_Parameter_FrameGeneration_Available, &can); g_params->Get(NVSDK_NGX_Parameter_FrameGeneration_NeedsUpdatedDriver, &old); g_params->Get(NVSDK_NGX_Parameter_FrameGeneration_FeatureInitResult, &init); g_params->Get(NVSDK_NGX_DLSSG_Parameter_MultiFrameCountMax, &most);
        if (old) { g_params->Get(NVSDK_NGX_Parameter_FrameGeneration_MinDriverVersionMajor, &major); g_params->Get(NVSDK_NGX_Parameter_FrameGeneration_MinDriverVersionMinor, &minor); Log("the driver is too old, DLSS frame generation needs %u.%u", major, minor); }
        Log("DLSS frame generation available %d, start result 0x%08x, at most %u made frames", can, init, most); g_most = !can ? 0 : most < 1 ? 1 : most > 3 ? 3 : most; return g_most;
    }

    uint32_t Make(ID3D12GraphicsCommandList* list, ID3D12Resource* now, ID3D12Resource* made, const FrameJob& j, uint32_t index, uint32_t count, bool reset)
    {
        std::lock_guard<std::mutex> hold(NgxLock()); if (index > g_most) return 1; g_turn++;
        for (size_t i = 0; i < g_old.size();) if (g_turn - g_old[i].at > 16) { NVSDK_NGX_D3D12_ReleaseFeature(g_old[i].handle); g_old.erase(g_old.begin() + i); } else i++;
        auto d = now->GetDesc();
        if (!g_handle || g_w != d.Width || g_h != d.Height || g_smallW != j.smallW || g_smallH != j.smallH || g_format != (UINT)d.Format)
        {
            if (g_handle) g_old.push_back({ g_handle, g_turn }); g_handle = nullptr;
            NVSDK_NGX_DLSSG_Create_Params c = {}; c.Width = (unsigned)d.Width; c.Height = d.Height; c.NativeBackbufferFormat = (unsigned)d.Format; c.RenderWidth = j.smallW; c.RenderHeight = j.smallH; c.DynamicResolutionScaling = false;
            NVSDK_NGX_Result r = NGX_D3D12_CREATE_DLSSG(list, 1, 1, &g_handle, g_params, &c); if (NVSDK_NGX_FAILED(r)) { g_handle = nullptr; Log("DLSS frame generation could not be made: 0x%08x", r); return r; }
            g_w = d.Width; g_h = d.Height; g_smallW = j.smallW; g_smallH = j.smallH; g_format = d.Format; reset = true; Log("DLSS frame generation made: %ux%u, light %ux%u", (unsigned)d.Width, d.Height, j.smallW, j.smallH);
        }
        NVSDK_NGX_D3D12_DLSSG_Eval_Params e = {}; e.pBackbuffer = now; e.pDepth = j.depth; e.pMVecs = j.motion; auto* bare = hdr::NoHud(); e.pHudless = bare ? bare : j.noHud; e.pOutputInterpFrame = made;
        NVSDK_NGX_DLSSG_Opt_Eval_Params o = {}; o.multiFrameCount = count; o.multiFrameIndex = index;
        memcpy(o.cameraViewToClip, j.viewToClip, 64); memcpy(o.clipToCameraView, j.clipToView, 64); memcpy(o.clipToPrevClip, j.clipToPrev, 64); memcpy(o.prevClipToClip, j.prevToClip, 64); for (int i = 0; i < 4; i++) o.clipToLensClip[i][i] = 1;
        o.jitterOffset[0] = j.jitterX; o.jitterOffset[1] = j.jitterY; o.mvecScale[0] = j.motionX / j.smallW; o.mvecScale[1] = j.motionY / j.smallH; // the texture holds shares of the picture
        memcpy(o.cameraPos, j.at, 12); memcpy(o.cameraUp, j.up, 12); memcpy(o.cameraRight, j.right, 12); memcpy(o.cameraFwd, j.forward, 12);
        o.cameraNear = j.nearest; o.cameraFar = j.farthest; o.cameraFOV = j.tall; o.cameraAspectRatio = (float)d.Width / d.Height; o.depthInverted = true; o.cameraMotionIncluded = true; o.reset = reset; o.colorBuffersHDR = d.Format == DXGI_FORMAT_R10G10B10A2_UNORM;
        o.mvecsSubrectSize = o.depthSubrectSize = { j.smallW, j.smallH }; o.hudLessSubrectSize = { (unsigned)d.Width, d.Height };
        return (uint32_t)(NVSDK_NGX_FAILED(NGX_D3D12_EVALUATE_DLSSG(list, g_handle, g_params, &e, &o)) ? 2 : 0);
    }
}
