// Draws DLSS into Unity's own list of commands, at the marker that ResolutionSplit.cs leaves there (see frame_hooks.h).
// Separate from PhoticNative, so that NVIDIA's files stay one optional part.
#include "frame_hooks.h"
#include "framegen.h"
#include "hdr.h"
#include "dlssg.h"
#include "screen_watch.h"
#include "ngx_lock.h"
#include "IUnityInterface.h"
#include "IUnityGraphics.h"
#include "IUnityGraphicsD3D12.h"
#include <nvsdk_ngx.h>
#include <nvsdk_ngx_helpers.h>
#include <nvsdk_ngx_helpers_dlssd.h>
#include <algorithm>
#include <atomic>
#include <cstdarg>
#include <cstdio>
#include <mutex>
#include <string>
#include <vector>
#include <wrl/client.h>
#pragma comment(lib, "d3d12.lib")
using Microsoft::WRL::ComPtr;
#define API extern "C" __declspec(dllexport)

// Must match Dlss.cs.
struct Job
{
    ID3D12Resource *color, *depth, *motion, *output;
    float jitterX, jitterY, deltaMs, preExposure;
    uint32_t smallW, smallH, fullW, fullH;
    uint32_t reset, model, on, fsr;             // fsr: 1 = AMD's signed files if they are there, 2 = always the built-in one
    float motionX, motionY;                     // turns the motion picture's numbers into pixels of the small picture, from now to before
    float nearest, farthest, tall, sharpness;   // only for FSR
    ID3D12Resource *diffuse, *specular, *normals, *hit; // only for ray reconstruction: colour of the surface and of its shine, normal with roughness, how far reflected things are
    float toView[16], toClip[16]; uint32_t rebuild, preset; // preset: which network ray reconstruction uses, 1 = A; 0 = the one its file takes by itself
};
struct Stats { double gpuMs; uint32_t drawn, failed, created; int32_t lastError; uint32_t markers, noState; double lightMs; };

static std::mutex g_lock; std::mutex& NgxLock() { return g_lock; }
static std::string g_log, g_log2;                // the second comes from other threads, and from inside AMD's calls
static ID3D12Device* g_device;
static ID3D12CommandQueue* g_queue;
static bool g_started;
static NVSDK_NGX_Parameter* g_params;
static Job g_jobs[64]; static uint32_t g_nextJob;
static Job g_now, g_nowLight;                   // render thread. TRIAL(T-174) light: ray reconstruction that only cleans the traced light, in the middle of the picture, before DLSS enlarges it
static Stats g_stats;

static void Log(const char* f, ...)
{
    char b[512]; va_list a; va_start(a, f); vsnprintf(b, sizeof b, f, a); va_end(a);
    if (g_log.size() < 60000) { g_log += b; g_log += '\n'; }
}

namespace framegen { void Log(const char* f, ...) { char b[512]; va_list a; va_start(a, f); vsnprintf(b, sizeof b, f, a); va_end(a); static std::mutex own; std::lock_guard<std::mutex> hold(own); if (g_log2.size() < 60000) { g_log2 += b; g_log2 += '\n'; } } }

struct Feature { NVSDK_NGX_Handle* handle = nullptr; uint32_t w = 0, h = 0, W = 0, H = 0, model = 0, preset = 0; bool rebuild = false; };
static Feature g_feature, g_lightFeature;
struct Old { NVSDK_NGX_Handle* handle; uint32_t at; };
static std::vector<Old> g_old;                  // still used by frames on their way to the card
static uint32_t g_turn;

