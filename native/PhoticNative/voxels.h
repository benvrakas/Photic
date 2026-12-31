// Decides which boxes of voxels get made anew in a frame, and has the card do it. See voxels.hlsli for what is stored and voxelize.hlsl for how. Included by plugin.cpp, only used in the mode Voxel.
#pragma once
namespace voxels
{
    static const int kLevels = 4, kSide = 32; static const uint32_t kBlocks = 24576; static const float kFinest = 0.25f; // as in voxels.hlsli
    static const uint64_t kBytes = 256ull + kLevels * kSide * kSide * kSide * 12ull + kBlocks * 4ull + kBlocks * 1536ull + kLevels * 4096ull;
    static const uint32_t kTrianglesAtOnce = 1500000, kCallsAtOnce = 800; // per frame; a single box may go over it
    struct Place { float rows[12]; uint32_t instance, pad[3]; };
    struct Thing { bool in = false; uint32_t mesh = 0; float rows[12], lo[3], hi[3]; };      // as it is in the voxels
    struct Box { int level, lo[3], many[3]; };
    struct Level { int lo[3]; bool ready = false; int slab = 0; };                            // slab: how much of a new level is done
    struct Call { uint32_t geometry, thing, triangles, first; bool holes; };
    static ComPtr<ID3D12Resource> g_store; static Table g_places; static std::vector<Thing> g_things; static Level g_levels[kLevels]; static std::vector<Box> g_dirty; static bool g_new = true;
    static ComPtr<ID3D12PipelineState> g_empty, g_fill, g_take, g_ready, g_first, g_wide;

