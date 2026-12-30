// See hdr.h.
#include "hdr.h"
#include "screen_watch.h"
#include <atomic>
#include <mutex>
#include <thread>
#include <vector>
#include <wrl/client.h>
#include "bin/hdr_shader.h"
using Microsoft::WRL::ComPtr; using framegen::Log;

namespace hdr
{
    static bool g_frames, g_wantedAtStart; static std::atomic<uint32_t> g_want{ 1 }; static std::atomic<float> g_paper{ 200 }, g_peak{ 500 }, g_dark{ 0 }; static std::atomic<uint32_t> g_pattern{ 0 };
    static HdrStats g_stats; static std::atomic<bool> g_on, g_screenHdr, g_retell;
    static const int kRing = 6, kMost = 4; // lists in flight; screen buffers at most
    static const DXGI_FORMAT kPlain = DXGI_FORMAT_R8G8B8A8_UNORM; // what Unity draws into, read as it is stored

    // ---- What monitor is the window on, and is Windows showing it in HDR? Asked on a thread of its own, because the answer can take milliseconds. ----
    static float White(const wchar_t* name)
    {
        UINT32 np = 0, nm = 0; if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, &np, &nm)) return 0;
        std::vector<DISPLAYCONFIG_PATH_INFO> p(np); std::vector<DISPLAYCONFIG_MODE_INFO> m(nm); if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, &np, p.data(), &nm, m.data(), nullptr)) return 0;
        for (UINT32 i = 0; i < np; i++)
        {
            DISPLAYCONFIG_SOURCE_DEVICE_NAME s = {}; s.header = { DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME, sizeof s, p[i].sourceInfo.adapterId, p[i].sourceInfo.id }; if (DisplayConfigGetDeviceInfo(&s.header) || wcscmp(s.viewGdiDeviceName, name)) continue;
            DISPLAYCONFIG_SDR_WHITE_LEVEL w = {}; w.header = { DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL, sizeof w, p[i].targetInfo.adapterId, p[i].targetInfo.id }; if (!DisplayConfigGetDeviceInfo(&w.header)) return w.SDRWhiteLevel / 1000.0f * 80;
        }
        return 0;
    }
    static bool Look(IDXGIFactory1* f, HMONITOR monitor)
    {
        ComPtr<IDXGIAdapter1> a; for (UINT i = 0; f->EnumAdapters1(i, &a) == S_OK; i++)
        {
            ComPtr<IDXGIOutput> o; for (UINT k = 0; a->EnumOutputs(k, &o) == S_OK; k++)
            {
                ComPtr<IDXGIOutput6> o6; DXGI_OUTPUT_DESC1 d; if (FAILED(o.As(&o6)) || FAILED(o6->GetDesc1(&d)) || d.Monitor != monitor) continue;
                bool on = d.ColorSpace == DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020; g_stats.screenPeak = d.MaxLuminance; g_stats.screenWhole = d.MaxFullFrameLuminance; g_stats.screenDark = d.MinLuminance; g_stats.screenWhite = White(d.DeviceName); g_stats.screenHdr = on; g_screenHdr = on; return true;
            }
        }
        return false;
    }
    bool Possible() // some monitor can do HDR, on or not
    {
        UINT32 np = 0, nm = 0; if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, &np, &nm)) return false;
        std::vector<DISPLAYCONFIG_PATH_INFO> p(np); std::vector<DISPLAYCONFIG_MODE_INFO> m(nm); if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, &np, p.data(), &nm, m.data(), nullptr)) return false;
        for (UINT32 i = 0; i < np; i++) { DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO c = {}; c.header = { DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO, sizeof c, p[i].targetInfo.adapterId, p[i].targetInfo.id }; if (!DisplayConfigGetDeviceInfo(&c.header) && c.advancedColorSupported) return true; }
        return false;
    }
    int Ask()
    {
        if (!g_stats.taken) { ComPtr<IDXGIFactory1> f; HWND at = GetActiveWindow(); if (SUCCEEDED(CreateDXGIFactory1(IID_PPV_ARGS(&f)))) Look(f.Get(), MonitorFromWindow(at ? at : GetForegroundWindow(), MONITOR_DEFAULTTOPRIMARY)); }
        return g_screenHdr ? 2 : Possible() ? 1 : 0;
    }
    static void Watch(HWND window)
    {
        ComPtr<IDXGIFactory1> f; HMONITOR at = nullptr; int turn = 0;
        while (IsWindow(window))
        {
            HMONITOR now = MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST);
            if (!f || !f->IsCurrent() || now != at || ++turn >= 8) { f.Reset(); turn = 0; if (SUCCEEDED(CreateDXGIFactory1(IID_PPV_ARGS(&f))) && Look(f.Get(), now)) at = now; } // the slider for ordinary white tells nobody that it moved
            Sleep(500);
        }
    }

    // ---- The screen as the game sees it ----
    class Screen final : public IDXGISwapChain4
    {
    public:
        ComPtr<IDXGISwapChain4> in; ComPtr<ID3D12CommandQueue> queue; ComPtr<ID3D12Device> device; HWND window; DXGI_FORMAT plainFormat; std::atomic<ULONG> refs{ 1 };
        ComPtr<ID3D12Resource> fake[kMost], real[kMost], out, bare, kept; UINT used = 0, count = 0, turn = 0, w = 0, h = 0; bool broken = false, tried = false;
        ComPtr<ID3D12RootSignature> root; ComPtr<ID3D12PipelineState> pipeline; ComPtr<ID3D12DescriptorHeap> heap; UINT step = 0;
        ComPtr<ID3D12CommandAllocator> allocators[kRing]; ComPtr<ID3D12GraphicsCommandList> lists[kRing]; uint64_t done[kRing] = {}, value = 0; int at = 0; ComPtr<ID3D12Fence> fence; HANDLE event = nullptr;
        bool fresh = false; std::recursive_mutex lock; // guards all of the above; not held while the real screen presents

        // Nothing of the card may still use the old buffers.
        void Idle() { if (!fence) return; if (SUCCEEDED(queue->Signal(fence.Get(), ++value)) && fence->GetCompletedValue() < value) { fence->SetEventOnCompletion(value, event); WaitForSingleObject(event, 3000); } }
        bool Start()
        {
            D3D12_DESCRIPTOR_RANGE r[2] = { { D3D12_DESCRIPTOR_RANGE_TYPE_SRV, 3, 0, 0, 0 }, { D3D12_DESCRIPTOR_RANGE_TYPE_UAV, 3, 0, 0, 3 } }; D3D12_ROOT_PARAMETER p[2] = {};
            p[0].ParameterType = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS; p[0].Constants = { 0, 0, 9 }; p[1].ParameterType = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE; p[1].DescriptorTable = { 2, r };
            D3D12_ROOT_SIGNATURE_DESC d = { 2, p, 0, nullptr, D3D12_ROOT_SIGNATURE_FLAG_NONE }; ComPtr<ID3DBlob> b, e; if (FAILED(D3D12SerializeRootSignature(&d, D3D_ROOT_SIGNATURE_VERSION_1, &b, &e)) || FAILED(device->CreateRootSignature(0, b->GetBufferPointer(), b->GetBufferSize(), IID_PPV_ARGS(&root)))) return false;
            D3D12_COMPUTE_PIPELINE_STATE_DESC c = {}; c.pRootSignature = root.Get(); c.CS = { g_Main, sizeof g_Main }; if (FAILED(device->CreateComputePipelineState(&c, IID_PPV_ARGS(&pipeline)))) return false;
            D3D12_DESCRIPTOR_HEAP_DESC hd = { D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV, 6 * 2 * kRing, D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE, 0 }; if (FAILED(device->CreateDescriptorHeap(&hd, IID_PPV_ARGS(&heap)))) return false; step = device->GetDescriptorHandleIncrementSize(hd.Type);
            event = CreateEventW(nullptr, FALSE, FALSE, nullptr); if (FAILED(device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence)))) return false;
            for (int i = 0; i < kRing; i++) { if (FAILED(device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&allocators[i]))) || FAILED(device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, allocators[i].Get(), nullptr, IID_PPV_ARGS(&lists[i])))) return false; lists[i]->Close(); }
            return true;
        }
        HRESULT Fetch() // the real buffers, after every change of size or format
        {
            DXGI_SWAP_CHAIN_DESC1 d; in->GetDesc1(&d); count = d.BufferCount; if (count > kMost) return E_FAIL; w = d.Width; h = d.Height; g_stats.width = w; g_stats.height = h; g_stats.format = d.Format; fresh = false;
            for (UINT i = 0; i < count; i++) { HRESULT hr = in->GetBuffer(i, IID_PPV_ARGS(&real[i])); if (FAILED(hr)) return hr; }
            out.Reset(); bare.Reset(); kept.Reset(); if (d.Format != DXGI_FORMAT_R10G10B10A2_UNORM) return S_OK;
            D3D12_HEAP_PROPERTIES hp = { D3D12_HEAP_TYPE_DEFAULT }; D3D12_RESOURCE_DESC t = {}; t.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D; t.Width = w; t.Height = h; t.DepthOrArraySize = t.MipLevels = 1; t.Format = d.Format; t.SampleDesc.Count = 1; t.Flags = D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
            HRESULT hr = device->CreateCommittedResource(&hp, D3D12_HEAP_FLAG_NONE, &t, D3D12_RESOURCE_STATE_COPY_SOURCE, nullptr, IID_PPV_ARGS(&out)); if (FAILED(hr)) return hr;
            hr = device->CreateCommittedResource(&hp, D3D12_HEAP_FLAG_NONE, &t, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, nullptr, IID_PPV_ARGS(&bare)); if (FAILED(hr)) return hr;
            t.Format = kPlain; return device->CreateCommittedResource(&hp, D3D12_HEAP_FLAG_NONE, &t, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, nullptr, IID_PPV_ARGS(&kept));
        }
        HRESULT Fakes()
        {
            for (auto& f : fake) f.Reset(); turn = 0; D3D12_HEAP_PROPERTIES hp = { D3D12_HEAP_TYPE_DEFAULT }; D3D12_RESOURCE_DESC t = {}; t.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D; t.Width = w; t.Height = h; t.DepthOrArraySize = t.MipLevels = 1; t.Format = plainFormat; t.SampleDesc.Count = 1; t.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
            D3D12_CLEAR_VALUE c = { plainFormat, { 0, 0, 0, 1 } }; for (UINT i = 0; i < count; i++) { HRESULT hr = device->CreateCommittedResource(&hp, D3D12_HEAP_FLAG_NONE, &t, D3D12_RESOURCE_STATE_PRESENT, &c, IID_PPV_ARGS(&fake[i])); if (FAILED(hr)) return hr; fake[i]->SetName(L"Photic screen buffer for the game"); }
            return S_OK;
        }
        void Colours(bool on)
        {
            HRESULT hr = in->SetColorSpace1(on ? DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020 : DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709); if (FAILED(hr)) { g_stats.failed++; g_stats.lastError = hr; Log("HDR output: colour space refused (0x%08x)", hr); }
            if (on) Tell(); g_retell = false;
        }
        void Tell() // the screen, and whoever records the picture: how bright it gets
        {
            { DXGI_HDR_METADATA_HDR10 m = { { 32000, 16500 }, { 15000, 30000 }, { 7500, 3000 }, { 15635, 16450 }, (UINT)g_peak, 0, (UINT16)g_peak, (UINT16)g_paper }; m.MaxMasteringLuminance = (UINT)g_peak; in->SetHDRMetaData(DXGI_HDR_METADATA_TYPE_HDR10, sizeof m, &m); }
        }
        void Switch(bool on)
        {
            framegen::Drop(); Idle(); for (auto& r : real) r.Reset(); out.Reset(); bare.Reset(); kept.Reset(); DXGI_SWAP_CHAIN_DESC1 d; in->GetDesc1(&d);
            HRESULT hr = in->ResizeBuffers(0, 0, 0, on ? DXGI_FORMAT_R10G10B10A2_UNORM : plainFormat, d.Flags); if (SUCCEEDED(hr)) { g_on = on; g_stats.switched++; } else { g_stats.failed++; g_stats.lastError = hr; g_want = 0; }
            Log("HDR output: screen buffers are now %s (0x%08x)", g_on ? "HDR10" : "SDR", hr); hr = Fetch(); if (FAILED(hr)) { broken = true; g_stats.lastError = hr; Log("HDR output: no screen buffers (0x%08x)", hr); return; } Colours(g_on); g_stats.on = g_on;
        }

        ID3D12GraphicsCommandList* Open()
        {
            at = (at + 1) % kRing; if (fence->GetCompletedValue() < done[at]) { fence->SetEventOnCompletion(done[at], event); WaitForSingleObject(event, 3000); }
            return SUCCEEDED(allocators[at]->Reset()) && SUCCEEDED(lists[at]->Reset(allocators[at].Get(), nullptr)) ? lists[at].Get() : nullptr;
        }
        void Send(ID3D12GraphicsCommandList* l) { l->Close(); ID3D12CommandList* one = l; queue->ExecuteCommandLists(1, &one); queue->Signal(fence.Get(), ++value); done[at] = value; }
        static D3D12_RESOURCE_BARRIER To(ID3D12Resource* r, D3D12_RESOURCE_STATES a, D3D12_RESOURCE_STATES b) { D3D12_RESOURCE_BARRIER t = {}; t.Transition = { r, D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES, a, b }; return t; }
        struct Seen { ID3D12Resource* r; DXGI_FORMAT format; };
        // Into "out", "bare" and "kept". Leaves the pictures in the state they were in.
        void Encode(ID3D12GraphicsCommandList* l, const Seen (&see)[3], float white, float peak, uint32_t seed, uint32_t flags, float gamma = 1)
        {
            auto cpu = heap->GetCPUDescriptorHandleForHeapStart(); cpu.ptr += used * step; auto gpu = heap->GetGPUDescriptorHandleForHeapStart(); gpu.ptr += used * step; used = (used + 6) % (6 * 2 * kRing);
            for (auto& p : see) { D3D12_SHADER_RESOURCE_VIEW_DESC s = {}; s.Format = p.format; s.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2D; s.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING; s.Texture2D.MipLevels = 1; device->CreateShaderResourceView(p.r, &s, cpu); cpu.ptr += step; }
            ID3D12Resource* write[3] = { out.Get(), bare.Get(), kept.Get() }; D3D12_RESOURCE_BARRIER b[3]; const auto read = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE; bool over = (flags & 8) != 0; // then "kept" is read, and only "out" is written
            for (int i = 0; i < 3; i++) { D3D12_UNORDERED_ACCESS_VIEW_DESC u = {}; u.Format = i == 2 ? kPlain : DXGI_FORMAT_R10G10B10A2_UNORM; u.ViewDimension = D3D12_UAV_DIMENSION_TEXTURE2D; device->CreateUnorderedAccessView(over && i == 2 ? nullptr : write[i], nullptr, &u, cpu); cpu.ptr += step; b[i] = To(write[i], i ? read : D3D12_RESOURCE_STATE_COPY_SOURCE, D3D12_RESOURCE_STATE_UNORDERED_ACCESS); }
            UINT n = over ? 1 : 3; l->ResourceBarrier(n, b); ID3D12DescriptorHeap* hs = heap.Get(); l->SetDescriptorHeaps(1, &hs); l->SetComputeRootSignature(root.Get()); l->SetPipelineState(pipeline.Get());
            struct { UINT w, h; float white, peak; UINT seed, flags; float gamma, dark; UINT pattern; } k = { w, h, white, peak, seed, flags, gamma, g_dark, g_pattern }; l->SetComputeRoot32BitConstants(0, 9, &k, 0); l->SetComputeRootDescriptorTable(1, gpu); l->Dispatch((w + 7) / 8, (h + 7) / 8, 1);
            for (auto& x : b) std::swap(x.Transition.StateBefore, x.Transition.StateAfter); l->ResourceBarrier(n, b);
        }
        // The finished 3D picture with HUD, right after the game has sent the commands that draw it.
        void Take(const HdrJob& j)
        {
            std::lock_guard<std::recursive_mutex> hold(lock); if (broken || !g_on || !out || !j.picture || !j.noHud || !j.plain) return;
            for (auto* r : { j.picture, j.noHud, j.plain }) { auto d = r->GetDesc(); if (d.Width != w || d.Height != h) return; }
            auto* l = Open(); if (!l) return; const auto half = DXGI_FORMAT_R16G16B16A16_FLOAT; Encode(l, { { j.picture, half }, { j.noHud, half }, { j.plain, kPlain } }, j.white, j.peak, j.seed, 6, j.gamma > 0 ? j.gamma : 1); Send(l); fresh = true; g_stats.shown++;
        }
        void Finish()
        {
            std::lock_guard<std::recursive_mutex> hold(lock); if (broken) return; bool want = g_want && g_screenHdr; if (want != g_on) { Switch(want); if (broken) return; } if (g_on && g_retell.exchange(false)) Tell();
            auto* l = Open(); if (!l) return; auto* to = real[in->GetCurrentBackBufferIndex()].Get(); auto* from = fake[turn].Get(); const auto rest = D3D12_RESOURCE_STATE_PRESENT;
            if (g_on)
            {
                auto b = To(from, rest, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE); l->ResourceBarrier(1, &b); auto* was = fresh ? kept.Get() : from;
                Encode(l, { { from, kPlain }, { was, kPlain }, { was, kPlain } }, g_paper, g_peak, (uint32_t)value, fresh ? 9 : 1); if (!fresh) g_stats.plain++;
                std::swap(b.Transition.StateBefore, b.Transition.StateAfter); l->ResourceBarrier(1, &b);
                b = To(to, rest, D3D12_RESOURCE_STATE_COPY_DEST); l->ResourceBarrier(1, &b); l->CopyResource(to, out.Get()); std::swap(b.Transition.StateBefore, b.Transition.StateAfter); l->ResourceBarrier(1, &b);
            }
            else
            {
                D3D12_RESOURCE_BARRIER b[2] = { To(to, rest, D3D12_RESOURCE_STATE_COPY_DEST), To(from, rest, D3D12_RESOURCE_STATE_COPY_SOURCE) }; l->ResourceBarrier(2, b); l->CopyResource(to, from);
                for (auto& x : b) std::swap(x.Transition.StateBefore, x.Transition.StateAfter); l->ResourceBarrier(2, b);
            }
            Send(l); fresh = false; turn = (turn + 1) % count;
        }

        HRESULT STDMETHODCALLTYPE QueryInterface(REFIID i, void** o) override
        {
            if (!o) return E_POINTER; if (i == __uuidof(IUnknown) || i == __uuidof(IDXGIObject) || i == __uuidof(IDXGIDeviceSubObject) || i == __uuidof(IDXGISwapChain) || i == __uuidof(IDXGISwapChain1) || i == __uuidof(IDXGISwapChain2) || i == __uuidof(IDXGISwapChain3) || i == __uuidof(IDXGISwapChain4)) { *o = static_cast<IDXGISwapChain4*>(this); AddRef(); return S_OK; }
            return in->QueryInterface(i, o);
        }
        ULONG STDMETHODCALLTYPE AddRef() override { return ++refs; }
        ULONG STDMETHODCALLTYPE Release() override;
        HRESULT STDMETHODCALLTYPE SetPrivateData(REFGUID a, UINT b, const void* c) override { return in->SetPrivateData(a, b, c); }
        HRESULT STDMETHODCALLTYPE SetPrivateDataInterface(REFGUID a, const IUnknown* b) override { return in->SetPrivateDataInterface(a, b); }
        HRESULT STDMETHODCALLTYPE GetPrivateData(REFGUID a, UINT* b, void* c) override { return in->GetPrivateData(a, b, c); }
        HRESULT STDMETHODCALLTYPE GetParent(REFIID a, void** b) override { return in->GetParent(a, b); }
        HRESULT STDMETHODCALLTYPE GetDevice(REFIID a, void** b) override { return in->GetDevice(a, b); }
        HRESULT STDMETHODCALLTYPE Present(UINT s, UINT f) override { if (!(f & DXGI_PRESENT_TEST)) Finish(); return in->Present(s, f); }
        HRESULT STDMETHODCALLTYPE Present1(UINT s, UINT f, const DXGI_PRESENT_PARAMETERS* p) override { if (!(f & DXGI_PRESENT_TEST)) Finish(); return in->Present1(s, f, p); }
        HRESULT STDMETHODCALLTYPE GetBuffer(UINT i, REFIID a, void** o) override { std::lock_guard<std::recursive_mutex> hold(lock); return i < count && fake[i] ? fake[i]->QueryInterface(a, o) : DXGI_ERROR_INVALID_CALL; }
        HRESULT STDMETHODCALLTYPE SetFullscreenState(BOOL a, IDXGIOutput* b) override { return in->SetFullscreenState(a, b); }
        HRESULT STDMETHODCALLTYPE GetFullscreenState(BOOL* a, IDXGIOutput** b) override { return in->GetFullscreenState(a, b); }
        HRESULT STDMETHODCALLTYPE GetDesc(DXGI_SWAP_CHAIN_DESC* d) override { HRESULT hr = in->GetDesc(d); if (SUCCEEDED(hr)) d->BufferDesc.Format = plainFormat; return hr; }
        HRESULT STDMETHODCALLTYPE ResizeBuffers(UINT n, UINT a, UINT b, DXGI_FORMAT f, UINT flags) override
        {
            std::lock_guard<std::recursive_mutex> hold(lock); framegen::Drop(); Idle(); for (auto& r : real) r.Reset(); for (auto& r : fake) r.Reset(); out.Reset(); bare.Reset(); kept.Reset(); if (f != DXGI_FORMAT_UNKNOWN) plainFormat = f;
            HRESULT hr = in->ResizeBuffers(n, a, b, g_on ? DXGI_FORMAT_R10G10B10A2_UNORM : plainFormat, flags); HRESULT got = Fetch(); if (SUCCEEDED(got)) got = Fakes(); broken = FAILED(got); if (g_on) Colours(true); if (FAILED(hr)) Log("HDR output: a new size was refused (0x%08x)", hr); return FAILED(hr) ? hr : got;
        }
        HRESULT STDMETHODCALLTYPE ResizeTarget(const DXGI_MODE_DESC* d) override { return in->ResizeTarget(d); }
        HRESULT STDMETHODCALLTYPE GetContainingOutput(IDXGIOutput** o) override { return in->GetContainingOutput(o); }
        HRESULT STDMETHODCALLTYPE GetFrameStatistics(DXGI_FRAME_STATISTICS* s) override { return in->GetFrameStatistics(s); }
        HRESULT STDMETHODCALLTYPE GetLastPresentCount(UINT* n) override { return in->GetLastPresentCount(n); }
        HRESULT STDMETHODCALLTYPE GetDesc1(DXGI_SWAP_CHAIN_DESC1* d) override { HRESULT hr = in->GetDesc1(d); if (SUCCEEDED(hr)) d->Format = plainFormat; return hr; }
        HRESULT STDMETHODCALLTYPE GetFullscreenDesc(DXGI_SWAP_CHAIN_FULLSCREEN_DESC* d) override { return in->GetFullscreenDesc(d); }
        HRESULT STDMETHODCALLTYPE GetHwnd(HWND* w_) override { return in->GetHwnd(w_); }
        HRESULT STDMETHODCALLTYPE GetCoreWindow(REFIID a, void** b) override { return in->GetCoreWindow(a, b); }
        BOOL STDMETHODCALLTYPE IsTemporaryMonoSupported() override { return in->IsTemporaryMonoSupported(); }
        HRESULT STDMETHODCALLTYPE GetRestrictToOutput(IDXGIOutput** o) override { return in->GetRestrictToOutput(o); }
        HRESULT STDMETHODCALLTYPE SetBackgroundColor(const DXGI_RGBA* c) override { return in->SetBackgroundColor(c); }
        HRESULT STDMETHODCALLTYPE GetBackgroundColor(DXGI_RGBA* c) override { return in->GetBackgroundColor(c); }
        HRESULT STDMETHODCALLTYPE SetRotation(DXGI_MODE_ROTATION r) override { return in->SetRotation(r); }
        HRESULT STDMETHODCALLTYPE GetRotation(DXGI_MODE_ROTATION* r) override { return in->GetRotation(r); }
        HRESULT STDMETHODCALLTYPE SetSourceSize(UINT a, UINT b) override { return in->SetSourceSize(a, b); }
        HRESULT STDMETHODCALLTYPE GetSourceSize(UINT* a, UINT* b) override { return in->GetSourceSize(a, b); }
        HRESULT STDMETHODCALLTYPE SetMaximumFrameLatency(UINT n) override { return in->SetMaximumFrameLatency(n); }
        HRESULT STDMETHODCALLTYPE GetMaximumFrameLatency(UINT* n) override { return in->GetMaximumFrameLatency(n); }
        HANDLE STDMETHODCALLTYPE GetFrameLatencyWaitableObject() override { return in->GetFrameLatencyWaitableObject(); }
        HRESULT STDMETHODCALLTYPE SetMatrixTransform(const DXGI_MATRIX_3X2_F* m) override { return in->SetMatrixTransform(m); }
        HRESULT STDMETHODCALLTYPE GetMatrixTransform(DXGI_MATRIX_3X2_F* m) override { return in->GetMatrixTransform(m); }
        UINT STDMETHODCALLTYPE GetCurrentBackBufferIndex() override { std::lock_guard<std::recursive_mutex> hold(lock); return turn; }
        HRESULT STDMETHODCALLTYPE CheckColorSpaceSupport(DXGI_COLOR_SPACE_TYPE c, UINT* s) override { return in->CheckColorSpaceSupport(c, s); }
        HRESULT STDMETHODCALLTYPE SetColorSpace1(DXGI_COLOR_SPACE_TYPE) override { return S_OK; } // ours to choose
        HRESULT STDMETHODCALLTYPE ResizeBuffers1(UINT n, UINT a, UINT b, DXGI_FORMAT f, UINT flags, const UINT*, IUnknown* const*) override { return ResizeBuffers(n, a, b, f, flags); }
        HRESULT STDMETHODCALLTYPE SetHDRMetaData(DXGI_HDR_METADATA_TYPE, UINT, void*) override { return S_OK; }
    };
    static Screen* g_screen; static std::mutex g_lock; // guards g_screen and the notes on the marker
    ULONG STDMETHODCALLTYPE Screen::Release() { ULONG r = --refs; if (!r) { { std::lock_guard<std::mutex> hold(g_lock); if (g_screen == this) g_screen = nullptr; } g_on = false; g_stats.on = 0; Idle(); delete this; } return r; }

    static bool Make(const hooks::SwapChainRequest& q, IDXGISwapChain1** result)
    {
        hooks::SwapChainRequest r = q; ComPtr<ID3D12CommandQueue> queue; if (FAILED(q.queue->QueryInterface(IID_PPV_ARGS(&queue)))) return false; IDXGISwapChain1* made = nullptr;
        if (g_wantedAtStart)
        {
            ComPtr<IDXGIFactory1> f; if (SUCCEEDED(CreateDXGIFactory1(IID_PPV_ARGS(&f)))) Look(f.Get(), MonitorFromWindow(q.window, MONITOR_DEFAULTTONEAREST));
            if (g_want && g_screenHdr) r.desc.Format = DXGI_FORMAT_R10G10B10A2_UNORM; // from the start: Windows puts Auto HDR onto a screen buffer when it is made
        }
        if (g_frames && framegen::MakeChain(r, &made)) {}
        else
        {
            g_frames = false; if (!g_wantedAtStart) return false; ComPtr<IDXGIFactory2> f2; if (FAILED(q.factory->QueryInterface(IID_PPV_ARGS(&f2)))) return false;
            HRESULT hr = f2->CreateSwapChainForHwnd(q.queue, q.window, &r.desc, q.hasFullscreen ? &r.fullscreen : nullptr, nullptr, &made); if (FAILED(hr) || !made) { Log("HDR output: no swap chain (0x%08x)", hr); return false; }
        }
        if (!g_wantedAtStart) { *result = made; return true; }
        auto* s = new Screen(); s->queue = queue; s->window = q.window; s->plainFormat = q.desc.Format; s->device.Reset(); queue->GetDevice(IID_PPV_ARGS(&s->device)); bool ok = SUCCEEDED(made->QueryInterface(IID_PPV_ARGS(&s->in))) && s->Start(); g_on = ok && r.desc.Format == DXGI_FORMAT_R10G10B10A2_UNORM;
        ok = ok && SUCCEEDED(s->Fetch()) && SUCCEEDED(s->Fakes()); made->Release();
        if (!ok) { Log("HDR output: could not start, the game gets the screen itself"); g_on = false; delete s; return false; } // its screen buffers are gone by now, so the game can ask again
        s->Colours(g_on); g_stats.on = g_on; g_stats.taken++; { std::lock_guard<std::mutex> hold(g_lock); g_screen = s; } if (!g_frames) hooks::InstallSubmit(queue.Get(), Submitted);
        Log("HDR output: screen %s, %ux%u, peak %.0f nits, ordinary white %.0f nits", g_on ? "HDR10" : "SDR", s->w, s->h, g_stats.screenPeak, g_stats.screenWhite); std::thread(Watch, q.window).detach(); *result = s; return true;
    }
    bool Take(const wchar_t* folder, bool frames, bool wanted)
    {
        g_frames = frames && framegen::Take(folder); g_wantedAtStart = wanted; if (!g_frames && !wanted) return false;
        hooks::WhenMade(watch::Follow); if (!hooks::InstallSwapChain(Make)) { Log("could not watch for the swap chain"); return false; } return true;
    }

    // ---- The 3D picture ----
    struct Pending { ID3D12CommandList* list; HdrJob job; }; static std::vector<Pending> g_pending; static HdrJob g_job;
    void Look(uint32_t want, float paper, float peak, float dark, uint32_t pattern) { g_want = want; g_dark = dark; g_pattern = pattern; bool white = g_paper.exchange(paper) != paper, top = g_peak.exchange(peak) != peak; if (white || top) g_retell = true; }
    void Next(const HdrJob& j) { std::lock_guard<std::mutex> hold(g_lock); g_job = j; }
    void AtMarker(ID3D12GraphicsCommandList* list) { std::lock_guard<std::mutex> hold(g_lock); if (g_pending.size() > 16) g_pending.erase(g_pending.begin()); g_pending.push_back({ list, g_job }); }
    void Submitted(ID3D12CommandQueue* q, UINT n, ID3D12CommandList* const* lists)
    {
        HdrJob j; bool found = false; Screen* s;
        {
            std::lock_guard<std::mutex> hold(g_lock); s = g_screen; if (g_pending.empty() || !s || q != s->queue.Get()) return;
            for (UINT i = 0; i < n && !found; i++) for (size_t k = 0; k < g_pending.size(); k++) if (g_pending[k].list == lists[i]) { j = g_pending[k].job; g_pending.erase(g_pending.begin(), g_pending.begin() + k + 1); found = true; break; }
        }
        if (found) s->Take(j);
    }
    bool On() { return g_on; }
    ID3D12Resource* NoHud() { std::lock_guard<std::mutex> hold(g_lock); return g_on && g_screen ? g_screen->bare.Get() : nullptr; }
    float Dark() { return g_dark; }
    HdrStats Get() { return g_stats; }
}
