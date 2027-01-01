// See frame_hooks.h.
#include "frame_hooks.h"
#include <atomic>
#include <condition_variable>
#include <thread>
#include <cstring>
#include <intrin.h>
#include <mutex>
#include <unordered_map>
#include <vector>
#include <wrl/client.h>
#pragma comment(lib, "dxgi.lib")
using Microsoft::WRL::ComPtr;

namespace hooks
{
    static std::mutex g_lock;
    static std::atomic<uint32_t> g_markers, g_swapChains, g_replaced, g_noState;

    // ---- Replacing one entry in an object's method table. All objects of the same class share the table. ----
    struct Patch { void** slot; void* original; };
    static std::vector<Patch> g_patches;

    static bool Write(void** slot, void* value)
    {
        DWORD old;
        if (!VirtualProtect(slot, sizeof(void*), PAGE_READWRITE, &old)) return false;
        InterlockedExchangePointer(slot, value);
        VirtualProtect(slot, sizeof(void*), old, &old);
        return true;
    }
    template <class F> static bool Hook(void* object, int index, F replacement, F& original)
    {
        void** slot = *(void***)object + index;
        if (*slot == (void*)replacement) return true;
        original = (F)*slot;             // set first: another thread may call the replacement at once
        g_patches.push_back({ slot, *slot });
        return Write(slot, (void*)replacement);
    }

    // ---- Marker ----
    static const UINT kArgs = 64;
    struct Arg { enum Kind : uint8_t { None, Table, Cbv, Srv, Uav, Constants } kind = None; uint64_t value = 0; std::vector<uint32_t> words; };
    struct ListState
    {
        ID3D12DescriptorHeap* heaps[2] = {}; UINT heapCount = 0;
        ID3D12RootSignature* signature = nullptr; ID3D12PipelineState* pipeline = nullptr;
        Arg args[kArgs];
        void Clear() { heapCount = 0; signature = nullptr; pipeline = nullptr; ClearArgs(); }
        void ClearArgs() { for (auto& a : args) { a.kind = Arg::None; a.words.clear(); } }
    };
    static std::unordered_map<void*, ListState> g_states;   // by list. A list is recorded by one thread at a time, but lists run in parallel.
    static thread_local void* t_list; static thread_local ListState* t_state; static thread_local bool t_inside;
    static MarkerFn g_markerFn;

    static ListState& State(void* list)
    {
        if (t_list != list) { std::lock_guard<std::mutex> l(g_lock); t_state = &g_states[list]; t_list = list; } // addresses inside unordered_map stay valid
        return *t_state;
    }

    using List = ID3D12GraphicsCommandList;
    #define LISTCALL HRESULT STDMETHODCALLTYPE
    #define LISTVOID void STDMETHODCALLTYPE
    static HRESULT (STDMETHODCALLTYPE* o_Reset)(List*, ID3D12CommandAllocator*, ID3D12PipelineState*);
    static void (STDMETHODCALLTYPE* o_ClearState)(List*, ID3D12PipelineState*);
    static void (STDMETHODCALLTYPE* o_Dispatch)(List*, UINT, UINT, UINT);
    static void (STDMETHODCALLTYPE* o_Pipeline)(List*, ID3D12PipelineState*);
    static void (STDMETHODCALLTYPE* o_Heaps)(List*, UINT, ID3D12DescriptorHeap* const*);
    static void (STDMETHODCALLTYPE* o_Signature)(List*, ID3D12RootSignature*);
    static void (STDMETHODCALLTYPE* o_Table)(List*, UINT, D3D12_GPU_DESCRIPTOR_HANDLE);
    static void (STDMETHODCALLTYPE* o_Constant)(List*, UINT, UINT, UINT);
    static void (STDMETHODCALLTYPE* o_Constants)(List*, UINT, UINT, const void*, UINT);
    static void (STDMETHODCALLTYPE* o_Cbv)(List*, UINT, D3D12_GPU_VIRTUAL_ADDRESS);
    static void (STDMETHODCALLTYPE* o_Srv)(List*, UINT, D3D12_GPU_VIRTUAL_ADDRESS);
    static void (STDMETHODCALLTYPE* o_Uav)(List*, UINT, D3D12_GPU_VIRTUAL_ADDRESS);