// How long DLSS takes: two time stamps per frame, read a few frames later.
static const uint32_t kTimes = 16;
static ComPtr<ID3D12QueryHeap> g_queries; static ComPtr<ID3D12Resource> g_times; static uint64_t* g_read; static double g_tick;
static void MakeTimer()
{
    D3D12_QUERY_HEAP_DESC q = { D3D12_QUERY_HEAP_TYPE_TIMESTAMP, kTimes * 4 }; // the second half is for the light
    D3D12_HEAP_PROPERTIES h = { D3D12_HEAP_TYPE_READBACK };
    D3D12_RESOURCE_DESC d = { D3D12_RESOURCE_DIMENSION_BUFFER, 0, kTimes * 32, 1, 1, 1, DXGI_FORMAT_UNKNOWN, { 1, 0 }, D3D12_TEXTURE_LAYOUT_ROW_MAJOR };
    uint64_t f = 0;
    if (FAILED(g_device->CreateQueryHeap(&q, IID_PPV_ARGS(&g_queries))) || FAILED(g_device->CreateCommittedResource(&h, D3D12_HEAP_FLAG_NONE, &d, D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&g_times)))
        || FAILED(g_times->Map(0, nullptr, (void**)&g_read)) || !g_queue || FAILED(g_queue->GetTimestampFrequency(&f))) { g_queries.Reset(); return; }
    g_tick = 1000.0 / f;
}

static void Measured(ID3D12GraphicsCommandList* list, uint32_t t)
{
    if (!g_queries) return;
    list->EndQuery(g_queries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, t * 2 + 1);
    list->ResolveQueryData(g_queries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, t * 2, 2, g_times.Get(), t * 16);
}

