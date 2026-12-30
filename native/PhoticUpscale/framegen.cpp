// See framegen.h. AMD's own files make one frame between two real ones. PhoticFrames.dll is AMD's published source (FidelityFX 1.1.4) with room for up to three; see tools/build-frames.sh.
// This file is compiled against that version's headers, which differ from those of the signed files that fsr.cpp uses.
#include "framegen.h"
#include "dlssg.h"
#include "frame_hooks.h"
#include "hdr.h"
#include "screen_watch.h"
#include <mutex>
#include <string>
#include <vector>
#include <dxgi1_6.h>
#include <wrl/client.h>
#include "ffx_api/ffx_api.h"
#include "ffx_api/ffx_framegeneration.h"
#include "ffx_api/dx12/ffx_api_dx12.h"
#include "bin/see_through_shader.h"
using Microsoft::WRL::ComPtr;

namespace framegen
{
    static struct { PfnFfxCreateContext Create; PfnFfxDestroyContext Destroy; PfnFfxConfigure Configure; PfnFfxQuery Query; PfnFfxDispatch Dispatch; } ffx;
    static bool Load(const wchar_t* folder)
    {
        if (ffx.Create) return true; std::wstring at = std::wstring(folder) + L"\\PhoticFrames.dll";
        HMODULE m = LoadLibraryExW(at.c_str(), nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS); if (!m) { Log("PhoticFrames.dll could not be loaded (%lu)", GetLastError()); return false; }
        ffx.Destroy = (PfnFfxDestroyContext)GetProcAddress(m, "ffxDestroyContext"); ffx.Configure = (PfnFfxConfigure)GetProcAddress(m, "ffxConfigure"); ffx.Query = (PfnFfxQuery)GetProcAddress(m, "ffxQuery"); ffx.Dispatch = (PfnFfxDispatch)GetProcAddress(m, "ffxDispatch");
        if (!ffx.Destroy || !ffx.Configure || !ffx.Query || !ffx.Dispatch) { Log("PhoticFrames.dll is not what was expected"); return false; }
        ffx.Create = (PfnFfxCreateContext)GetProcAddress(m, "ffxCreateContext"); return ffx.Create != nullptr;
    }
    static ffxContext g_chainContext, g_context;
    static ComPtr<IDXGISwapChain4> g_chain;
    static FrameJob g_job, g_now; static FrameStats g_stats; static uint64_t g_frame; static uint32_t g_madeW, g_madeH, g_madeSmallW, g_madeSmallH; static DXGI_FORMAT g_madeFormat;
    // In HDR the picture without HUD is the one that hdr.cpp has turned into what the screen gets.
    static ID3D12Resource* NoHud(const FrameJob& j) { auto* h = hdr::NoHud(); return h ? h : j.noHud; }
    // Two locks. g_lock guards the notes below and is never held while AMD's code runs: that hands work to the card from threads of its own, which
    // comes back to Submitted, and would then wait for us forever. g_busy keeps our own calls to AMD apart.
    static std::mutex g_lock, g_busy; static bool g_on;
    // AMD keeps track of its textures in the order in which commands are written, and Unity writes the next frame before it presents this one. So our
    // part is not written into Unity's list, but into one of our own at the moment Unity hands over the list with the marker.
    struct Pending { ID3D12CommandList* list; FrameJob job; };
    static std::vector<Pending> g_pending; static bool g_fresh; static ComPtr<ID3D12Device> g_device; static ComPtr<ID3D12CommandQueue> g_queue;
    static const int kLists = 8; static ComPtr<ID3D12CommandAllocator> g_allocators[kLists]; static ComPtr<ID3D12GraphicsCommandList> g_lists[kLists]; static ComPtr<ID3D12Fence> g_fence; static uint64_t g_done[kLists], g_value; static int g_at; static HANDLE g_event;
    static void Prepare(const FrameJob& j); static void Submitted(ID3D12CommandQueue* q, UINT n, ID3D12CommandList* const* lists); static void Presenting(IDXGISwapChain* c);

