// For the test "frame-budget": reads the card's clock at the start and end of every pass and of every batch of work the game hands over. Off unless the test asks for it.
// Included by plugin.cpp. C# only collects the raw readings; tools/budget.py sorts them into frames.
#pragma once
namespace budget
{
    struct Reading { uint64_t tick; uint32_t kind, order; };                // kind: see below; order: in which order they were recorded
    // 1, 2 = a batch of work begins, ends. 64 + n = place n on the camera (C# sets those). 128 + 2 * pass, + 1 at its end.
    enum Pass { Meshes, Bend, Scene, Glow, Rays, Grid, SiltMoves, Points, Fog, FogSum, SeaRays, SeaCalm, Settle, Blend, Smooth, GlassRays, GlassCalm, AirRays, Unity0 = 24 }; // Unity0 + n: the parts that Unity records
    static const uint32_t kPairs = 4096, kSingles = 16384, kAll = 2 * kPairs + kSingles;
    static std::atomic<bool> g_on; static ComPtr<ID3D12QueryHeap> g_heap; static ComPtr<ID3D12Resource> g_back; static volatile uint64_t* g_values;
    static ComPtr<ID3D12CommandAllocator> g_alloc; static std::vector<ComPtr<ID3D12GraphicsCommandList>> g_begin, g_end;
    static std::mutex g_guard; struct Asked { uint32_t at, kind, order; uint64_t was; }; static std::vector<Asked> g_asked; static uint32_t g_pair, g_single, g_order, g_lost;

    static uint32_t Ask(uint32_t at, uint32_t kind) { g_asked.push_back({ at, kind, ++g_order, g_values[at] }); return at; }
    static void Stamp(ID3D12GraphicsCommandList* l, uint32_t kind)
    {
        if (!g_on || l->GetType() != D3D12_COMMAND_LIST_TYPE_DIRECT) return;
        uint32_t at; { std::lock_guard<std::mutex> hold(g_guard); at = Ask(2 * kPairs + g_single++ % kSingles, kind); }
        l->EndQuery(g_heap.Get(), D3D12_QUERY_TYPE_TIMESTAMP, at); l->ResolveQueryData(g_heap.Get(), D3D12_QUERY_TYPE_TIMESTAMP, at, 1, g_back.Get(), at * 8);
    }
    struct Scope { ID3D12GraphicsCommandList* l; uint32_t kind; Scope(ID3D12GraphicsCommandList* l, uint32_t pass) : l(l), kind(128 + 2 * pass) { Stamp(l, kind); } ~Scope() { Stamp(l, kind + 1); } };

    static bool Make()
    {
        if (g_values) return true; if (!g_dev) return false;
        D3D12_QUERY_HEAP_DESC d = { D3D12_QUERY_HEAP_TYPE_TIMESTAMP, kAll }; void* at = nullptr;
        if (FAILED(g_dev->CreateQueryHeap(&d, IID_PPV_ARGS(&g_heap))) || !(g_back = Buffer(kAll * 8, D3D12_HEAP_TYPE_READBACK, D3D12_RESOURCE_STATE_COPY_DEST)) || FAILED(g_dev->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&g_alloc)))) return false;
        for (uint32_t i = 0; i < 2 * kPairs; i++)
        {
            ComPtr<ID3D12GraphicsCommandList> l; if (FAILED(g_dev->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, g_alloc.Get(), nullptr, IID_PPV_ARGS(&l)))) return false;
            l->EndQuery(g_heap.Get(), D3D12_QUERY_TYPE_TIMESTAMP, i); if (i & 1) l->ResolveQueryData(g_heap.Get(), D3D12_QUERY_TYPE_TIMESTAMP, i - 1, 2, g_back.Get(), (i - 1) * 8);
            if (FAILED(l->Close())) return false; (i & 1 ? g_end : g_begin).push_back(l);
        }
        if (FAILED(g_back->Map(0, nullptr, &at))) return false; g_values = (volatile uint64_t*)at; return true;
    }
    typedef void (STDMETHODCALLTYPE* HandFn)(ID3D12CommandQueue*, UINT, ID3D12CommandList* const*);
    static void Hand(HandFn go, ID3D12CommandQueue* q, UINT n, ID3D12CommandList* const* lists)
    {
        if (!g_on || !n || q->GetDesc().Type != D3D12_COMMAND_LIST_TYPE_DIRECT) { go(q, n, lists); return; }
        uint32_t i; { std::lock_guard<std::mutex> hold(g_guard); i = g_pair++ % kPairs; Ask(2 * i, 1); Ask(2 * i + 1, 2); }
        std::vector<ID3D12CommandList*> all; all.reserve(n + 2); all.push_back(g_begin[i].Get()); all.insert(all.end(), lists, lists + n); all.push_back(g_end[i].Get());
        go(q, (UINT)all.size(), all.data());
    }
    // Readings that have come back since the last call. Those that never do (a list that was thrown away) are dropped.
    static int Read(Reading* out, int room)
    {
        std::lock_guard<std::mutex> hold(g_guard); if (!g_values) return 0; int n = 0; size_t keep = 0;
        for (auto& a : g_asked)
        {
            uint64_t v = g_values[a.at];
            if (v != a.was && n < room) { out[n++] = { v, a.kind, a.order }; continue; }
            if (g_order - a.order > 6000) { g_lost++; continue; }
            g_asked[keep++] = a;
        }
        g_asked.resize(keep); return n;
    }
}