// The list is open and belongs to Unity. Everything set here is put back afterwards by frame_hooks.
static void AtMarker(ID3D12GraphicsCommandList* list, UINT id)
{
    if (id == 2) { framegen::AtMarker(list, g_device); return; }
    if (id == 3) { hdr::AtMarker(list); return; }
    std::lock_guard<std::mutex> hold(g_lock);
    const bool light = id == 4; const Job j = light ? g_nowLight : g_now; if (!light) g_turn++;
    for (size_t i = 0; i < g_old.size();) if (g_turn - g_old[i].at > 8) { NVSDK_NGX_D3D12_ReleaseFeature(g_old[i].handle); g_old.erase(g_old.begin() + i); } else i++;
    if (!j.on || !j.color || !j.output) return;
    uint32_t t = g_turn % kTimes + (light ? kTimes : 0);
    if (g_queries)
    {
        uint64_t a = g_read[t * 2], b = g_read[t * 2 + 1]; if (b > a) (light ? g_stats.lightMs : g_stats.gpuMs) = (b - a) * g_tick;   // from 16 frames ago
    }
    if (j.fsr)
    {
        if (!fsr::Ready()) return;
        if (g_queries) list->EndQuery(g_queries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, t * 2);
        fsr::Settings s = { j.color, j.depth, j.motion, j.output, j.jitterX, j.jitterY, j.deltaMs, j.motionX, j.motionY, j.nearest, j.farthest, j.tall, j.sharpness, j.smallW, j.smallH, j.fullW, j.fullH, j.reset != 0, j.fsr == 2 };
        bool made; uint32_t r = fsr::Draw(list, g_device, s, made); if (made) g_stats.created++;
        if (r) { g_stats.lastError = r; if (g_stats.failed++ < 5) Log("FSR failed: %u", r); } else g_stats.drawn++;
        Measured(list, t); return;
    }
    if (!g_started || !g_params) return;
    Feature& f = light ? g_lightFeature : g_feature;
    if (!f.handle || f.w != j.smallW || f.h != j.smallH || f.W != j.fullW || f.H != j.fullH || f.model != j.model || f.rebuild != (j.rebuild != 0) || f.preset != j.preset)
    {
        if (f.handle) g_old.push_back({ f.handle, g_turn });
        f = {};
        NVSDK_NGX_DLSS_Create_Params c = {};
        float scale = (float)j.smallW / j.fullW;
        c.Feature.InWidth = j.smallW; c.Feature.InHeight = j.smallH; c.Feature.InTargetWidth = j.fullW; c.Feature.InTargetHeight = j.fullH;
        c.Feature.InPerfQualityValue = scale > 0.99f ? NVSDK_NGX_PerfQuality_Value_DLAA : scale > 0.62f ? NVSDK_NGX_PerfQuality_Value_MaxQuality : scale > 0.54f ? NVSDK_NGX_PerfQuality_Value_Balanced
            : scale > 0.4f ? NVSDK_NGX_PerfQuality_Value_MaxPerf : NVSDK_NGX_PerfQuality_Value_UltraPerformance;
        c.InFeatureCreateFlags = NVSDK_NGX_DLSS_Feature_Flags_IsHDR | NVSDK_NGX_DLSS_Feature_Flags_MVLowRes | NVSDK_NGX_DLSS_Feature_Flags_DepthInverted | NVSDK_NGX_DLSS_Feature_Flags_AutoExposure;
        for (const char* k : { NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_DLAA, NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_Quality, NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_Balanced,
            NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_Performance, NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_UltraPerformance }) NVSDK_NGX_Parameter_SetUI(g_params, k, j.model);
        NVSDK_NGX_Result r;
        if (j.rebuild)
        {
            NVSDK_NGX_DLSSD_Create_Params d = {}; d.InDenoiseMode = NVSDK_NGX_DLSS_Denoise_Mode_DLUnified; d.InRoughnessMode = NVSDK_NGX_DLSS_Roughness_Mode_Packed; d.InUseHWDepth = NVSDK_NGX_DLSS_Depth_Type_HW;
            d.InWidth = j.smallW; d.InHeight = j.smallH; d.InTargetWidth = j.fullW; d.InTargetHeight = j.fullH; d.InPerfQualityValue = c.Feature.InPerfQualityValue;
            d.InFeatureCreateFlags = NVSDK_NGX_DLSS_Feature_Flags_IsHDR | NVSDK_NGX_DLSS_Feature_Flags_MVLowRes | NVSDK_NGX_DLSS_Feature_Flags_DepthInverted;
            for (const char* k : { NVSDK_NGX_Parameter_RayReconstruction_Hint_Render_Preset_DLAA, NVSDK_NGX_Parameter_RayReconstruction_Hint_Render_Preset_Quality, NVSDK_NGX_Parameter_RayReconstruction_Hint_Render_Preset_Balanced,
                NVSDK_NGX_Parameter_RayReconstruction_Hint_Render_Preset_Performance, NVSDK_NGX_Parameter_RayReconstruction_Hint_Render_Preset_UltraPerformance }) NVSDK_NGX_Parameter_SetUI(g_params, k, j.preset);
            r = NGX_D3D12_CREATE_DLSSD_EXT(list, 1, 1, &f.handle, g_params, &d);
        }
        else r = NGX_D3D12_CREATE_DLSS_EXT(list, 1, 1, &f.handle, g_params, &c);
        if (NVSDK_NGX_FAILED(r)) { f.handle = nullptr; g_stats.lastError = r; if (g_stats.failed++ < 5) Log("DLSS could not be made: 0x%08x, %ux%u to %ux%u", r, j.smallW, j.smallH, j.fullW, j.fullH); return; }
        f.w = j.smallW; f.h = j.smallH; f.W = j.fullW; f.H = j.fullH; f.model = j.model; f.rebuild = j.rebuild != 0; f.preset = j.preset; g_stats.created++;
        Log("DLSS made: %ux%u to %ux%u, %s %u", f.w, f.h, f.W, f.H, f.rebuild ? "ray reconstruction, network" : "upscaling only, model", f.rebuild ? f.preset : f.model);
    }
    if (g_queries) list->EndQuery(g_queries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, t * 2);
    if (j.rebuild)
    {
        NVSDK_NGX_D3D12_DLSSD_Eval_Params d = {}; Job k = j;
        d.pInDiffuseAlbedo = j.diffuse; d.pInSpecularAlbedo = j.specular; d.pInNormals = j.normals; d.pInColor = j.color; d.pInOutput = j.output; d.pInDepth = j.depth; d.pInMotionVectors = j.motion;
        d.pInSpecularHitDistance = j.hit; d.pInWorldToViewMatrix = k.toView; d.pInViewToClipMatrix = k.toClip;
        d.InJitterOffsetX = j.jitterX; d.InJitterOffsetY = j.jitterY; d.InRenderSubrectDimensions = { j.smallW, j.smallH }; d.InReset = j.reset || g_stats.drawn == 0; d.InMVScaleX = j.motionX; d.InMVScaleY = j.motionY;
        d.InPreExposure = j.preExposure > 0 ? j.preExposure : 1; d.InExposureScale = 1; d.InFrameTimeDeltaInMsec = j.deltaMs; d.InIndicatorInvertYAxis = 1;
        NVSDK_NGX_Result r = NGX_D3D12_EVALUATE_DLSSD_EXT(list, f.handle, g_params, &d);
        if (NVSDK_NGX_FAILED(r)) { g_stats.lastError = r; if (g_stats.failed++ < 5) Log("ray reconstruction failed: 0x%08x", r); return; }
        g_stats.drawn++; Measured(list, t); return;
    }
    NVSDK_NGX_D3D12_DLSS_Eval_Params e = {};
    e.Feature.pInColor = j.color; e.Feature.pInOutput = j.output; e.pInDepth = j.depth; e.pInMotionVectors = j.motion;
    e.InJitterOffsetX = j.jitterX; e.InJitterOffsetY = j.jitterY; e.InRenderSubrectDimensions = { j.smallW, j.smallH };
    e.InReset = j.reset || g_stats.drawn == 0; e.InMVScaleX = j.motionX; e.InMVScaleY = j.motionY; e.InPreExposure = j.preExposure > 0 ? j.preExposure : 1; e.InExposureScale = 1;
    e.InFrameTimeDeltaInMsec = j.deltaMs; e.InIndicatorInvertYAxis = 1;
    NVSDK_NGX_Result r = NGX_D3D12_EVALUATE_DLSS_EXT(list, f.handle, g_params, &e);
    if (NVSDK_NGX_FAILED(r)) { g_stats.lastError = r; if (g_stats.failed++ < 5) Log("DLSS failed: 0x%08x", r); return; }
    g_stats.drawn++; Measured(list, t);
}