    static void Message(uint32_t type, const wchar_t* text) { char b[400]; WideCharToMultiByte(CP_UTF8, 0, text, -1, b, sizeof b, nullptr, nullptr); b[399] = 0; Log("FSR %s: %s", type == FFX_API_MESSAGE_TYPE_ERROR ? "error" : "warning", b); }
    static bool Ok(ffxReturnCode_t r, const char* what) { if (r == FFX_API_RETURN_OK) return true; g_stats.lastError = r; if (g_stats.failed++ < 8) Log("frame generation: %s failed (%u)", what, r); return false; }

    bool MakeChain(const hooks::SwapChainRequest& q, IDXGISwapChain1** result)
    {
        ComPtr<ID3D12CommandQueue> queue; if (FAILED(q.queue->QueryInterface(IID_PPV_ARGS(&queue)))) return false;
        DXGI_SWAP_CHAIN_DESC1 d = q.desc; DXGI_SWAP_CHAIN_FULLSCREEN_DESC f = q.fullscreen; IDXGISwapChain4* chain = nullptr;
        ffxCreateContextDescFrameGenerationSwapChainForHwndDX12 c = {}; c.header.type = FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_FOR_HWND_DX12;
        c.swapchain = &chain; c.hwnd = q.window; c.desc = &d; c.fullscreenDesc = q.hasFullscreen ? &f : nullptr; c.dxgiFactory = q.factory; c.gameQueue = queue.Get();
        Log("the game asks for a swap chain: %ux%u, format %u, %u buffers, effect %u, flags 0x%x, windowed %d", d.Width, d.Height, d.Format, d.BufferCount, d.SwapEffect, d.Flags, q.hasFullscreen ? f.Windowed : 1);
        if (!Ok(ffx.Create(&g_chainContext, &c.header, nullptr), "taking over the swap chain") || !chain) { g_chainContext = nullptr; return false; }
        g_chain = chain; g_stats.taken++; g_stats.width = d.Width; g_stats.height = d.Height; g_stats.format = d.Format; g_stats.buffers = d.BufferCount;
        g_queue = queue; if (!hooks::InstallSubmit(queue.Get(), Submitted) || !hooks::InstallPresent(chain, Presenting)) Log("frame generation: could not follow the game's frames");
        *result = chain;                        // the reference FSR gave us goes to the game; g_chain holds its own
        return true;
    }

    bool Take(const wchar_t* folder)
    {
        if (!Load(folder)) return false;
        Log("frame generation: waiting for the game's swap chain");
        return true;
    }