    static LISTCALL n_Reset(List* l, ID3D12CommandAllocator* a, ID3D12PipelineState* p)
    {
        HRESULT hr = o_Reset(l, a, p);
        if (!t_inside) { auto& s = State(l); s.Clear(); s.pipeline = p; }
        return hr;
    }
    static LISTVOID n_ClearState(List* l, ID3D12PipelineState* p) { o_ClearState(l, p); if (!t_inside) { auto& s = State(l); s.Clear(); s.pipeline = p; } }
    static LISTVOID n_Pipeline(List* l, ID3D12PipelineState* p) { o_Pipeline(l, p); if (!t_inside) State(l).pipeline = p; }
    static LISTVOID n_Heaps(List* l, UINT n, ID3D12DescriptorHeap* const* h)
    {
        o_Heaps(l, n, h);
        if (t_inside) return;
        auto& s = State(l); s.heapCount = n < 2 ? n : 2;
        for (UINT i = 0; i < s.heapCount; i++) s.heaps[i] = h[i];
    }
    static LISTVOID n_Signature(List* l, ID3D12RootSignature* r)
    {
        o_Signature(l, r);
        if (t_inside) return;
        auto& s = State(l);
        if (s.signature != r) { s.signature = r; s.ClearArgs(); }   // setting the same one again keeps the arguments
    }
    static void Set(List* l, UINT i, Arg::Kind k, uint64_t v) { if (t_inside || i >= kArgs) return; auto& a = State(l).args[i]; a.kind = k; a.value = v; }
    static LISTVOID n_Table(List* l, UINT i, D3D12_GPU_DESCRIPTOR_HANDLE h) { o_Table(l, i, h); Set(l, i, Arg::Table, h.ptr); }
    static LISTVOID n_Cbv(List* l, UINT i, D3D12_GPU_VIRTUAL_ADDRESS v) { o_Cbv(l, i, v); Set(l, i, Arg::Cbv, v); }
    static LISTVOID n_Srv(List* l, UINT i, D3D12_GPU_VIRTUAL_ADDRESS v) { o_Srv(l, i, v); Set(l, i, Arg::Srv, v); }
    static LISTVOID n_Uav(List* l, UINT i, D3D12_GPU_VIRTUAL_ADDRESS v) { o_Uav(l, i, v); Set(l, i, Arg::Uav, v); }
    static void Words(List* l, UINT i, UINT n, const void* d, UINT at)
    {
        if (t_inside || i >= kArgs) return;
        auto& a = State(l).args[i]; a.kind = Arg::Constants;
        if (a.words.size() < at + n) a.words.resize(at + n);
        memcpy(a.words.data() + at, d, n * 4);
    }
    static LISTVOID n_Constant(List* l, UINT i, UINT v, UINT at) { o_Constant(l, i, v, at); Words(l, i, 1, &v, at); }
    static LISTVOID n_Constants(List* l, UINT i, UINT n, const void* d, UINT at) { o_Constants(l, i, n, d, at); Words(l, i, n, d, at); }

    // Through the list itself and not past the hooks: PhoticNative.dll and PhoticUpscale.dll both keep track, and each has to see what the other puts back.
    static void Restore(List* l, const ListState& s)
    {
        if (s.heapCount) l->SetDescriptorHeaps(s.heapCount, s.heaps);
        if (s.signature)
        {
            l->SetComputeRootSignature(s.signature);
            for (UINT i = 0; i < kArgs; i++)
            {
                const Arg& a = s.args[i];
                switch (a.kind)
                {
                case Arg::Table: l->SetComputeRootDescriptorTable(i, { a.value }); break;
                case Arg::Cbv: l->SetComputeRootConstantBufferView(i, a.value); break;
                case Arg::Srv: l->SetComputeRootShaderResourceView(i, a.value); break;
                case Arg::Uav: l->SetComputeRootUnorderedAccessView(i, a.value); break;
                case Arg::Constants: l->SetComputeRoot32BitConstants(i, (UINT)a.words.size(), a.words.data(), 0); break;
                default: break;
                }
            }
        }
        if (s.pipeline) l->SetPipelineState(s.pipeline);
    }
    static LISTVOID n_Dispatch(List* l, UINT x, UINT y, UINT z)
    {
        if (t_inside || x != kMarkerX || y != kMarkerY || z == 0 || z > kMaxId || !g_markerFn) { o_Dispatch(l, x, y, z); return; }
        ListState& s = State(l);
        if (!s.heapCount || !s.signature) g_noState++;   // the list was already open when we were installed: skip this one, it cannot be put back
        else
        {
            t_inside = true; g_markerFn(l, z); Restore(l, s); t_inside = false;
            g_markers++;
        }
        // The marker shader itself is never run.
    }