    static bool Create()
    {
        struct { const void* code; size_t size; ComPtr<ID3D12PipelineState>* to; } all[] = { { g_voxelEmpty, sizeof g_voxelEmpty, std::addressof(g_empty) }, { g_voxelFill, sizeof g_voxelFill, std::addressof(g_fill) }, { g_voxelStore, sizeof g_voxelStore, std::addressof(g_take) }, { g_voxelReady, sizeof g_voxelReady, std::addressof(g_ready) }, { g_voxelNew, sizeof g_voxelNew, std::addressof(g_first) }, { g_voxelWide, sizeof g_voxelWide, std::addressof(g_wide) } };
        for (auto& x : all) { D3D12_COMPUTE_PIPELINE_STATE_DESC d = {}; d.pRootSignature = g_root.Get(); d.CS = { x.code, x.size }; if (!Ok(g_dev->CreateComputePipelineState(&d, IID_PPV_ARGS(&*x.to)), "voxel shader")) return false; }
        return true;
    }
    // Everything solid that keeps its shape. Creatures and animated shapes are left out, and layers painted over the ground.
    static Mesh* Solid(uint32_t n)
    {
        if (n >= g_scene.instances.size() || n >= g_tlasOf.size() || g_tlasOf[n] == ~0u) return nullptr; auto& i = g_scene.instances[n]; if (i.flags & (4 | 16 | 128)) return nullptr;
        auto it = g_meshes.find(i.mesh); return it == g_meshes.end() || !it->second->built || it->second->rest ? nullptr : it->second.get();
    }
    static float Size(int level) { return kFinest * (1 << level); }
    static bool Counts(const Thing& t, int level) { float most = 0; for (int k = 0; k < 3; k++) most = (std::max)(most, t.hi[k] - t.lo[k]); return most >= Size(level) * 0.75f; }
    static void Changed(const Thing& t)
    {
        for (int level = 0; level < kLevels; level++)
        {
            auto& w = g_levels[level]; if (!w.ready && !w.slab || !Counts(t, level)) continue; Box b = { level }; bool any = true; const float block = Size(level) * 4;
            for (int k = 0; k < 3; k++) { int from = (std::max)((int)floorf(t.lo[k] / block), w.lo[k]), to = (std::min)((int)floorf(t.hi[k] / block), w.lo[k] + kSide - 1); b.lo[k] = from; b.many[k] = to - from + 1; any &= to >= from; }
            if (!any) continue; bool there = false;
            for (auto& o : g_dirty) if (o.level == level) { bool within = true; for (int k = 0; k < 3; k++) within &= b.lo[k] >= o.lo[k] && b.lo[k] + b.many[k] <= o.lo[k] + o.many[k]; if (within) { there = true; break; } }
            if (!there) g_dirty.push_back(b);
        }
    }
    static void Compare()
    {
        g_things.resize((std::min)((size_t)16384, (std::max)(g_things.size(), g_scene.instances.size())));
        for (uint32_t n = 0; n < g_things.size(); n++)
        {
            auto& t = g_things[n]; Mesh* m = Solid(n); if (!m && !t.in) continue; const float* r = m ? g_scene.instances[n].transform : nullptr; uint32_t mesh = m ? g_scene.instances[n].mesh : 0;
            if (m && t.in && t.mesh == mesh && !memcmp(t.rows, r, 48)) continue; Thing now; now.in = m != nullptr;
            if (m)
            {
                now.mesh = mesh; memcpy(now.rows, r, 48);
                for (int k = 0; k < 3; k++) { float mid = r[k * 4 + 3], half = 0; for (int j = 0; j < 3; j++) { mid += r[k * 4 + j] * (m->d.boundsMin[j] + m->d.boundsMax[j]) * 0.5f; half += fabsf(r[k * 4 + j] * (m->d.boundsMax[j] - m->d.boundsMin[j]) * 0.5f); } now.lo[k] = mid - half; now.hi[k] = mid + half; }
                if (t.in && t.mesh == mesh) { float off = 0; for (int k = 0; k < 3; k++) off = (std::max)(off, (std::max)(fabsf(now.lo[k] - t.lo[k]), fabsf(now.hi[k] - t.hi[k]))); for (int k = 0; k < 12; k++) if (k % 4 != 3) off = (std::max)(off, fabsf(r[k] - t.rows[k]) * 2); if (off < kFinest * 0.5f) continue; }
            }
            if (t.in) Changed(t); if (now.in) Changed(now); t = now;
        }
    }
    // Before the tables are bound: what has changed, and where everything is now.
    static bool Prepare(Slot& s, bool changed)
    {
        if (!g_empty && !Create()) return false;
        if (!g_store) { g_store = Buffer(kBytes, D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATE_COMMON, true); if (!g_store) return false; g_new = true; changed = true; for (auto& l : g_levels) l = Level(); g_things.clear(); g_dirty.clear(); }
        if (!changed && g_places.res) return true;
        Compare(); std::vector<Place> all((std::max)((size_t)1, (std::min)((size_t)16384, g_tlasOf.size()))); for (auto& p : all) p.instance = ~0u;
        for (size_t n = 0; n < all.size() && n < g_tlasOf.size(); n++) if (g_tlasOf[n] < g_tlasDescs.size()) { memcpy(all[n].rows, g_tlasDescs[g_tlasOf[n]].Transform, 48); all[n].instance = g_tlasOf[n]; }
        return Fill(s, g_places, all.data(), all.size() * sizeof(Place));
    }
    static void Tell(ID3D12GraphicsCommandList4* l, uint32_t a, uint32_t b, uint32_t c, uint32_t d, const int* lo, const int* many)
    {
        uint32_t v[8] = { a, b, c, d, (uint32_t)(lo[0] & 0xffff) | (uint32_t)lo[1] << 16, (uint32_t)(lo[2] & 0xffff), (uint32_t)many[0] | (uint32_t)many[1] << 8 | (uint32_t)many[2] << 16, 0 }; l->SetComputeRoot32BitConstants(7, 8, v, 0);
    }
    static void Make(ID3D12GraphicsCommandList4* l, const Box& b, uint32_t& triangles, uint32_t& count)
    {
        static std::vector<Call> calls; calls.clear(); const float block = Size(b.level) * 4;
        for (uint32_t n = 0; n < g_things.size(); n++)
        {
            auto& t = g_things[n]; if (!t.in || !Counts(t, b.level)) continue; bool in = true; for (int k = 0; k < 3; k++) in &= t.hi[k] >= b.lo[k] * block && t.lo[k] <= (b.lo[k] + b.many[k]) * block; if (!in) continue;
            Mesh* m = Solid(n); if (!m) continue; uint32_t first = 0; auto& i = g_scene.instances[n];
            for (size_t k = 0; k < m->subs.size(); k++) { uint32_t many = m->subs[k].indexCount / 3; size_t at = i.firstMaterial + k; if (many && !m->subs[k].onlyGlows && at < g_scene.materialOf.size()) { calls.push_back({ m->firstGeometry + (uint32_t)k, n, many, first, g_scene.materials[g_scene.materialOf[at]].cutoff > 0 }); triangles += many; } first += many; }
        }
        count += (uint32_t)calls.size() * 2; uint32_t x = (b.many[0] + 3) / 4, y = (b.many[1] + 3) / 4, z = (b.many[2] + 3) / 4, level = b.level << 15;
        l->SetPipelineState(g_empty.Get()); Tell(l, 0, level, 0, 0, b.lo, b.many); l->Dispatch(x, y, z); UavBarrier(l); if (calls.empty()) return;
        for (uint32_t writing = 0; writing < 2; writing++)
        {
            if (writing) { l->SetPipelineState(g_take.Get()); Tell(l, 0, level, 0, 0, b.lo, b.many); l->Dispatch(x, y, z); UavBarrier(l); }
            l->SetPipelineState(g_fill.Get()); for (auto& c : calls) { Tell(l, c.geometry, c.thing | (c.holes ? 1 << 14 : 0) | level | writing << 17, c.triangles, c.first, b.lo, b.many); l->Dispatch((c.triangles + 63) / 64, 1, 1); } UavBarrier(l);
        }
    }
    static void Ready(ID3D12GraphicsCommandList4* l, int level) { int none[3] = {}; l->SetPipelineState(g_ready.Get()); Tell(l, 0, level << 15 | (g_levels[level].ready ? 1 << 17 : 0), 0, 0, g_levels[level].lo, none); l->Dispatch(1, 1, 1); UavBarrier(l); }
    // With all tables bound. Leaves the voxels ready for reading.
    static void Build(ID3D12GraphicsCommandList4* l, const float* eye)
    {
        l->SetComputeRootUnorderedAccessView(15, g_store->GetGPUVirtualAddress()); uint32_t triangles = 0, calls = 0, anew = 0; bool worked = g_new; if (g_new) { g_new = false; l->SetPipelineState(g_first.Get()); l->Dispatch(kBlocks / 64, 1, 1); UavBarrier(l); }
        auto room = [&] { return triangles < kTrianglesAtOnce && calls < kCallsAtOnce; };
        for (int level = 0; level < kLevels && room(); level++)
        {
            auto& w = g_levels[level]; int want[3], off = 0; for (int k = 0; k < 3; k++) { want[k] = ((int)floorf(eye[k] / (Size(level) * 4)) - kSide / 2) & ~1; off = (std::max)(off, abs(want[k] - w.lo[k])); }
            if ((w.ready || w.slab) && off >= kSide / 2) { bool was = w.ready; w = Level(); if (was) Ready(l, level); worked = true; } // somewhere else altogether
            if (!w.ready)
            {
                if (!w.slab) memcpy(w.lo, want, 12);
                while (w.slab < 4 && room()) { Box b = { level, { w.lo[0], w.lo[1], w.lo[2] + w.slab * 8 }, { kSide, kSide, 8 } }; Make(l, b, triangles, calls); w.slab++; anew |= 1 << level; worked = true; }
                if (w.slab == 4) { w.ready = true; Ready(l, level); Log("voxels: level %d ready; this frame %u triangles in %u calls", level, triangles, calls); } continue;
            }
            for (int k = 0; k < 3 && room(); k++)
            {
                int go = want[k] - w.lo[k]; if (!go) continue; int wide = (std::min)(abs(go), 4); Box b = { level, { w.lo[0], w.lo[1], w.lo[2] }, { kSide, kSide, kSide } }; b.lo[k] = go > 0 ? w.lo[k] + kSide : w.lo[k] - wide; b.many[k] = wide;
                Make(l, b, triangles, calls); anew |= 1 << level; w.lo[k] += go > 0 ? wide : -wide; Ready(l, level); worked = true;
            }
        }
        size_t done = 0;
        for (; done < g_dirty.size() && room(); done++)
        {
            Box b = g_dirty[done]; auto& w = g_levels[b.level]; bool any = true; for (int k = 0; k < 3; k++) { int from = (std::max)(b.lo[k], w.lo[k]), to = (std::min)(b.lo[k] + b.many[k], w.lo[k] + kSide); b.lo[k] = from; b.many[k] = to - from; any &= to > from; }
            if (any) { Make(l, b, triangles, calls); anew |= 1 << b.level; worked = true; }
        }
        g_dirty.erase(g_dirty.begin(), g_dirty.begin() + done);
        if (anew) { const int none[3] = {}; l->SetPipelineState(g_wide.Get()); for (int level = 0; level < kLevels; level++) if (anew >> level & 1) { Tell(l, 0, level << 15, 0, 0, none, none); l->Dispatch(2, 2, 2); } UavBarrier(l); }
        if (worked) Barrier(l, g_store.Get(), D3D12_RESOURCE_STATE_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
    }
}
