// See screen_watch.h.
#include "screen_watch.h"
#include "frame_hooks.h"
#include <atomic>
#include <cstdio>
#include <mutex>
#include <string>
#include <thread>
#include <vector>
#include <wrl/client.h>
using Microsoft::WRL::ComPtr;

namespace watch
{
    static const GUID kNote = { 0x2f0d9c1e, 0x7a43, 0x4b0b, { 0x9e, 0x55, 0x31, 0x6c, 0x0a, 0x8d, 0x42, 0xb7 } };   // the same in FrameInterpolationSwapchainDX12.cpp
    static std::atomic<uint32_t> g_real, g_made, g_plain, g_seen, g_game;
    static IDXGISwapChain3* g_chain; static ID3D12CommandQueue* g_queue;    // not held: they live as long as the window
    static int64_t Now() { LARGE_INTEGER t; QueryPerformanceCounter(&t); return t.QuadPart; }

    // kind: as in FrameNote; 4 = plain, 10 = the game handed a frame over, 11 = the screen showed picture "id" at "in", 12 = the same as told by a refresh without a new picture
    struct Line { uint32_t kind, id; int64_t in, out, begun, ready, target; uint32_t sync, flags; int32_t strip; uint32_t refresh, result; };
    static std::mutex g_lock; static std::vector<Line> g_lines; static std::atomic<bool> g_on; static std::thread g_asker;
    static const UINT kRing = 8; static UINT g_rows = 16;
    static bool g_whole; static int g_strips, g_strip; static UINT g_pitch, g_width; static DXGI_FORMAT g_format; static ComPtr<ID3D12Resource> g_back, g_times; static ComPtr<ID3D12QueryHeap> g_queries;
    static ComPtr<ID3D12CommandAllocator> g_allocators[kRing]; static ComPtr<ID3D12GraphicsCommandList> g_list; static ComPtr<ID3D12Fence> g_fence; static uint64_t g_value; static HANDLE g_event;