    static void Finished();
    // For tests: everything that goes into and comes out of a few made pictures, one after the other in <file>: without HUD, real, the HUD on black and on white (if there, in half floats, so twice as large), made ones.
    static struct { int left = 0, each = 0, at = 0; UINT pitch = 0; UINT64 one = 0; ComPtr<ID3D12Resource> back; } g_dump;
    static void Copy(ID3D12GraphicsCommandList* l, ID3D12Resource* r, D3D12_RESOURCE_STATES state)
    {
        auto d = r->GetDesc(); const int size = d.Format == DXGI_FORMAT_R16G16B16A16_FLOAT || d.Format == DXGI_FORMAT_R16G16B16A16_TYPELESS ? 2 : 1; if (!g_dump.back || (g_dump.at + size) * g_dump.one > g_dump.back->GetDesc().Width) return; D3D12_RESOURCE_BARRIER b = {}; b.Transition = { r, 0, state, D3D12_RESOURCE_STATE_COPY_SOURCE }; l->ResourceBarrier(1, &b);
        D3D12_TEXTURE_COPY_LOCATION from = {}, to = {}; from.pResource = r; from.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX; to.pResource = g_dump.back.Get(); to.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT; to.PlacedFootprint.Offset = g_dump.one * g_dump.at; g_dump.at += size;
        to.PlacedFootprint.Footprint = { size == 2 ? DXGI_FORMAT_R16G16B16A16_FLOAT : d.Format == DXGI_FORMAT_R10G10B10A2_UNORM || d.Format == DXGI_FORMAT_R10G10B10A2_TYPELESS ? DXGI_FORMAT_R10G10B10A2_UNORM : DXGI_FORMAT_R8G8B8A8_UNORM, (UINT)d.Width, d.Height, 1, g_dump.pitch * size }; l->CopyTextureRegion(&to, 0, 0, 0, &from, nullptr);
        std::swap(b.Transition.StateBefore, b.Transition.StateAfter); l->ResourceBarrier(1, &b);
    }
    bool Dump(int pictures)
    {
        std::lock_guard<std::mutex> hold(g_busy); if (!g_chain || !g_device || !g_now.noHud) return false; auto n = g_now.noHud->GetDesc(); g_dump.pitch = ((UINT)n.Width * 4 + 255) & ~255u; g_dump.one = ((UINT64)g_dump.pitch * n.Height + 511) & ~511ull; g_dump.at = 0; g_dump.back.Reset();
        D3D12_HEAP_PROPERTIES h = { D3D12_HEAP_TYPE_READBACK }; D3D12_RESOURCE_DESC b = { D3D12_RESOURCE_DIMENSION_BUFFER, 0, g_dump.one * 9 * pictures, 1, 1, 1, DXGI_FORMAT_UNKNOWN, { 1, 0 }, D3D12_TEXTURE_LAYOUT_ROW_MAJOR };
        if (FAILED(g_device->CreateCommittedResource(&h, D3D12_HEAP_FLAG_NONE, &b, D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&g_dump.back)))) return false; g_dump.left = pictures; return true;
    }
    int Dumped(const wchar_t* file)
    {
        std::lock_guard<std::mutex> hold(g_busy); if (!g_dump.back || g_dump.left) return 0; Finished(); void* p; if (SUCCEEDED(g_dump.back->Map(0, nullptr, &p))) { FILE* o = nullptr; if (!_wfopen_s(&o, file, L"wb") && o) { fwrite(p, 1, g_dump.one * g_dump.at, o); fclose(o); } g_dump.back->Unmap(0, nullptr); }
        g_dump.back.Reset(); return g_dump.at;
    }

    // ---- The HUD over the made pictures, see see_through.hlsl ----
    static ComPtr<ID3D12RootSignature> g_root; static ComPtr<ID3D12PipelineState> g_pipeline; static ComPtr<ID3D12DescriptorHeap> g_heap; static UINT g_step, g_slot; static const UINT kViews = 5, kSlots = 24;
    static bool StartHud()
    {
        if (g_heap) return true; D3D12_DESCRIPTOR_RANGE r[2] = { { D3D12_DESCRIPTOR_RANGE_TYPE_SRV, 4, 0, 0, 0 }, { D3D12_DESCRIPTOR_RANGE_TYPE_UAV, 1, 0, 0, 4 } }; D3D12_ROOT_PARAMETER p[2] = {};
        p[0].ParameterType = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS; p[0].Constants = { 0, 0, 6 }; p[1].ParameterType = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE; p[1].DescriptorTable = { 2, r };
        D3D12_ROOT_SIGNATURE_DESC d = { 2, p, 0, nullptr, D3D12_ROOT_SIGNATURE_FLAG_NONE }; ComPtr<ID3DBlob> b, e; if (FAILED(D3D12SerializeRootSignature(&d, D3D_ROOT_SIGNATURE_VERSION_1, &b, &e)) || FAILED(g_device->CreateRootSignature(0, b->GetBufferPointer(), b->GetBufferSize(), IID_PPV_ARGS(&g_root)))) return false;
        D3D12_COMPUTE_PIPELINE_STATE_DESC c = {}; c.pRootSignature = g_root.Get(); c.CS = { g_Through, sizeof g_Through }; if (FAILED(g_device->CreateComputePipelineState(&c, IID_PPV_ARGS(&g_pipeline)))) return false;
        D3D12_DESCRIPTOR_HEAP_DESC h = { D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV, kViews * kSlots, D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE, 0 }; g_step = g_device->GetDescriptorHandleIncrementSize(h.Type); return SUCCEEDED(g_device->CreateDescriptorHeap(&h, IID_PPV_ARGS(&g_heap)));
    }
    static D3D12_RESOURCE_BARRIER To(ID3D12Resource* r, D3D12_RESOURCE_STATES a, D3D12_RESOURCE_STATES b) { D3D12_RESOURCE_BARRIER t = {}; t.Transition = { r, D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES, a, b }; return t; }
    static bool LooksThrough(const FrameJob& j) { return j.black && j.white && j.debug != 2 && j.debug != 3 && StartHud(); }
    static void LayHud(ID3D12GraphicsCommandList* l, ID3D12Resource* real, const FfxApiResource* made, uint32_t count)
    {
        const auto read = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE; auto b = To(real, D3D12_RESOURCE_STATE_PRESENT, read); l->ResourceBarrier(1, &b);
        ID3D12DescriptorHeap* hs = g_heap.Get(); l->SetDescriptorHeaps(1, &hs); l->SetComputeRootSignature(g_root.Get()); l->SetPipelineState(g_pipeline.Get()); auto d = real->GetDesc(); const bool hdr10 = d.Format == DXGI_FORMAT_R10G10B10A2_UNORM || d.Format == DXGI_FORMAT_R10G10B10A2_TYPELESS;
        const DXGI_FORMAT screen = hdr10 ? DXGI_FORMAT_R10G10B10A2_UNORM : DXGI_FORMAT_R8G8B8A8_UNORM; struct { UINT w, h, hdr; float gamma, dark, white; } k = { (UINT)d.Width, d.Height, hdr10, g_now.gamma > 0 ? g_now.gamma : 1, hdr::Dark(), g_now.hudWhite }; l->SetComputeRoot32BitConstants(0, 6, &k, 0);
        ID3D12Resource* see[4] = { real, NoHud(g_now), g_now.black, g_now.white };
        for (uint32_t i = 0; i < count; i++)
        {
            auto* out = (ID3D12Resource*)made[i].resource; auto cpu = g_heap->GetCPUDescriptorHandleForHeapStart(); cpu.ptr += (SIZE_T)g_slot * kViews * g_step; auto gpu = g_heap->GetGPUDescriptorHandleForHeapStart(); gpu.ptr += (UINT64)g_slot * kViews * g_step; g_slot = (g_slot + 1) % kSlots;
            for (int n = 0; n < 4; n++) { D3D12_SHADER_RESOURCE_VIEW_DESC s = {}; s.Format = n > 1 ? DXGI_FORMAT_R16G16B16A16_FLOAT : screen; s.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2D; s.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING; s.Texture2D.MipLevels = 1; g_device->CreateShaderResourceView(see[n], &s, cpu); cpu.ptr += g_step; }
            D3D12_UNORDERED_ACCESS_VIEW_DESC u = {}; u.Format = screen; u.ViewDimension = D3D12_UAV_DIMENSION_TEXTURE2D; g_device->CreateUnorderedAccessView(out, nullptr, &u, cpu);
            D3D12_RESOURCE_BARRIER w = {}; w.Type = D3D12_RESOURCE_BARRIER_TYPE_UAV; w.UAV.pResource = out; l->ResourceBarrier(1, &w); l->SetComputeRootDescriptorTable(1, gpu); l->Dispatch((k.w + 7) / 8, (k.h + 7) / 8, 1); l->ResourceBarrier(1, &w);
        }
        std::swap(b.Transition.StateBefore, b.Transition.StateAfter); l->ResourceBarrier(1, &b);
    }

    static int g_nvidiaFailed; static bool Nvidia(const FrameJob& j) { return j.nvidia && g_nvidiaFailed < 5; }
    // Called by AMD's swap chain while presenting, when a made-up frame is due.
    static ffxReturnCode_t Make(ffxDispatchDescFrameGeneration* p, void*)
    {
        if (p->reset) g_stats.resetChain++; if (g_now.reset) g_stats.resetGame++; p->reset |= g_now.reset != 0;
        if (Nvidia(g_now))
        {
            auto* list = (ID3D12GraphicsCommandList*)p->commandList; auto* now = (ID3D12Resource*)p->presentColor.resource;
            D3D12_RESOURCE_BARRIER b = {}; b.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION; b.Transition = { now, D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES, D3D12_RESOURCE_STATE_PRESENT, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE }; list->ResourceBarrier(1, &b);
            uint32_t bad = 0; for (uint32_t i = 0; i < p->numGeneratedFrames && !bad; i++) bad = dlssg::Make(list, now, (ID3D12Resource*)p->outputs[i].resource, g_now, i + 1, p->numGeneratedFrames, p->reset);
            std::swap(b.Transition.StateBefore, b.Transition.StateAfter); list->ResourceBarrier(1, &b);
            if (!bad) { g_stats.made += p->numGeneratedFrames; g_nvidiaFailed = 0; return FFX_API_RETURN_OK; }
            g_stats.lastError = bad; g_stats.failed++; if (++g_nvidiaFailed == 5) Log("DLSS frame generation keeps failing, FSR takes over"); return FFX_API_RETURN_ERROR_RUNTIME_ERROR;
        }
        auto* l = (ID3D12GraphicsCommandList*)p->commandList; bool dump = g_dump.left > 0; if (dump) { Copy(l, NoHud(g_now), D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE); Copy(l, (ID3D12Resource*)p->presentColor.resource, D3D12_RESOURCE_STATE_PRESENT); }
        // AMD's code would put the real picture wherever it differs from the one without HUD, and the world would stand still behind see-through parts. So it gets the one without HUD as the real one, and the HUD comes after.
        bool through = LooksThrough(g_now); auto real = p->presentColor; if (through) { p->presentColor = ffxApiGetResourceDX12(NoHud(g_now), FFX_API_RESOURCE_STATE_COMPUTE_READ); if (dump) for (auto* h : { g_now.black, g_now.white }) Copy(l, h, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE); }
        ffxReturnCode_t r = ffx.Dispatch(&g_context, &p->header); p->presentColor = real; if (through && r == FFX_API_RETURN_OK) LayHud(l, (ID3D12Resource*)real.resource, p->outputs, p->numGeneratedFrames);
        if (dump) { for (uint32_t i = 0; i < p->numGeneratedFrames; i++) Copy(l, (ID3D12Resource*)p->outputs[i].resource, D3D12_RESOURCE_STATE_UNORDERED_ACCESS); g_dump.left--; }
        if (r == FFX_API_RETURN_OK) g_stats.made += p->numGeneratedFrames; else Ok(r, "making a frame");
        return r;
    }

    static void Configure(bool on)
    {
        ffxConfigureDescFrameGeneration c = {}; c.header.type = FFX_API_CONFIGURE_DESC_TYPE_FRAMEGENERATION;
        c.swapChain = g_chain.Get(); c.frameGenerationEnabled = on; c.allowAsyncWorkloads = false; c.frameID = g_frame;
        if (on)
        {
            c.frameGenerationCallback = Make; c.HUDLessColor = ffxApiGetResourceDX12(NoHud(g_now), FFX_API_RESOURCE_STATE_COMPUTE_READ);
            auto d = g_now.noHud->GetDesc(); c.generationRect = { 0, 0, (int32_t)d.Width, (int32_t)d.Height };
            c.onlyPresentGenerated = g_now.debug == 1; c.flags = g_now.debug == 2 ? FFX_FRAMEGENERATION_FLAG_DRAW_DEBUG_VIEW : g_now.debug == 4 ? FFX_FRAMEGENERATION_FLAG_DRAW_DEBUG_RESET_INDICATORS : 0; if (g_now.debug == 3) c.HUDLessColor = {};
            uint32_t extra = Nvidia(g_now) ? 1 : g_now.extra < 1 ? 1 : g_now.extra > 3 ? 3 : g_now.extra; c.flags |= extra << 24; g_stats.extra = extra; // how many to make: our addition to AMD's code
        }
        if (Ok(ffx.Configure(&g_context, &c.header), "configuring")) { g_on = on; g_stats.on = on; }
    }

    void Next(const FrameJob& j) { std::lock_guard<std::mutex> hold(g_lock); g_job = j; }
    void AtMarker(ID3D12GraphicsCommandList* list, ID3D12Device* device)
    {
        std::lock_guard<std::mutex> hold(g_lock);
        if (!g_device) g_device = device; if (g_pending.size() > 16) g_pending.erase(g_pending.begin()); g_pending.push_back({ list, g_job });
    }
    static void Submitted(ID3D12CommandQueue* q, UINT n, ID3D12CommandList* const* lists)
    {
        hdr::Submitted(q, n, lists); FrameJob j; bool found = false;
        {
            std::lock_guard<std::mutex> hold(g_lock); if (g_pending.empty() || q != g_queue.Get()) return;
            for (UINT i = 0; i < n && !found; i++) for (size_t k = 0; k < g_pending.size(); k++) if (g_pending[k].list == lists[i]) { j = g_pending[k].job; g_pending.erase(g_pending.begin(), g_pending.begin() + k + 1); found = true; break; }
        }
        if (found) { std::lock_guard<std::mutex> hold(g_busy); Prepare(j); }
    }
    // A frame without a 3D picture, such as while loading: nothing to go by.
    static void Presenting(IDXGISwapChain* c)
    {
        std::lock_guard<std::mutex> hold(g_busy); if (c != g_chain.Get()) return; watch::GameFrame();
        if (!g_fresh && g_context && g_on) { g_frame++; Configure(false); }
        g_fresh = false;
    }
    // AMD only waits for what it has shown. Our own list with its preparations may still run on the card, and would then use textures that are gone: the driver gives up and the game crashes.
    static void Finished() // also used by Dumped
    {
        if (!g_fence || !g_queue || FAILED(g_queue->Signal(g_fence.Get(), ++g_value)) || g_fence->GetCompletedValue() >= g_value) return;
        g_fence->SetEventOnCompletion(g_value, g_event); WaitForSingleObject(g_event, 3000);
    }
    static void Destroy()
    {
        Configure(false); ffxDispatchDescFrameGenerationSwapChainWaitForPresentsDX12 w = {}; w.header.type = FFX_API_DISPATCH_DESC_TYPE_FRAMEGENERATIONSWAPCHAIN_WAIT_FOR_PRESENTS_DX12;
        ffx.Dispatch(&g_chainContext, &w.header); Finished(); ffx.Destroy(&g_context, nullptr); g_context = nullptr; g_stats.resized++;
    }
    void Drop() { std::lock_guard<std::mutex> hold(g_busy); if (g_context) { g_frame++; Destroy(); } }
    static ID3D12GraphicsCommandList* Open()
    {
        if (!g_fence)
        {
            g_event = CreateEventW(nullptr, FALSE, FALSE, nullptr); if (FAILED(g_device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&g_fence)))) return nullptr;
            for (int i = 0; i < kLists; i++)
            {
                if (FAILED(g_device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&g_allocators[i]))) || FAILED(g_device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, g_allocators[i].Get(), nullptr, IID_PPV_ARGS(&g_lists[i])))) return nullptr;
                g_lists[i]->Close();
            }
        }
        g_at = (g_at + 1) % kLists; if (!g_lists[g_at]) return nullptr;
        if (g_fence->GetCompletedValue() < g_done[g_at]) { g_fence->SetEventOnCompletion(g_done[g_at], g_event); WaitForSingleObject(g_event, 2000); }
        if (FAILED(g_allocators[g_at]->Reset()) || FAILED(g_lists[g_at]->Reset(g_allocators[g_at].Get(), nullptr))) return nullptr;
        return g_lists[g_at].Get();
    }

    static void Prepare(const FrameJob& j)
    {
        ID3D12Device* device = g_device.Get();
        if (!g_chain || !j.depth || !j.motion || !j.noHud) return;
        auto d = j.noHud->GetDesc(); DXGI_SWAP_CHAIN_DESC1 now = {}; g_chain->GetDesc1(&now);
        if (now.Width != d.Width || now.Height != d.Height) { if (g_on) { g_frame++; Configure(false); } return; } // the window is changing size
        auto* bare = NoHud(j);
        // Right after HDR output is switched, a job made for the other kind of picture can still come in (in HDR: half floats). AMD's code refuses to start with the two together, and frame generation was off until the next start of the game. So that frame is left out.
        auto bits = [](DXGI_FORMAT f) { return f == DXGI_FORMAT_R10G10B10A2_UNORM || f == DXGI_FORMAT_R10G10B10A2_TYPELESS ? 10 : f >= DXGI_FORMAT_R8G8B8A8_TYPELESS && f <= DXGI_FORMAT_R8G8B8A8_UNORM_SRGB ? 8 : 0; };
        if (bits(bare->GetDesc().Format) != bits(now.Format)) { if (g_on) { g_frame++; Configure(false); } return; }
        if (g_context && (g_madeFormat != now.Format || g_madeW != d.Width || g_madeH != d.Height || g_madeSmallW < j.smallW || g_madeSmallH < j.smallH))
            Destroy();
        if (!g_context)
        {
            ffxCreateBackendDX12Desc b = {}; b.header.type = FFX_API_CREATE_CONTEXT_DESC_TYPE_BACKEND_DX12; b.device = device;
            ffxCreateContextDescFrameGenerationHudless h = {}; h.header.type = FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATION_HUDLESS; h.header.pNext = &b.header; h.hudlessBackBufferFormat = ffxApiGetSurfaceFormatDX12(bare->GetDesc().Format);
            ffxCreateContextDescFrameGeneration c = {}; c.header.type = FFX_API_CREATE_CONTEXT_DESC_TYPE_FRAMEGENERATION; c.header.pNext = &h.header;
            c.flags = FFX_FRAMEGENERATION_ENABLE_DEPTH_INVERTED | (now.Format == DXGI_FORMAT_R10G10B10A2_UNORM ? FFX_FRAMEGENERATION_ENABLE_HIGH_DYNAMIC_RANGE : 0); c.displaySize = { (uint32_t)d.Width, d.Height }; c.maxRenderSize = { (uint32_t)d.Width, d.Height }; c.backBufferFormat = ffxApiGetSurfaceFormatDX12(now.Format);
            if (!Ok(ffx.Create(&g_context, &c.header, nullptr), "starting")) { g_context = nullptr; g_chain.Reset(); return; }
            g_madeW = (uint32_t)d.Width; g_madeH = d.Height; g_madeSmallW = (uint32_t)d.Width; g_madeSmallH = d.Height; g_madeFormat = now.Format;
            ffxQueryGetProviderVersion q = {}; q.header.type = FFX_API_QUERY_DESC_TYPE_GET_PROVIDER_VERSION; ffx.Query(&g_context, &q.header);
            Log("frame generation started: %s, %ux%u, screen format %u, picture without HUD format %u", q.versionName ? q.versionName : "?", g_madeW, g_madeH, now.Format, bare->GetDesc().Format);
        }
        ID3D12GraphicsCommandList* list = Open(); if (!list) return;
        g_now = j; g_fresh = true; g_frame++; Configure(true);
        if (!Nvidia(j))
        {
            ffxDispatchDescFrameGenerationPrepareCameraInfo at = {}; at.header.type = FFX_API_DISPATCH_DESC_TYPE_FRAMEGENERATION_PREPARE_CAMERAINFO; memcpy(at.cameraPosition, j.at, 12); memcpy(at.cameraUp, j.up, 12); memcpy(at.cameraRight, j.right, 12); memcpy(at.cameraForward, j.forward, 12);
            ffxDispatchDescFrameGenerationPrepare p = {}; p.header.type = FFX_API_DISPATCH_DESC_TYPE_FRAMEGENERATION_PREPARE; p.header.pNext = &at.header;
            p.frameID = g_frame; p.commandList = list; p.renderSize = { j.smallW, j.smallH }; p.jitterOffset = { j.jitterX, j.jitterY }; p.motionVectorScale = { j.motionX, j.motionY };
            p.frameTimeDelta = j.deltaMs; p.cameraNear = j.nearest; p.cameraFar = j.farthest; p.cameraFovAngleVertical = j.tall; p.viewSpaceToMetersFactor = 1;
            p.depth = ffxApiGetResourceDX12(j.depth, FFX_API_RESOURCE_STATE_COMPUTE_READ); p.motionVectors = ffxApiGetResourceDX12(j.motion, FFX_API_RESOURCE_STATE_COMPUTE_READ);
            if (Ok(ffx.Dispatch(&g_context, &p.header), "preparing")) g_stats.prepared++;
        }
        list->Close(); ID3D12CommandList* one = list; g_queue->ExecuteCommandLists(1, &one); g_queue->Signal(g_fence.Get(), ++g_value); g_done[g_at] = g_value;
    }
    FrameStats Get() { return g_stats; }
}