static void NVSDK_CONV NgxLog(const char* m, NVSDK_NGX_Logging_Level, NVSDK_NGX_Feature)
{
    // Can come from inside our own calls, which hold the lock.
    OutputDebugStringA(m);
}

static void UNITY_INTERFACE_API OnRenderEvent(int id, void* data)
{
    if (id == 3) { framegen::Next(*(FrameJob*)data); return; }
    if (id == 4) return;
    if (id == 5) { hdr::Next(*(HdrJob*)data); return; }
    std::lock_guard<std::mutex> hold(g_lock); (id == 6 ? g_nowLight : g_now) = *(Job*)data;
}

API void UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces* u)
{
    std::lock_guard<std::mutex> hold(g_lock);
    auto* g = u->Get<IUnityGraphics>();
    if (g && g->GetRenderer() == kUnityGfxRendererD3D12) if (auto* d = u->Get<IUnityGraphicsD3D12v5>()) { g_device = d->GetDevice(); g_queue = d->GetCommandQueue(); }
}
API void UNITY_INTERFACE_API UnityPluginUnload() {}
/// Before the game makes its window: from a BepInEx preloader patcher. 1 = the swap chain will be taken over, for frame generation, HDR output or both.
API int SNU_TakeScreen(const wchar_t* folder, int frames, int wantHdr) { return hdr::Take(folder, frames != 0, wantHdr != 0) ? 1 : 0; }
/// 1 = some monitor can do HDR, whether it is switched on or not.
API int SNU_HdrPossible() { return hdr::Possible() ? 1 : 0; }
/// 2 = the game's screen is in HDR, 1 = a screen of this PC could be, 0 = none. Also fills in what SNU_GetHdr tells about the screen.
API int SNU_AskScreen() { return hdr::Ask(); }
API void SNU_SetHdr(int want, float paper, float peak, float dark, int pattern) { hdr::Look((uint32_t)want, paper, peak, dark, (uint32_t)pattern); }
API void* SNU_HdrJob(const HdrJob* j) { static HdrJob jobs[64]; static uint32_t next; std::lock_guard<std::mutex> hold(g_lock); auto* at = &jobs[next++ % 64]; *at = *j; return at; }
API void SNU_GetHdr(HdrStats* s) { *s = hdr::Get(); }
/// Lets the marker work without DLSS, for frame generation alone.
API int SNU_StartMarker() { std::lock_guard<std::mutex> hold(g_lock); return g_device && hooks::InstallMarker(g_device, AtMarker) ? 1 : 0; }
/// 1 = FSR upscaling can be used. withSigned: AMD's signed files are there too. May be called again when they have been added.
API int SNU_StartFsr(const wchar_t* folder, int withSigned) { std::lock_guard<std::mutex> hold(g_lock); if (!g_device || !fsr::Load(folder, withSigned != 0) || !hooks::InstallMarker(g_device, AtMarker)) return 0; if (!g_queries) MakeTimer(); return 1; }
API void* SNU_FrameJob(const FrameJob* j) { static FrameJob jobs[64]; static uint32_t next; std::lock_guard<std::mutex> hold(g_lock); auto* at = &jobs[next++ % 64]; *at = *j; return at; }
API void SNU_GetFrameStats(FrameStats* s) { *s = framegen::Get(); }
API int SNU_DumpFrames(int pictures) { return framegen::Dump(pictures) ? 1 : 0; }
API int SNU_DumpedFrames(const wchar_t* file) { return framegen::Dumped(file); }
/// Pictures that went to the screen so far: real, made up, and those while nothing makes any.
API void SNU_GetShown(watch::Counts* c) { *c = watch::Get(); }
/// For tests: writes down everything that goes to the screen until SNU_StopWatch puts it into <file>.csv and .raw.
API int SNU_StartWatch(int strips) { return watch::Start(strips) ? 1 : 0; }
API int SNU_StopWatch(const wchar_t* file) { return watch::Stop(file) ? 1 : 0; }
static int StartNgx(const wchar_t* dlls, const wchar_t* data)
{
    // Folders with a ; between them. NVIDIA's part takes each file from the first one that has it.
    static std::wstring parts[2]; const wchar_t* paths[2]; uint32_t count = 0; std::wstring all = dlls; // static: it keeps the pointers
    for (size_t from = 0; count < 2 && from < all.size();) { size_t to = (std::min)(all.find(L';', from), all.size()); parts[count] = all.substr(from, to - from); paths[count] = parts[count].c_str(); count++; from = to + 1; }
    NVSDK_NGX_FeatureCommonInfo info = {}; info.PathListInfo.Path = paths; info.PathListInfo.Length = count;
    info.LoggingInfo.LoggingCallback = NgxLog; info.LoggingInfo.MinimumLoggingLevel = NVSDK_NGX_LOGGING_LEVEL_ON; info.LoggingInfo.DisableOtherLoggingSinks = true;
    // The number only has to be one of a kind; it names this project to the driver.
    NVSDK_NGX_Result r = NVSDK_NGX_D3D12_Init_with_ProjectID("5f3c1f0a-7f0e-4c58-9a1d-2e6b7a9d4c11", NVSDK_NGX_ENGINE_TYPE_CUSTOM, "2019.4", data, g_device, &info);
    if (NVSDK_NGX_FAILED(r)) { Log("NGX did not start: 0x%08x", r); return r; }
    r = NVSDK_NGX_D3D12_GetCapabilityParameters(&g_params);
    if (NVSDK_NGX_FAILED(r)) { Log("NGX has no answers: 0x%08x", r); return r; }
    int can = 0, old = 0, init = 0; unsigned major = 0, minor = 0;
    g_params->Get(NVSDK_NGX_Parameter_SuperSampling_Available, &can); g_params->Get(NVSDK_NGX_Parameter_SuperSampling_NeedsUpdatedDriver, &old);
    g_params->Get(NVSDK_NGX_Parameter_SuperSampling_FeatureInitResult, &init);
    if (old) { g_params->Get(NVSDK_NGX_Parameter_SuperSampling_MinDriverVersionMajor, &major); g_params->Get(NVSDK_NGX_Parameter_SuperSampling_MinDriverVersionMinor, &minor); Log("the driver is too old, DLSS needs %u.%u", major, minor); }
    Log("DLSS available %d, start result 0x%08x", can, init);
    if (!can) return init ? init : -1;
    if (!hooks::InstallMarker(g_device, AtMarker)) { Log("could not install the marker"); return -2; }
    if (!g_queries) MakeTimer(); g_started = true;
    return 1;
}
/// 1 = DLSS works on this PC. 0 = not on DirectX 12. Anything negative: an NGX error, see the log.
API int SNU_Start(const wchar_t* dlls, const wchar_t* data) { std::lock_guard<std::mutex> hold(g_lock); return !g_device ? 0 : g_started ? 1 : StartNgx(dlls, data); }
/// Stops NVIDIA's part and starts it with other folders, for the other network of ray reconstruction. No picture that uses it may be on its way to the card any more. 0 = not possible, because its frame generation runs.
API int SNU_Restart(const wchar_t* dlls, const wchar_t* data)
{
    if (dlssg::Started()) return 0; std::lock_guard<std::mutex> hold(g_lock); if (!g_device || !g_started) return 0;
    if (g_feature.handle) NVSDK_NGX_D3D12_ReleaseFeature(g_feature.handle); g_feature = {}; if (g_lightFeature.handle) NVSDK_NGX_D3D12_ReleaseFeature(g_lightFeature.handle); g_lightFeature = {}; for (auto& o : g_old) NVSDK_NGX_D3D12_ReleaseFeature(o.handle); g_old.clear();
    if (g_params) NVSDK_NGX_D3D12_DestroyParameters(g_params); g_params = nullptr; NVSDK_NGX_Result r = NVSDK_NGX_D3D12_Shutdown1(g_device); g_started = false; if (NVSDK_NGX_FAILED(r)) Log("NGX did not stop: 0x%08x", r);
    return StartNgx(dlls, data);
}
/// 1 = ray reconstruction can be used. Asked after SNU_Start.
API int SNU_CanRebuild()
{
    std::lock_guard<std::mutex> hold(g_lock); if (!g_started || !g_params) return 0;
    int can = 0, init = 0; g_params->Get(NVSDK_NGX_Parameter_SuperSamplingDenoising_Available, &can); g_params->Get(NVSDK_NGX_Parameter_SuperSamplingDenoising_FeatureInitResult, &init);
    Log("ray reconstruction available %d, start result 0x%08x", can, init); return can ? 1 : 0;
}
/// 1 = NVIDIA's own frame generation can be used. Asked after SNU_Start.
API int SNU_CanMakeFrames() { { std::lock_guard<std::mutex> hold(g_lock); if (!g_started) return 0; } return (int)dlssg::Start(); } // how many for every real one, 0 to 3
/// Copies one frame's settings; the pointer goes along with the render event.
API void* SNU_Job(const Job* j) { std::lock_guard<std::mutex> hold(g_lock); Job* at = &g_jobs[g_nextJob++ % 64]; *at = *j; return at; }
API void* SNU_RenderEvent() { return (void*)OnRenderEvent; }
API void SNU_GetStats(Stats* s) { auto c = hooks::GetCounts(); std::lock_guard<std::mutex> hold(g_lock); g_stats.markers = c.markers; g_stats.noState = c.listsWithoutState; *s = g_stats; }
API int SNU_TakeLog(char* out, int size) { std::lock_guard<std::mutex> hold(g_lock); g_log += g_log2; g_log2.clear(); int n = (int)g_log.size() < size ? (int)g_log.size() : size; memcpy(out, g_log.data(), n); g_log.erase(0, n); return n; }