    bool InstallMarker(ID3D12Device* device, MarkerFn fn)
    {
        std::lock_guard<std::mutex> lock(g_lock);
        g_markerFn = fn;
        if (o_Dispatch) return true;
        ComPtr<ID3D12CommandAllocator> a; ComPtr<List> l;
        if (FAILED(device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&a)))) return false;
        if (FAILED(device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, a.Get(), nullptr, IID_PPV_ARGS(&l)))) return false;
        l->Close();
        void* o = l.Get();
        return Hook(o, 10, &n_Reset, o_Reset) && Hook(o, 11, &n_ClearState, o_ClearState)
            && Hook(o, 25, &n_Pipeline, o_Pipeline) && Hook(o, 28, &n_Heaps, o_Heaps) && Hook(o, 29, &n_Signature, o_Signature)
            && Hook(o, 31, &n_Table, o_Table) && Hook(o, 33, &n_Constant, o_Constant) && Hook(o, 35, &n_Constants, o_Constants)
            && Hook(o, 37, &n_Cbv, o_Cbv) && Hook(o, 39, &n_Srv, o_Srv) && Hook(o, 41, &n_Uav, o_Uav)
            && Hook(o, 14, &n_Dispatch, o_Dispatch);
    }

    // ---- Swap chain ----
    static SwapChainFn g_swapFn; static MadeFn g_madeFn; void WhenMade(MadeFn fn) { g_madeFn = fn; }
    static HRESULT (STDMETHODCALLTYPE* o_Create)(IDXGIFactory*, IUnknown*, DXGI_SWAP_CHAIN_DESC*, IDXGISwapChain**);
    static HRESULT (STDMETHODCALLTYPE* o_CreateHwnd)(IDXGIFactory2*, IUnknown*, HWND, const DXGI_SWAP_CHAIN_DESC1*, const DXGI_SWAP_CHAIN_FULLSCREEN_DESC*, IDXGIOutput*, IDXGISwapChain1**);
    static thread_local int t_creating;   // the replacement, and Windows itself, create swap chains through the same methods

    static bool IsD3D12Queue(IUnknown* u) { ComPtr<ID3D12CommandQueue> q; return u && SUCCEEDED(u->QueryInterface(IID_PPV_ARGS(&q))); }

    static HRESULT STDMETHODCALLTYPE n_Create(IDXGIFactory* f, IUnknown* q, DXGI_SWAP_CHAIN_DESC* d, IDXGISwapChain** out)
    {
        if (t_creating || !g_swapFn || !d || !out || !IsD3D12Queue(q)) return o_Create(f, q, d, out);
        g_swapChains++; t_creating++;
        SwapChainRequest r = { f, q, d->OutputWindow };
        r.desc.Width = d->BufferDesc.Width; r.desc.Height = d->BufferDesc.Height; r.desc.Format = d->BufferDesc.Format;
        r.desc.SampleDesc = d->SampleDesc; r.desc.BufferUsage = d->BufferUsage; r.desc.BufferCount = d->BufferCount;
        r.desc.SwapEffect = d->SwapEffect; r.desc.Flags = d->Flags;
        r.fullscreen.RefreshRate = d->BufferDesc.RefreshRate; r.fullscreen.ScanlineOrdering = d->BufferDesc.ScanlineOrdering;
        r.fullscreen.Scaling = d->BufferDesc.Scaling; r.fullscreen.Windowed = d->Windowed; r.hasFullscreen = true;
        IDXGISwapChain1* made = nullptr; HRESULT hr;
        if (g_swapFn(r, &made) && made) { *out = made; g_replaced++; hr = S_OK; } else hr = o_Create(f, q, d, out);
        t_creating--;
        return hr;
    }
    static HRESULT STDMETHODCALLTYPE n_CreateHwnd(IDXGIFactory2* f, IUnknown* q, HWND w, const DXGI_SWAP_CHAIN_DESC1* d, const DXGI_SWAP_CHAIN_FULLSCREEN_DESC* fs, IDXGIOutput* o, IDXGISwapChain1** out)
    {
        if (t_creating && g_madeFn && IsD3D12Queue(q)) { HRESULT r = o_CreateHwnd(f, q, w, d, fs, o, out); if (SUCCEEDED(r) && out && *out) g_madeFn(*out, q); return r; } // the one that Windows really shows
        if (t_creating || !g_swapFn || !d || !out || !IsD3D12Queue(q)) return o_CreateHwnd(f, q, w, d, fs, o, out);
        g_swapChains++; t_creating++;
        SwapChainRequest r = { f, q, w, *d };
        if (fs) { r.fullscreen = *fs; r.hasFullscreen = true; }
        IDXGISwapChain1* made = nullptr; HRESULT hr;
        if (g_swapFn(r, &made) && made) { *out = made; g_replaced++; hr = S_OK; } else hr = o_CreateHwnd(f, q, w, d, fs, o, out);
        t_creating--;
        return hr;
    }
    bool InstallSwapChain(SwapChainFn fn)
    {
        std::lock_guard<std::mutex> lock(g_lock);
        g_swapFn = fn;
        if (o_Create) return true;
        ComPtr<IDXGIFactory2> f;
        if (FAILED(CreateDXGIFactory2(0, IID_PPV_ARGS(&f)))) return false;
        return Hook((void*)f.Get(), 10, &n_Create, o_Create) && Hook((void*)f.Get(), 15, &n_CreateHwnd, o_CreateHwnd);
    }

    // ---- Submitting and presenting ----
    static SubmitFn g_submitFn; static PresentFn g_presentFn; static thread_local bool t_submitting;
    static void (STDMETHODCALLTYPE* o_Execute)(ID3D12CommandQueue*, UINT, ID3D12CommandList* const*);
    static void STDMETHODCALLTYPE n_Execute(ID3D12CommandQueue* q, UINT n, ID3D12CommandList* const* l)
    {
        o_Execute(q, n, l);
        if (t_submitting || !g_submitFn) return;
        t_submitting = true; g_submitFn(q, n, l); t_submitting = false;
    }
    bool InstallSubmit(ID3D12CommandQueue* queue, SubmitFn fn) { std::lock_guard<std::mutex> lock(g_lock); g_submitFn = fn; return o_Execute || Hook((void*)queue, 10, &n_Execute, o_Execute); }
    static HRESULT (STDMETHODCALLTYPE* o_Present)(IDXGISwapChain*, UINT, UINT);
    static HRESULT (STDMETHODCALLTYPE* o_Present1)(IDXGISwapChain1*, UINT, UINT, const DXGI_PRESENT_PARAMETERS*);
    static thread_local bool t_presenting;
    static HRESULT STDMETHODCALLTYPE n_Present(IDXGISwapChain* c, UINT s, UINT f) { bool in = t_presenting; t_presenting = true; if (!in && g_presentFn) g_presentFn(c); HRESULT r = o_Present(c, s, f); t_presenting = in; return r; }
    static HRESULT STDMETHODCALLTYPE n_Present1(IDXGISwapChain1* c, UINT s, UINT f, const DXGI_PRESENT_PARAMETERS* p) { bool in = t_presenting; t_presenting = true; if (!in && g_presentFn) g_presentFn(c); HRESULT r = o_Present1(c, s, f, p); t_presenting = in; return r; }
    bool InstallPresent(IDXGISwapChain1* chain, PresentFn fn) { std::lock_guard<std::mutex> lock(g_lock); g_presentFn = fn; return o_Present || (Hook((void*)chain, 8, &n_Present, o_Present) && Hook((void*)chain, 22, &n_Present1, o_Present1)); }

    // ---- What holds a frame up ----
    static std::atomic<int64_t> g_spent[ClockKinds], g_most[ClockKinds]; static std::atomic<uint32_t> g_calls[ClockKinds];
    struct Clocked
    {
        int kind; LARGE_INTEGER t;
        Clocked(int k) : kind(k) { QueryPerformanceCounter(&t); }
        ~Clocked() { LARGE_INTEGER n; QueryPerformanceCounter(&n); int64_t d = n.QuadPart - t.QuadPart, m = g_most[kind]; g_spent[kind] += d; g_calls[kind]++; while (d > m && !g_most[kind].compare_exchange_weak(m, d)) {} }
    };
    static HRESULT (STDMETHODCALLTYPE* c_Graphics)(ID3D12Device*, const D3D12_GRAPHICS_PIPELINE_STATE_DESC*, REFIID, void**);
    static HRESULT (STDMETHODCALLTYPE* c_Compute)(ID3D12Device*, const D3D12_COMPUTE_PIPELINE_STATE_DESC*, REFIID, void**);
    static HRESULT (STDMETHODCALLTYPE* c_Committed)(ID3D12Device*, const D3D12_HEAP_PROPERTIES*, D3D12_HEAP_FLAGS, const D3D12_RESOURCE_DESC*, D3D12_RESOURCE_STATES, const D3D12_CLEAR_VALUE*, REFIID, void**);
    static HRESULT (STDMETHODCALLTYPE* c_Heap)(ID3D12Device*, const D3D12_HEAP_DESC*, REFIID, void**);
    static HRESULT (STDMETHODCALLTYPE* c_Placed)(ID3D12Device*, ID3D12Heap*, UINT64, const D3D12_RESOURCE_DESC*, D3D12_RESOURCE_STATES, const D3D12_CLEAR_VALUE*, REFIID, void**);
    static void (STDMETHODCALLTYPE* c_Execute)(ID3D12CommandQueue*, UINT, ID3D12CommandList* const*);
    static HRESULT STDMETHODCALLTYPE k_Graphics(ID3D12Device* d, const D3D12_GRAPHICS_PIPELINE_STATE_DESC* a, REFIID i, void** o) { Clocked c(ClockPipelines); return c_Graphics(d, a, i, o); }
    static HRESULT STDMETHODCALLTYPE k_Compute(ID3D12Device* d, const D3D12_COMPUTE_PIPELINE_STATE_DESC* a, REFIID i, void** o) { Clocked c(ClockCompute); return c_Compute(d, a, i, o); }
    static HRESULT STDMETHODCALLTYPE k_Committed(ID3D12Device* d, const D3D12_HEAP_PROPERTIES* p, D3D12_HEAP_FLAGS f, const D3D12_RESOURCE_DESC* r, D3D12_RESOURCE_STATES s, const D3D12_CLEAR_VALUE* v, REFIID i, void** o) { Clocked c(ClockMemory); return c_Committed(d, p, f, r, s, v, i, o); }
    static HRESULT STDMETHODCALLTYPE k_Heap(ID3D12Device* d, const D3D12_HEAP_DESC* a, REFIID i, void** o) { Clocked c(ClockMemory); return c_Heap(d, a, i, o); }
    static HRESULT STDMETHODCALLTYPE k_Placed(ID3D12Device* d, ID3D12Heap* h, UINT64 at, const D3D12_RESOURCE_DESC* r, D3D12_RESOURCE_STATES s, const D3D12_CLEAR_VALUE* v, REFIID i, void** o) { Clocked c(ClockPlaced); return c_Placed(d, h, at, r, s, v, i, o); }
    static void STDMETHODCALLTYPE k_Execute(ID3D12CommandQueue* q, UINT n, ID3D12CommandList* const* l) { Clocked c(ClockExecute); c_Execute(q, n, l); }
    bool InstallClock(ID3D12Device* device, ID3D12CommandQueue* queue)
    {
        std::lock_guard<std::mutex> lock(g_lock); if (c_Graphics) return true; void* d = device;
        return Hook(d, 10, &k_Graphics, c_Graphics) && Hook(d, 11, &k_Compute, c_Compute) && Hook(d, 27, &k_Committed, c_Committed) && Hook(d, 28, &k_Heap, c_Heap) && Hook(d, 29, &k_Placed, c_Placed) && (!queue || Hook((void*)queue, 10, &k_Execute, c_Execute));
    }
    void ReadClock(Clock* all)
    {
        LARGE_INTEGER f; QueryPerformanceFrequency(&f);
        for (int k = 0; k < ClockKinds; k++) all[k] = { g_spent[k].exchange(0) * 1000.0 / f.QuadPart, g_most[k].exchange(0) * 1000.0 / f.QuadPart, g_calls[k].exchange(0), 0 };
    }

    // ---- No table of samplers may reach the card's last one ----
    // A card of NVIDIA addresses 4096 samplers, and through number 4095 every texture reads as nothing (tools/last-sampler.cpp shows it without the game): now and then one draw came out black, the sky, the sea, the haze or the whole screen.
    // The driver puts tables at 2040 and up. A full one of 2048, as Unity makes them, ends on 4095 when a table of 1 to 8 samplers was made just before, by DLSS for example. Then another one is taken; the first is held until then, so that its place isn't given again.
    static std::atomic<uint32_t> g_samplerTables, g_samplerBad;
    static HRESULT (STDMETHODCALLTYPE* s_Table)(ID3D12Device*, const D3D12_DESCRIPTOR_HEAP_DESC*, REFIID, void**);
    static HRESULT STDMETHODCALLTYPE g_Table(ID3D12Device* d, const D3D12_DESCRIPTOR_HEAP_DESC* a, REFIID i, void** o)
    {
        HRESULT hr = s_Table(d, a, i, o); if (FAILED(hr) || !a || !o || !*o || a->Type != D3D12_DESCRIPTOR_HEAP_TYPE_SAMPLER || !(a->Flags & D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE) || !a->NumDescriptors) return hr;
        g_samplerTables++; const UINT step = d->GetDescriptorHandleIncrementSize(a->Type); if (!step) return hr; std::vector<ComPtr<IUnknown>> held;
        auto last = [&](void* t) { ComPtr<ID3D12DescriptorHeap> h; return SUCCEEDED(((IUnknown*)t)->QueryInterface(IID_PPV_ARGS(&h))) && ((h->GetGPUDescriptorHandleForHeapStart().ptr / step + a->NumDescriptors - 1) & 4095) == 4095; };
        if (last(*o)) g_samplerBad++;
        for (int k = 0; k < 4 && last(*o); k++)
        {
            void* other = nullptr; if (FAILED(s_Table(d, a, i, &other)) || !other) break; ComPtr<IUnknown> old; old.Attach((IUnknown*)*o); held.push_back(old); *o = other;
        }
        return hr;
    }
    // TRIAL(T-168): when the game uses more of the card's memory than Windows allows it, Unity 2019 takes the finest sizes of its tiled textures away (TiledTextureManager::CheckMemoryBudgetAndUpdateTiledResources,
    // at the end of every picture). Its list still holds textures that loading has just thrown away, and it crashes on the first of them. So Unity, and only Unity, hears that it is just within its budget, and Windows
    // moves out of the card what is not in use, as in every game without such a list. Nothing else in Unity goes by this number.
    static std::atomic<uint32_t> g_overBudget; using BudgetFn = HRESULT (STDMETHODCALLTYPE*)(IDXGIAdapter3*, UINT, DXGI_MEMORY_SEGMENT_GROUP, DXGI_QUERY_VIDEO_MEMORY_INFO*); static BudgetFn g_Budget;
    static HRESULT STDMETHODCALLTYPE b_Budget(IDXGIAdapter3* a, UINT node, DXGI_MEMORY_SEGMENT_GROUP group, DXGI_QUERY_VIDEO_MEMORY_INFO* info)
    {
        HRESULT hr = g_Budget(a, node, group, info); if (FAILED(hr) || !info || group != DXGI_MEMORY_SEGMENT_GROUP_LOCAL || info->CurrentUsage <= info->Budget) return hr;
        static const HMODULE unity = GetModuleHandleW(L"UnityPlayer.dll"); HMODULE who = nullptr;
        if (GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCWSTR)_ReturnAddress(), &who) && who == unity) { info->Budget = info->CurrentUsage; g_overBudget++; }
        return hr;
    }
    bool GuardBudget(ID3D12Device* device, uint32_t* over)
    {
        std::lock_guard<std::mutex> lock(g_lock); *over = g_overBudget; if (g_Budget) return true;
        ComPtr<IDXGIFactory4> factory; ComPtr<IDXGIAdapter3> card; if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))) || FAILED(factory->EnumAdapterByLuid(device->GetAdapterLuid(), IID_PPV_ARGS(&card)))) return false;
        return Hook((void*)card.Get(), 14, &b_Budget, g_Budget);
    }

    bool GuardSamplers(ID3D12Device* device, uint32_t* made, uint32_t* swapped) { std::lock_guard<std::mutex> lock(g_lock); *made = g_samplerTables; *swapped = g_samplerBad; return s_Table || Hook((void*)device, 14, &g_Table, s_Table); }

    // ---- Buffers in large pieces of memory ----
    static const uint64_t kUnit = 65536; static const uint32_t kUnits = 1024; // a block has 64 MB; the card wants every buffer to start at a multiple of 64 KB
    static const GUID kOurs = { 0x6b1f3c52, 0x90d4, 0x4a7e, { 0x8e, 0x21, 0x5d, 0x0c, 0x77, 0x3a, 0x19, 0xe4 } };
    struct Block { ComPtr<ID3D12Heap> heap; bool used[kUnits] = {}; uint32_t free = kUnits, next = 0; };
    struct Pool
    {
        std::mutex lock; std::condition_variable wake; ComPtr<ID3D12Device> device; std::vector<Block*> blocks[2]; bool wanted[2] = {}; std::atomic<bool> on{ false };
        std::atomic<uint32_t> placed{ 0 }, passed{ 0 }, live{ 0 }; std::atomic<uint64_t> bytes{ 0 };
        static D3D12_HEAP_TYPE Type(int kind) { return kind ? D3D12_HEAP_TYPE_UPLOAD : D3D12_HEAP_TYPE_DEFAULT; }
        // Making a block takes a while, so it never happens on a thread the game waits for.
        void Work()
        {
            for (;;)
            {
                int kind; { std::unique_lock<std::mutex> l(lock); wake.wait(l, [&] { return wanted[0] || wanted[1]; }); kind = wanted[0] ? 0 : 1; }
                D3D12_HEAP_DESC d = {}; d.SizeInBytes = kUnit * kUnits; d.Properties.Type = Type(kind); d.Flags = D3D12_HEAP_FLAG_ALLOW_ONLY_BUFFERS; auto* b = new Block(); bool made = SUCCEEDED(device->CreateHeap(&d, IID_PPV_ARGS(&b->heap)));
                { std::lock_guard<std::mutex> l(lock); if (made) blocks[kind].push_back(b); wanted[kind] = false; }
                if (!made) { delete b; on = false; return; } // no memory left: leave it to Unity from now on
            }
        }
        bool Take(int kind, uint32_t n, Block*& block, uint32_t& at)
        {
            std::lock_guard<std::mutex> l(lock); uint32_t left = 0; bool found = false;
            for (auto* b : blocks[kind])
            {
                if (!found && b->free >= n)
                {
                    uint32_t run = 0; for (uint32_t k = 0, i = b->next; k < kUnits + n; k++, i++) { if (i >= kUnits) { i = 0; run = 0; } run = b->used[i] ? 0 : run + 1; if (run == n) { at = i + 1 - n; found = true; break; } }
                    if (found) { for (uint32_t i = 0; i < n; i++) b->used[at + i] = true; b->free -= n; b->next = (at + n) % kUnits; block = b; }
                }
                left += b->free;
            }
            if ((!found || left < kUnits / 2) && !wanted[kind]) { wanted[kind] = true; wake.notify_one(); } // the next block is asked for while there is still room
            return found;
        }
        void Give(int kind, Block* b, uint32_t at, uint32_t n)
        {
            Block* gone = nullptr;
            {
                std::lock_guard<std::mutex> l(lock); for (uint32_t i = 0; i < n; i++) b->used[at + i] = false; b->free += n;
                if (b->free == kUnits) { uint32_t left = 0; for (auto* o : blocks[kind]) if (o != b) left += o->free; if (left > kUnits) { auto& v = blocks[kind]; for (size_t i = 0; i < v.size(); i++) if (v[i] == b) { v.erase(v.begin() + i); break; } gone = b; } }
            }
            delete gone;
        }
    };
    static Pool* g_pool; // never deleted: buffers may outlive everything here
    // Hangs on a buffer and is let go of when the buffer itself goes. Then its place is free again.
    struct Place : IUnknown
    {
        std::atomic<ULONG> refs{ 1 }; int kind; Block* block; uint32_t at, n;
        Place(int k, Block* b, uint32_t a, uint32_t c) : kind(k), block(b), at(a), n(c) { g_pool->live++; g_pool->bytes += n * kUnit; }
        HRESULT STDMETHODCALLTYPE QueryInterface(REFIID i, void** o) override { if (i == __uuidof(IUnknown)) { *o = this; AddRef(); return S_OK; } *o = nullptr; return E_NOINTERFACE; }
        ULONG STDMETHODCALLTYPE AddRef() override { return ++refs; }
        ULONG STDMETHODCALLTYPE Release() override { ULONG r = --refs; if (!r) { g_pool->live--; g_pool->bytes -= n * kUnit; g_pool->Give(kind, block, at, n); delete this; } return r; }
    };
    static HRESULT (STDMETHODCALLTYPE* m_Committed)(ID3D12Device*, const D3D12_HEAP_PROPERTIES*, D3D12_HEAP_FLAGS, const D3D12_RESOURCE_DESC*, D3D12_RESOURCE_STATES, const D3D12_CLEAR_VALUE*, REFIID, void**);
    static HRESULT (STDMETHODCALLTYPE* m_Resident)(ID3D12Device*, UINT, ID3D12Pageable* const*);
    static HRESULT (STDMETHODCALLTYPE* m_Evict)(ID3D12Device*, UINT, ID3D12Pageable* const*);
    static HRESULT STDMETHODCALLTYPE p_Committed(ID3D12Device* d, const D3D12_HEAP_PROPERTIES* p, D3D12_HEAP_FLAGS f, const D3D12_RESOURCE_DESC* r, D3D12_RESOURCE_STATES s, const D3D12_CLEAR_VALUE* v, REFIID i, void** o)
    {
        // Buffers that shaders write into stay with the driver: new memory of its own is empty, a used place is not.
        if (g_pool->on && p && r && o && r->Dimension == D3D12_RESOURCE_DIMENSION_BUFFER && r->Flags == D3D12_RESOURCE_FLAG_NONE && f == D3D12_HEAP_FLAG_NONE && r->Width && r->Width <= 64 * kUnit && (p->Type == D3D12_HEAP_TYPE_DEFAULT || p->Type == D3D12_HEAP_TYPE_UPLOAD))
        {
            int kind = p->Type == D3D12_HEAP_TYPE_UPLOAD; uint32_t n = (uint32_t)((r->Width + kUnit - 1) / kUnit), at = 0; Block* b = nullptr;
            if (g_pool->Take(kind, n, b, at))
            {
                HRESULT hr = d->CreatePlacedResource(b->heap.Get(), at * kUnit, r, s, v, i, o);
                if (SUCCEEDED(hr))
                {
                    ComPtr<ID3D12Object> made; auto* place = new Place(kind, b, at, n); bool hung = SUCCEEDED(((IUnknown*)*o)->QueryInterface(IID_PPV_ARGS(&made))) && SUCCEEDED(made->SetPrivateDataInterface(kOurs, place));
                    if (hung) { place->Release(); g_pool->placed++; return hr; }
                    made.Reset(); ((IUnknown*)*o)->Release(); *o = nullptr; place->Release();
                }
                else g_pool->Give(kind, b, at, n);
            }
            g_pool->passed++;
        }
        return m_Committed(d, p, f, r, s, v, i, o);
    }
    // A buffer in a block cannot be sent out of the card's memory by itself. Whoever tries is told that it went well.
    template <class F> static HRESULT Others(ID3D12Device* d, UINT n, ID3D12Pageable* const* all, F call)
    {
        std::vector<ID3D12Pageable*> left; left.reserve(n);
        for (UINT k = 0; k < n; k++) { void* tag = nullptr; UINT size = sizeof(tag); if (all[k] && SUCCEEDED(all[k]->GetPrivateData(kOurs, &size, &tag)) && tag) ((IUnknown*)tag)->Release(); else left.push_back(all[k]); }
        return left.empty() ? S_OK : call(d, (UINT)left.size(), left.data());
    }
    static HRESULT STDMETHODCALLTYPE p_Resident(ID3D12Device* d, UINT n, ID3D12Pageable* const* a) { return Others(d, n, a, m_Resident); }
    static HRESULT STDMETHODCALLTYPE p_Evict(ID3D12Device* d, UINT n, ID3D12Pageable* const* a) { return Others(d, n, a, m_Evict); }
    void UseMemory(bool on) { if (g_pool) g_pool->on = on; }
    bool InstallMemory(ID3D12Device* device)
    {
        std::lock_guard<std::mutex> lock(g_lock); if (g_pool) return true; g_pool = new Pool(); g_pool->device = device; g_pool->wanted[0] = g_pool->wanted[1] = true; std::thread([] { g_pool->Work(); }).detach(); void* d = device;
        return Hook(d, 34, &p_Resident, m_Resident) && Hook(d, 35, &p_Evict, m_Evict) && Hook(d, 27, &p_Committed, m_Committed);
    }
    MemoryUse GetMemoryUse()
    {
        MemoryUse u = {}; if (!g_pool) return u; { std::lock_guard<std::mutex> l(g_pool->lock); u.blocks = (uint32_t)(g_pool->blocks[0].size() + g_pool->blocks[1].size()); }
        u.placed = g_pool->placed; u.passed = g_pool->passed; u.live = g_pool->live; u.bytes = g_pool->bytes; return u;
    }

    Counts GetCounts() { return { g_markers, g_swapChains, g_replaced, g_noState }; }
    void RemoveAll()
    {
        std::lock_guard<std::mutex> lock(g_lock);
        for (size_t i = g_patches.size(); i-- > 0;) Write(g_patches[i].slot, g_patches[i].original);
        g_patches.clear(); g_markerFn = nullptr; g_swapFn = nullptr;
        o_Dispatch = nullptr; o_Create = nullptr;
    }
}