    static bool Prepare(int strips) // below 0: that many, but each six pictures a strip further down, so that a still picture comes out whole
    {
        g_whole = strips < 0; strips = strips < 0 ? -strips : strips; g_rows = strips > 2000 ? 1 : 16; // many: one row each, to look for black pictures over minutes
        ComPtr<ID3D12Device> d; if (!g_chain || !g_queue || FAILED(g_queue->GetDevice(IID_PPV_ARGS(&d)))) return false; DXGI_SWAP_CHAIN_DESC1 s; g_chain->GetDesc1(&s);
        g_width = s.Width; g_format = s.Format; g_pitch = (s.Width * 4 + 255) & ~255u; g_strips = strips; g_strip = 0; g_back.Reset(); g_times.Reset(); g_queries.Reset(); if (!strips) return true;
        D3D12_HEAP_PROPERTIES h = { D3D12_HEAP_TYPE_READBACK }; D3D12_RESOURCE_DESC b = { D3D12_RESOURCE_DIMENSION_BUFFER, 0, (UINT64)g_pitch * g_rows * strips, 1, 1, 1, DXGI_FORMAT_UNKNOWN, { 1, 0 }, D3D12_TEXTURE_LAYOUT_ROW_MAJOR };
        if (FAILED(d->CreateCommittedResource(&h, D3D12_HEAP_FLAG_NONE, &b, D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&g_back)))) return false;
        b.Width = 8ull * strips; if (FAILED(d->CreateCommittedResource(&h, D3D12_HEAP_FLAG_NONE, &b, D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&g_times)))) return false;
        D3D12_QUERY_HEAP_DESC q = { D3D12_QUERY_HEAP_TYPE_TIMESTAMP, (UINT)strips }; if (FAILED(d->CreateQueryHeap(&q, IID_PPV_ARGS(&g_queries)))) return false;
        if (g_list) return true;
        for (auto& a : g_allocators) if (FAILED(d->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&a)))) return false;
        if (FAILED(d->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, g_allocators[0].Get(), nullptr, IID_PPV_ARGS(&g_list)))) return false; g_list->Close();
        g_event = CreateEventW(nullptr, FALSE, FALSE, nullptr); return SUCCEEDED(d->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&g_fence)));
    }
    // A few rows from the middle of the picture that is about to go out, on the queue that shows it.
    static int Strip()
    {
        if (!g_back || g_strip >= g_strips) return -1; ComPtr<ID3D12Resource> r; if (FAILED(g_chain->GetBuffer(g_chain->GetCurrentBackBufferIndex(), IID_PPV_ARGS(&r)))) return -1;
        auto d = r->GetDesc(); if (d.Width != g_width || d.Format != g_format) return -1; int n = g_strip++; auto* a = g_allocators[n % kRing].Get();
        if (g_value >= kRing && g_fence->GetCompletedValue() < g_value - kRing + 1) { g_fence->SetEventOnCompletion(g_value - kRing + 1, g_event); WaitForSingleObject(g_event, 500); }
        a->Reset(); g_list->Reset(a, nullptr); g_list->EndQuery(g_queries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, n); g_list->ResolveQueryData(g_queries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, n, 1, g_times.Get(), n * 8);
        D3D12_RESOURCE_BARRIER b = {}; b.Transition = { r.Get(), 0, D3D12_RESOURCE_STATE_PRESENT, D3D12_RESOURCE_STATE_COPY_SOURCE }; g_list->ResourceBarrier(1, &b);
        D3D12_TEXTURE_COPY_LOCATION from = {}, to = {}; from.pResource = r.Get(); from.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX; to.pResource = g_back.Get(); to.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
        to.PlacedFootprint.Offset = (UINT64)g_pitch * g_rows * n; to.PlacedFootprint.Footprint = { d.Format, g_width, g_rows, 1, g_pitch }; UINT top = g_whole ? n / 6 % (d.Height / g_rows) * g_rows : d.Height * 2 / 5; D3D12_BOX box = { 0, top, 0, g_width, top + g_rows, 1 };
        g_list->CopyTextureRegion(&to, 0, 0, 0, &from, &box); std::swap(b.Transition.StateBefore, b.Transition.StateAfter); g_list->ResourceBarrier(1, &b); g_list->Close();
        ID3D12CommandList* one = g_list.Get(); g_queue->ExecuteCommandLists(1, &one); g_queue->Signal(g_fence.Get(), ++g_value); return n;
    }

    static HRESULT (STDMETHODCALLTYPE* o_Present)(IDXGISwapChain*, UINT, UINT); static HRESULT (STDMETHODCALLTYPE* o_Present1)(IDXGISwapChain1*, UINT, UINT, const DXGI_PRESENT_PARAMETERS*);
    static thread_local bool t_in;
    template <class F> static HRESULT Watched(IDXGISwapChain* c, UINT sync, UINT flags, F go)
    {
        if (t_in || (flags & DXGI_PRESENT_TEST) || (IDXGISwapChain*)g_chain != c) return go(); t_in = true;
        FrameNote n = { 4 }; UINT size = sizeof n; if (FAILED(c->GetPrivateData(kNote, &size, &n)) || size != sizeof n) n = { 4 }; else c->SetPrivateData(kNote, 0, nullptr); // used up
        (n.kind < 3 ? g_made : n.kind == 3 ? g_real : g_plain)++; HRESULT r;
        if (!g_on) r = go();
        else
        {
            Line l = { n.kind }; { std::lock_guard<std::mutex> hold(g_lock); l.strip = Strip(); } l.in = Now(); r = go(); l.out = Now(); UINT id = 0; c->GetLastPresentCount(&id); l.id = id; l.begun = n.begun; l.ready = n.ready; l.target = n.target; l.sync = sync; l.flags = flags; l.result = r; if (n.kind > 2) l.refresh = g_real + g_plain; // the how manieth frame of the game: "id" of kind 10
            std::lock_guard<std::mutex> hold(g_lock); if (g_lines.size() < 200000) g_lines.push_back(l);
        }
        t_in = false; return r;
    }
    static HRESULT STDMETHODCALLTYPE n_Present(IDXGISwapChain* c, UINT s, UINT f) { return Watched(c, s, f, [&] { return o_Present(c, s, f); }); }
    static HRESULT STDMETHODCALLTYPE n_Present1(IDXGISwapChain1* c, UINT s, UINT f, const DXGI_PRESENT_PARAMETERS* p) { return Watched(c, s, f, [&] { return o_Present1(c, s, f, p); }); }
    template <class F> static void Hook(void* object, int index, F to, F& was)
    {
        void** slot = *(void***)object + index; if (*slot == (void*)to) return; was = (F)*slot; DWORD old; if (!VirtualProtect(slot, sizeof(void*), PAGE_READWRITE, &old)) return; InterlockedExchangePointer(slot, (void*)to); VirtualProtect(slot, sizeof(void*), old, &old);
    }
    void Follow(IDXGISwapChain1* chain, IUnknown* queue)
    {
        ComPtr<IDXGISwapChain3> c; ComPtr<ID3D12CommandQueue> q; if (FAILED(chain->QueryInterface(IID_PPV_ARGS(&c))) || FAILED(queue->QueryInterface(IID_PPV_ARGS(&q)))) return;
        g_chain = c.Get(); g_queue = q.Get(); Hook((void*)g_chain, 8, &n_Present, o_Present); Hook((void*)g_chain, 22, &n_Present1, o_Present1);
    }
    void GameFrame() { uint32_t n = ++g_game; if (!g_on) return; Line l = { 10, n }; l.in = Now(); std::lock_guard<std::mutex> hold(g_lock); g_lines.push_back(l); }
    Counts Get() { return { g_real, g_made, g_plain, g_seen }; }

    // Asks Windows all the time which picture is on the screen, and since when.
    static void Ask()
    {
        SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_ABOVE_NORMAL); timeBeginPeriod(1); DXGI_FRAME_STATISTICS was = {}; HRESULT before = S_OK;
        while (g_on)
        {
            DXGI_FRAME_STATISTICS s = {}; HRESULT r = g_chain->GetFrameStatistics(&s);
            if (r != before || (SUCCEEDED(r) && (s.PresentCount != was.PresentCount || s.SyncRefreshCount != was.SyncRefreshCount)))
            {
                Line l = { s.PresentCount != was.PresentCount ? 11u : 12u, s.PresentCount }; l.in = s.SyncQPCTime.QuadPart; l.out = Now(); l.refresh = s.PresentRefreshCount; l.sync = s.SyncRefreshCount; l.result = r; if (l.kind == 11) g_seen++;
                was = s; before = r; std::lock_guard<std::mutex> hold(g_lock); g_lines.push_back(l);
            }
            Sleep(1);
        }
        timeEndPeriod(1);
    }
    bool Start(int strips)
    {
        if (g_on) return false; { std::lock_guard<std::mutex> hold(g_lock); g_lines.clear(); g_lines.reserve(100000); if (!Prepare(strips)) return false; } g_on = true; g_asker = std::thread(Ask); return true;
    }
    bool Stop(const wchar_t* file)
    {
        if (!g_on) return false; g_on = false; g_asker.join(); std::lock_guard<std::mutex> hold(g_lock);
        if (g_fence && g_fence->GetCompletedValue() < g_value) { g_fence->SetEventOnCompletion(g_value, g_event); WaitForSingleObject(g_event, 2000); }
        LARGE_INTEGER f; QueryPerformanceFrequency(&f); UINT64 tick = 0, card = 0, cpu = 0; g_queue->GetTimestampFrequency(&tick); g_queue->GetClockCalibration(&card, &cpu); uint64_t* t = nullptr; if (g_times) g_times->Map(0, nullptr, (void**)&t);
        FILE* o = _wfopen((std::wstring(file) + L".csv").c_str(), L"w"); if (!o) return false; double ms = 1000.0 / f.QuadPart; int64_t zero = g_lines.empty() ? 0 : g_lines[0].out ? g_lines[0].out : g_lines[0].in; auto at = [&](int64_t q) { return q ? (q - zero) * ms : -1e6; };
        DXGI_SWAP_CHAIN_DESC1 s; g_chain->GetDesc1(&s); fprintf(o, "# %ux%u format %u buffers %u flags 0x%x, strips of %u rows, %u bytes each\nkind,id,in,out,begun,ready,target,card,sync,flags,strip,refresh,result\n", s.Width, s.Height, s.Format, s.BufferCount, s.Flags, g_rows, g_pitch);
        for (auto& l : g_lines) fprintf(o, "%u,%u,%.4f,%.4f,%.4f,%.4f,%.4f,%.4f,%u,%u,%d,%u,0x%x\n", l.kind, l.id, at(l.in), at(l.out), at(l.begun), at(l.ready), at(l.target), t && l.strip >= 0 ? at((int64_t)cpu) + ((double)t[l.strip] - (double)card) * 1000.0 / tick : -1e6, l.sync, l.flags, l.strip, l.refresh, l.result);
        fclose(o); if (g_times) g_times->Unmap(0, nullptr);
        if (g_back) { void* p; if (SUCCEEDED(g_back->Map(0, nullptr, &p))) { if (FILE* r = _wfopen((std::wstring(file) + L".raw").c_str(), L"wb")) { fwrite(p, (size_t)g_pitch * g_rows, g_strip, r); fclose(r); } g_back->Unmap(0, nullptr); } g_back.Reset(); }
        return true;
    }
}
