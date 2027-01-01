// Photic native plugin: keeps a ray tracing scene on the graphics card and traces it on Unity's own DirectX 12 device.
#include <windows.h>
#include <d3d12.h>
#include <wrl/client.h>
#include <algorithm>
#include <atomic>
#include <cstdarg>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <map>
#include <memory>
#include <mutex>
#include <string>
#include <unordered_map>
#include <vector>
#include <DirectXPackedVector.h>
#include "IUnityInterface.h"
#include "IUnityGraphics.h"
#include "IUnityGraphicsD3D12.h"
#include "trace.h"
#include "compare.h"
#include "settle.h"
#include "temporal.h"
#include "smooth.h"
#include "reference.h"
#include "paths.h"
#include "lightgrid.h"
#include "lightfog.h"
#include "addup.h"
#include "siltbed.h"
#include "siltmove.h"
#include "siltpress.h"
#include "siltdone.h"
#include "siltkeep.h"
#include "lightpoints.h"
#include "fit.h"
#include "findglow.h"
#include "searays.h"
#include "seacalm.h"
#include "glassrays.h"
#include "glasscalm.h"
#include "bend.h"
#include "norays.h"
#include "voxelempty.h"
#include "voxelstore.h"
#include "voxelnew.h"
#include "voxelready.h"
#include "voxelfill.h"
#include "voxelwide.h"
#include "../PhoticUpscale/frame_hooks.h"

using Microsoft::WRL::ComPtr;
#define API extern "C" UNITY_INTERFACE_EXPORT
typedef D3D12_RESOURCE_STATES State;

// ---- Shared with NativeRays.cs. Keep the layouts identical. ----
struct SubMesh { uint32_t indexStart, indexCount, baseVertex, onlyGlows; }; // onlyGlows: rays never hit it, so it needs no ray tracing shape
struct MeshDesc
{
    void *positions, *uvs, *indices;
    SubMesh* subs;
    uint32_t subCount, vertexCount, indexCount, indexSize;
    uint32_t posOffset, posStride, posFormat;
    uint32_t uvOffset, uvStride, uvFormat;     // uvFormat 255 = none
    float boundsMin[3], boundsMax[3];          // what Unity says, to check the data against
};
struct InstanceDesc { float transform[12]; uint32_t mesh, firstMaterial, flags; float glow; }; // flags: 1 = has cut-out parts, 2 = indoors, 4 = a layer painted over the ground, 8 = new, its shadow is still fading in: the upper 24 bits say since which picture, 16 = built, but no ray sees it now, 32 = large scenery that never moves, 64 = light gets through some of it, 128 = a creature
struct MaterialDesc { int32_t albedo, glowMap; float cutoff, strength; float tint[4], glow[4], st[4]; int32_t glowTexture, ground, capAlbedo, capGlow; float cap[4], capTint[4]; int32_t sharp, sharpGlow, sharpCap; float nearby; }; // glowTexture: Unity's number for it. From ground on: terrain only, see scene.hlsli
struct SkinDesc { void* data; uint32_t bytes, stride, weightAt, weightFormat, weights, boneAt, boneFormat, bones; }; // which bones move a corner, and how much. bytes = 0: data is one of Unity's buffers
struct Lamp { float at[3], range, color[3], outer, dir[3], inner; };
struct FrameParams
{
    float eye[4], corner[4], right[4], down[4];
    uint32_t width, height; int32_t bounces; uint32_t frame;
    float prevEye[4], prevX[4], prevY[4], prevZ[4];
    float rays, glowBoost, brightest, check;
    float water[4], sunDir[4], sunColor[4], sunFade[4], sky[4], memory[4], strength[4], reach[4], ripple[4], waves[4], air[4], netX[4], netY[4], sunWet[4], optics[4], panes[4], craftX[4], craftY[4], craftZ[4], craftMore[4], rippleFar[4];  // sunDir[3] = number of lamps
    // Up to here it is the shader's constant buffer.
    const struct Lamp* lamps;                  // copied by SNM_Params
    void *surface, *output, *albedoMaps, *glowMaps, *shine, *skyCube, *skyCube2;
    void *seaPlace, *seaOut, *seaOld, *ripples; // the sea's surface, see sea.hlsl, and the light under its waves; null when there is none
    void *glassPlace, *glassOut, *glassOld;     // the same for windows and pool water
    void* skyMap;                              // our own sky as a round picture, or null
    void* sharp[2];                            // finer copies of the game's textures, for what is seen directly: one-bit and smooth transparency
    uint32_t trace, triangleBudget;            // trace: 0 = only keep the scene up to date, 1 = picture from the camera, 2 = light on the game's own surfaces, 3 = the same but slow and nearly correct, 4 = path tracing
    const struct VolumeParams* volume;         // fog and light in open water, or null; copied by SNM_Params
    const struct Spot* placed; uint64_t placedCount; // glowing things that C# places in the world itself: schools of fish, holograms
};
struct VolumeParams
{
    uint32_t grid[4]; float depth[4], fog[4], ambient[4], sun[4], air[4], water[3][4], light[3][4]; int32_t moved[3][4]; float fit[4], tune[4], clouds[128][3][4];
    int32_t silt[4], siltWas[4]; float siltStep[4], siltMore[4], movers[16][3][4], points[64][4], siltLook[4]; int32_t sediment[4], siltFar[4], siltFarWas[4]; float other[4], rooms[132][4]; /* Rooms.cs */ uint32_t bare[4]; /* RayLamps.cs */ float clear[4], puffs[120][4]; /* Puffs.cs */ // silt.hlsl; siltWas, sediment, siltFar and siltFarWas are filled in here
    // Up to here it is the constant buffer of volume.hlsl.
    void *sumLight, *sumThrough, *fitLoss, *fitGlow, *lightHere, *pointsOut;
    const float* newWater[3];                  // 32x32x32 cells of 12 numbers when a level has changed: loss + clear zone, scatter + sun, glow
    const uint8_t* newSediment; int32_t newSedimentAt[4]; // 64 x 64 x 64 metres of the sediment map when it has changed, as the texture wants it; behind it the colour of its dust, 16 x 16 x 16 cells of 4 bytes
};
struct Stats
{
    double buildMs, traceMs;                   // graphics card time of the latest finished frame
    double cpuMs;                              // our own time on the render thread
    double volumeMs;                           // fog and light grid; not part of traceMs
    uint32_t meshes, waiting, instances, triangles, dataMB, sceneMB, checked, badMeshes, frames, slots;
    uint32_t glowing, spots;                   // glowing parts in the scene; points of light made from those near the camera
    uint32_t strongMaterial[12]; float strongLight[12], strongGlow[12]; double part[12]; // part: card time of each part, see Part in NativeRays.cs. The materials that give the most light here: total light, and how bright their surface is with the boost
};
// ----------------------------------------------------------------

static const uint32_t kPageSize = 64u << 20, kMaxPages = 16, kUploadSize = 8u << 20, kMaxInstances = 16384;
static const uint32_t kVolumeIn = 18, kVolumeOut = 18;
static const uint32_t kWork = 19, kDescriptors = 19 + kWork + kMaxPages + kVolumeIn + kVolumeOut; // surface, two maps, output, shine, two skies, four for the sea, three for glass, our sky, two sharper sets of textures, two for the rays of the glass
static IUnityInterfaces* g_unity;
static IUnityGraphicsD3D12v5* g_d3d;
static std::mutex g_lock;
static std::string g_log; static std::mutex g_logLock;
static bool g_ready, g_failed;

static void Log(const char* f, ...)
{
    char b[600]; va_list a; va_start(a, f); vsnprintf(b, sizeof b, f, a); va_end(a);
    std::lock_guard<std::mutex> hold(g_logLock); g_log += b; g_log += '\n';
}
static bool Ok(HRESULT hr, const char* what)
{
    if (SUCCEEDED(hr)) return true;
    HRESULT why = g_d3d && g_d3d->GetDevice() ? g_d3d->GetDevice()->GetDeviceRemovedReason() : S_OK;
    Log("FAILED: %s (0x%08X, device 0x%08X)", what, (unsigned)hr, (unsigned)why);
    g_failed = true;
    return false;
}

static ComPtr<ID3D12Device5> g_dev;
static ComPtr<ID3D12Resource> g_noScene;       // stands where the traced scene would be (t0) while no rays are traced
static ComPtr<ID3D12RootSignature> g_root;
static ComPtr<ID3D12PipelineState> g_pso, g_psoGather, g_psoCompare, g_psoSettle, g_psoTemporal, g_psoSmooth, g_psoReference, g_psoPaths, g_psoLightGrid, g_psoLightFog, g_psoSiltBed, g_psoSiltMove, g_psoSiltPress, g_psoSiltDone, g_psoSiltKeep, g_psoLightPoints, g_psoAddUp, g_psoFit, g_psoFindGlow, g_psoBend, g_psoSeaRays, g_psoSeaCalm, g_psoGlassRays, g_psoGlassCalm;
static ComPtr<ID3D12RootSignature> g_rootBend;
static ComPtr<ID3D12Resource> g_work[kWork];   // see gi.hlsl
static uint32_t g_workWidth, g_workHeight;
static const uint32_t kCells = 1u << 20;       // same as in cache.hlsli
static ComPtr<ID3D12Resource> g_cache[3];      // keys, sums, light
static ComPtr<ID3D12DescriptorHeap> g_heap;
static ComPtr<ID3D12QueryHeap> g_queries;
static uint32_t g_descSize;
static double g_tickMs;
static const uint32_t kMaxSlots = 32;
static const uint32_t kOwnParts = 4, kUnityParts = 8, kTimers = 5 + 2 * kOwnParts;
static ComPtr<ID3D12QueryHeap> g_partQueries; static ComPtr<ID3D12Resource> g_partTimes; static volatile uint64_t* g_partRead; static std::atomic<uint64_t> g_partSeen[kUnityParts]; // parts that Unity records

static ComPtr<ID3D12Resource> Buffer(uint64_t size, D3D12_HEAP_TYPE type, State state, bool uav = false)
{
    D3D12_HEAP_PROPERTIES hp = { type };
    D3D12_RESOURCE_DESC d = {};
    d.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER; d.Width = size; d.Height = 1; d.DepthOrArraySize = 1; d.MipLevels = 1;
    d.SampleDesc.Count = 1; d.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
    d.Flags = uav ? D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS : D3D12_RESOURCE_FLAG_NONE;
    ComPtr<ID3D12Resource> r;
    Ok(g_dev->CreateCommittedResource(&hp, D3D12_HEAP_FLAG_NONE, &d, state, nullptr, IID_PPV_ARGS(&r)), "buffer");
    if (r) r->SetName(L"Photic buffer");
    return r;
}

// ---- DirectX's own checker. Only there when the game runs with -force-d3d12-debug (run-api-test.ps1 -Check). ----
static std::map<std::string, uint32_t> g_complaints;   // by number and the resource it is about
static std::vector<std::string> g_lastComplaints;      // written out when the device is lost
static FILE* g_complaintFile;
static void CALLBACK OnComplaint(D3D12_MESSAGE_CATEGORY, D3D12_MESSAGE_SEVERITY severity, D3D12_MESSAGE_ID id, LPCSTR text, void*)
{
    static std::mutex own; std::lock_guard<std::mutex> hold(own);
    if (severity > D3D12_MESSAGE_SEVERITY_WARNING || !g_complaintFile) return;
    std::string key = std::to_string((int)id);
    if (auto* at = strstr(text, "resource (")) if (auto* q = strchr(at, '\'')) if (auto* e = strchr(q + 1, '\'')) key.append(q, e + 1);
    uint32_t n = ++g_complaints[key];
    char line[700];
    snprintf(line, sizeof line, "%llu %s #%s (%u times): %s\n", GetTickCount64(), severity == D3D12_MESSAGE_SEVERITY_CORRUPTION ? "CORRUPTION" : severity == D3D12_MESSAGE_SEVERITY_ERROR ? "ERROR" : "warning", key.c_str(), n, text);
    if (g_lastComplaints.size() >= 40) g_lastComplaints.erase(g_lastComplaints.begin());
    g_lastComplaints.push_back(line);
    if (id == D3D12_MESSAGE_ID_DEVICE_REMOVAL_PROCESS_AT_FAULT || id == D3D12_MESSAGE_ID_DEVICE_REMOVAL_PROCESS_POSSIBLY_AT_FAULT || id == D3D12_MESSAGE_ID_DEVICE_REMOVAL_PROCESS_NOT_AT_FAULT)
    {
        fprintf(g_complaintFile, "==== device lost, last complaints:\n");
        for (auto& l : g_lastComplaints) fputs(l.c_str(), g_complaintFile);
        fprintf(g_complaintFile, "==== totals:\n");
        for (auto& kv : g_complaints) fprintf(g_complaintFile, "%u x #%s\n", kv.second, kv.first.c_str());
        fprintf(g_complaintFile, "====\n");
    }
    else if (n > 2 && (n & (n - 1))) return;
    else fputs(line, g_complaintFile);
    fflush(g_complaintFile);
}
static void ListenToChecker(ID3D12Device* dev)
{
    ComPtr<ID3D12InfoQueue1> q;
    if (!dev || FAILED(dev->QueryInterface(IID_PPV_ARGS(&q)))) return;
    char path[MAX_PATH] = {}; HMODULE me = nullptr;
    GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCSTR)&ListenToChecker, &me);
    GetModuleFileNameA(me, path, MAX_PATH); strcat_s(path, ".checker.txt");
    if (fopen_s(&g_complaintFile, path, "w")) { g_complaintFile = nullptr; return; }
    DWORD cookie = 0;
    HRESULT hr = q->RegisterMessageCallback(OnComplaint, D3D12_MESSAGE_CALLBACK_FLAG_NONE, nullptr, &cookie);
    fprintf(g_complaintFile, "%llu listening, 0x%08X\n", GetTickCount64(), (unsigned)hr); fflush(g_complaintFile);
    Log("DirectX checker is on");
}

// ---- Handing over ----
// Unity's own ExecuteCommandList for plugins does not stay in line when several threads record drawing ("graphics jobs", which this game
// uses and which save 3 ms per frame). So we do not call it. C# lets Unity record a compute shader that does nothing, right after our
// event. We see that call, remember which of Unity's lists it went into, and when Unity submits that list we put ours right behind it.
// Buffers need no barriers across that border: DirectX resets them to "common" with every submission. The textures we share are bound
// to the marker, so Unity has already brought them into the state we need, and we leave them in it.
typedef void (STDMETHODCALLTYPE* DispatchFn)(ID3D12GraphicsCommandList*, UINT, UINT, UINT);
typedef void (STDMETHODCALLTYPE* ExecuteFn)(ID3D12CommandQueue*, UINT, ID3D12CommandList* const*);
static DispatchFn g_unityDispatch;
static ExecuteFn g_unityExecute;
struct Ours { ID3D12CommandList* list; uint64_t fence; };
static thread_local Ours t_waiting;            // recorded, but its marker has not come by yet
static std::mutex g_handLock;
static std::unordered_map<ID3D12CommandList*, std::vector<Ours>> g_behind;
static std::atomic<int> g_behindCount;
static ComPtr<ID3D12Fence> g_fence;            // our own count of finished lists
static uint64_t g_fenceNext;
static uint32_t g_missed;

#include "budget.h"

// C# has Unity record a dispatch of 7 x 11 x n groups where a part begins and ends. It never gets to the card: a timer is read there instead.
static void STDMETHODCALLTYPE OnDispatch(ID3D12GraphicsCommandList* l, UINT x, UINT y, UINT z)
{
    if (x == 7 && y == 11 && z >= 1 && z <= 2 * kUnityParts)
    {
        uint32_t i = z - 1, part = i / 2; if (!g_partRead || l->GetType() != D3D12_COMMAND_LIST_TYPE_DIRECT) return;
        l->EndQuery(g_partQueries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, i);
        budget::Stamp(l, 128 + 2 * budget::Unity0 + i);
        if (i & 1) { l->ResolveQueryData(g_partQueries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, part * 2, 2, g_partTimes.Get(), part * 16); g_partSeen[part] = GetTickCount64(); }
        return;
    }
    if (x == 7 && y == 13 && z >= 1 && z < 64) { budget::Stamp(l, 64 + z); return; } // a place on the camera, for the frame budget
    if (t_waiting.list && x == 1 && y == 1 && z == 1)
    {
        std::lock_guard<std::mutex> hold(g_handLock);
        g_behind[l].push_back(t_waiting); g_behindCount++;
        t_waiting = {};
    }
    g_unityDispatch(l, x, y, z);
}
static void STDMETHODCALLTYPE OnExecute(ID3D12CommandQueue* q, UINT n, ID3D12CommandList* const* lists)
{
    if (!g_behindCount) { budget::Hand(g_unityExecute, q, n, lists); return; }
    std::vector<ID3D12CommandList*> all; uint64_t fence = 0;
    {
        std::lock_guard<std::mutex> hold(g_handLock);
        for (UINT i = 0; i < n; i++)
        {
            all.push_back(lists[i]);
            auto it = g_behind.find(lists[i]);
            if (it == g_behind.end()) continue;
            for (auto& o : it->second) { if (o.list) all.push_back(o.list); fence = (std::max)(fence, o.fence); }
            g_behindCount -= (int)it->second.size();
            g_behind.erase(it);
        }
    }
    budget::Hand(g_unityExecute, q, (UINT)all.size(), all.data());
    if (fence) q->Signal(g_fence.Get(), fence);
}
static bool Replace(void* object, int index, void* with, void** old)
{
    void** at = *(void***)object + index; DWORD was;
    if (*at == with) return true;
    if (!VirtualProtect(at, sizeof(void*), PAGE_READWRITE, &was)) return false;
    *old = *at; *at = with;
    VirtualProtect(at, sizeof(void*), was, &was);
    return true;
}
static bool HookHandover()
{
    if (!Ok(g_dev->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&g_fence)), "fence")) return false;
    ComPtr<ID3D12CommandAllocator> a; ComPtr<ID3D12GraphicsCommandList> l;
    if (!Ok(g_dev->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&a)), "command allocator")) return false;
    if (!Ok(g_dev->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, a.Get(), nullptr, IID_PPV_ARGS(&l)), "command list")) return false;
    l->Close();
    if (Replace(l.Get(), 14, (void*)OnDispatch, (void**)&g_unityDispatch) && Replace(g_d3d->GetCommandQueue(), 10, (void*)OnExecute, (void**)&g_unityExecute)) return true;
    Log("could not follow Unity's commands"); g_failed = true;
    return false;
}

// Hands out pieces of large buffers.
struct Block { uint32_t page = ~0u, at = 0, size = 0; };
struct Pool
{
    struct Page { ComPtr<ID3D12Resource> res; std::map<uint32_t, uint32_t> free; };
    std::vector<Page> pages;
    bool scene;
    uint64_t used = 0;
    explicit Pool(bool s) : scene(s) {}

    bool Alloc(uint64_t want, Block& b)
    {
        if (want == 0 || want > kPageSize) return false;
        uint32_t size = (uint32_t)((want + 255) & ~255ull);
        for (;;)
        {
            for (uint32_t p = 0; p < pages.size(); p++)
                for (auto it = pages[p].free.begin(); it != pages[p].free.end(); ++it)
                    if (it->second >= size)
                    {
                        b.page = p; b.at = it->first; b.size = size;
                        uint32_t left = it->second - size;
                        pages[p].free.erase(it);
                        if (left) pages[p].free[b.at + size] = left;
                        used += size;
                        return true;
                    }
            if (pages.size() >= kMaxPages) return false;
            Page n;
            n.res = Buffer(kPageSize, D3D12_HEAP_TYPE_DEFAULT, scene ? D3D12_RESOURCE_STATE_RAYTRACING_ACCELERATION_STRUCTURE : D3D12_RESOURCE_STATE_COMMON, true);
            if (!n.res) return false;
            n.free[0] = kPageSize;
            pages.push_back(n);
        }
    }
    void Free(const Block& b)
    {
        if (b.page == ~0u) return;
        auto& f = pages[b.page].free;
        auto it = f.emplace(b.at, b.size).first;
        used -= b.size;
        auto next = std::next(it);
        if (next != f.end() && it->first + it->second == next->first) { it->second += next->second; f.erase(next); }
        if (it != f.begin()) { auto prev = std::prev(it); if (prev->first + prev->second == it->first) { prev->second += it->second; f.erase(it); } }
    }
    D3D12_GPU_VIRTUAL_ADDRESS At(const Block& b, uint32_t extra = 0) { return pages[b.page].res->GetGPUVirtualAddress() + b.at + extra; }
};
static Pool g_data(false), g_scenes(true);

struct GeometryGpu { uint32_t page, indexAt, indexSize, baseVertex, posAt, posStride, posFormat, uvAt, uvStride, uvFormat, posPage, pad1; };
struct InstanceGpu { uint32_t firstGeometry, firstMaterial; float glow; uint32_t indoors, born, still; };

struct Mesh
{
    MeshDesc d;
    std::vector<SubMesh> subs;
    ComPtr<ID3D12Resource> pos, uv, idx;       // Unity's buffers, held only until copied
    std::vector<uint8_t> bytes;                // or the mesh itself, laid out as in the page, when C# could read it
    Block data, blas;
    uint32_t triangles = 0, firstGeometry = 0;
    uint64_t readyAt = 0;                      // frame from which Unity's upload is certain to have finished
    bool built = false;
    // Animated shapes: how the bones move it, and for a bent copy the shape at rest, whose triangles and texture coordinates it shares.
    SkinDesc skin = {}; std::vector<uint8_t> skinBytes; ComPtr<ID3D12Resource> skinFrom; Block skinData; bool skinReady = false;
    std::shared_ptr<Mesh> rest; uint32_t restId = 0;
};
static std::unordered_map<uint32_t, std::shared_ptr<Mesh>> g_meshes;
static std::vector<uint32_t> g_queue;          // meshes waiting to be built
static std::vector<std::shared_ptr<Mesh>> g_removed;

// ---- News from the game's own thread ----
// The render thread holds g_lock for as long as it records, up to some milliseconds. The game's thread must never wait for that. So new shapes wait here, under a lock that is only
// ever held for a moment, and the render thread takes them over before it starts. Shapes that go travel with the packet that brings the list without them.
struct News { uint32_t id; std::shared_ptr<Mesh> mesh; };
static std::mutex g_newsLock; static std::vector<News> g_news, g_taken; static uint32_t g_nextMesh = 1;
static std::unordered_map<uint32_t, std::shared_ptr<Mesh>> g_sent; // the shapes as the game's thread knows them; under g_newsLock
static void TakeNews()
{
    { std::lock_guard<std::mutex> hold(g_newsLock); g_taken.swap(g_news); }
    for (auto& n : g_taken) { g_meshes[n.id] = n.mesh; if (!n.mesh->rest) g_queue.push_back(n.id); }
    g_taken.clear();
}

struct SceneData { std::vector<InstanceDesc> instances; std::vector<uint32_t> materialOf; std::vector<MaterialDesc> materials; };
struct Row3 { float m[12]; };
struct Bend { uint32_t mesh, first, count; };
// What changed in the list of traced things since the last packet: the things themselves, the end of the list of materials, and materials. "all" replaces everything. Every such packet has a number;
// if one ever got lost, the plugin asks for everything again (g_sceneLost).
struct SceneNews
{
    bool any = false, all = false; uint32_t count = 0, lists = 0, listFrom = 0, materials = 0;
    std::vector<uint32_t> at, list, materialAt; std::vector<InstanceDesc> values; std::vector<MaterialDesc> looks;
    void Clear() { any = all = false; at.clear(); list.clear(); materialAt.clear(); values.clear(); looks.clear(); }
};
struct RowNews { std::vector<uint32_t> at; std::vector<Row3> rows; void Clear() { at.clear(); rows.clear(); } };
static std::vector<uint32_t> g_tlasOf; static uint32_t g_scenePacket; static std::atomic<int> g_sceneLost; // where in the list for the card each thing is, or ~0; the number of the last packet; 1 = send everything again
static std::vector<Bend> g_newBends; static std::vector<Row3> g_newBones;
static SceneData g_scene;                      // what the render thread is using
static std::vector<D3D12_RAYTRACING_INSTANCE_DESC> g_tlasDescs;
static bool g_sceneDirty, g_moved, g_placesOld; /* g_placesOld: things have moved, come or gone since the voxels last looked */
// Changes from C# travel with the frame they belong to, so the render thread never sees a later frame's positions.
// Only the game's own thread touches these; they go along with the next packet.
static SceneNews g_newScene; static RowNews g_newRows; static std::vector<uint32_t> g_newGone; static uint32_t g_newPacket;
struct WaterLevel { std::vector<float> cells; }; struct SedimentBox { std::vector<uint8_t> cells; int32_t at[4]; };
// A patch of glow, and points on the bright pieces it was made from. The patch is for choosing, the points are what the light comes from.
static const uint32_t kPoints = 8;
struct Point { float at[3], normal[3], light[3]; };
struct Spot { float at[3], size, light[3], normal[3], area; Point points[kPoints]; };
struct Packet { FrameParams p; VolumeParams v; bool hasVolume = false; std::shared_ptr<WaterLevel> water[3]; std::shared_ptr<SedimentBox> sediment; SceneNews scene; RowNews rows; std::vector<uint32_t> gone; uint32_t number = 0; std::vector<Lamp> lamps; std::vector<Spot> placed; std::vector<Bend> bends; std::vector<Row3> bones; bool done = false; };

// ---- Glowing things as points of light ----
// findglow.hlsl measures once where on a shape the glow is; those pieces are grouped here into at most 16 spots in the shape's own space.
// Every frame the spots of everything near the camera are placed in the world and handed to the shaders. See glowlist.hlsli.
struct SpotSet { int state = 0, waited = 0; std::vector<Spot> fine; Spot whole = {}; float reach = 0; };  // 0 = not measured, 1 = on its way, 2 = known
struct SpotGpu { float at[3], range, light[3], size, normal[3]; uint32_t indoors; };
struct PointGpu { float at[3]; uint32_t normal; float light[3], size; };
struct GlowKey { uint32_t mesh, part; int32_t texture; float st[4]; bool operator<(const GlowKey& o) const { return memcmp(this, &o, sizeof *this) < 0; } };
struct Glowing { uint32_t entry, geometry, material, triangles; bool indoors, creature; float power; std::shared_ptr<SpotSet> set; };
static std::map<GlowKey, std::shared_ptr<SpotSet>> g_spotSets;
static std::vector<Glowing> g_glowing;         // made with the scene
static const uint32_t kSpots = 512, kPieceSize = 40; // as in the shaders

static void Group(const float* pieces, uint32_t n, SpotSet& out)
{
    out.state = 2;
    auto Bright = [](const float* q) { return (std::max)(q[3], (std::max)(q[4], q[5])); };
    float most = 0;
    for (uint32_t i = 0; i < n; i++) { const float* q = pieces + i * 10; if (q[9] > 1e-12f && std::isfinite(Bright(q))) most = (std::max)(most, Bright(q) / q[9]); }
    if (most <= 1e-4f) return;
    // Compressed textures are never quite black, so what is far darker than the brightest part does not count.
    std::vector<const float*> lit; float lo[3] = { 1e30f, 1e30f, 1e30f }, hi[3] = { -1e30f, -1e30f, -1e30f };
    for (uint32_t i = 0; i < n; i++)
    {
        const float* q = pieces + i * 10;
        if (!(q[9] > 1e-12f && std::isfinite(Bright(q)) && Bright(q) / q[9] > most * 0.03f)) continue;
        lit.push_back(q); for (int k = 0; k < 3; k++) { lo[k] = (std::min)(lo[k], q[k]); hi[k] = (std::max)(hi[k], q[k]); }
    }
    float extent = 1e-6f; for (int k = 0; k < 3; k++) extent = (std::max)(extent, hi[k] - lo[k]);
    out.reach = 0; for (int k = 0; k < 3; k++) out.reach = (std::max)(out.reach, (std::max)(fabsf(lo[k]), fabsf(hi[k])));
    auto Cut = [&](int parts)
    {
        struct Sum { double w = 0, at[3] = {}, light[3] = {}, normal[3] = {}, far2 = 0, area = 0, all = 0; std::vector<const float*> pieces; };
        std::map<uint32_t, Sum> cells;
        for (auto* q : lit)
        {
            uint32_t key = 0; for (int k = 0; k < 3; k++) key = key * 16 + (uint32_t)(std::min)(parts - 1, (int)((q[k] - lo[k]) / extent * parts));
            auto& c = cells[key]; double w = Bright(q);
            c.w += w; c.area += w * q[9]; c.all += q[9]; c.pieces.push_back(q);
            for (int k = 0; k < 3; k++) { c.at[k] += w * q[k]; c.light[k] += q[3 + k]; c.normal[k] += w * q[6 + k]; c.far2 += w * q[k] * q[k]; }
        }
        std::vector<Spot> v;
        for (auto& kv : cells)
        {
            auto& c = kv.second; Spot o; double wide = c.far2 / c.w + c.area / c.w * 0.25;
            for (int k = 0; k < 3; k++) { double m = c.at[k] / c.w; o.at[k] = (float)m; wide -= m * m; o.light[k] = (float)c.light[k]; o.normal[k] = (float)(c.normal[k] / c.w); }
            o.area = (float)c.all; o.size = (float)sqrt((std::max)(wide, 0.0));
            // Points on the pieces, the brighter a piece the more of them. Each stands for the same share of the light, in the colour of its piece.
            size_t i = 0; double past = Bright(c.pieces[0]), sum[3] = {};
            for (uint32_t n = 0; n < kPoints; n++)
            {
                while (i + 1 < c.pieces.size() && past < (n + 0.5) / kPoints * c.w) past += Bright(c.pieces[++i]);
                const float* q = c.pieces[i]; Point& p = o.points[n];
                for (int k = 0; k < 3; k++) { p.at[k] = q[k]; p.normal[k] = q[6 + k]; p.light[k] = (float)(q[3 + k] / Bright(q) * c.w); sum[k] += p.light[k] / kPoints; }
            }
            for (auto& p : o.points) for (int k = 0; k < 3; k++) if (sum[k] > 0) p.light[k] *= (float)(std::min)(4.0, c.light[k] / sum[k]);
            v.push_back(o);
        }
        return v;
    };
    for (int parts : { 8, 6, 5, 4, 3, 2, 1 }) { out.fine = Cut(parts); if (out.fine.size() <= 16) break; }
    out.whole = Cut(1)[0];
}

struct Slot
{
    ComPtr<ID3D12CommandAllocator> alloc;
    ComPtr<ID3D12GraphicsCommandList4> list;
    ComPtr<ID3D12Resource> upload, readback, verify;
    uint8_t* mapped = nullptr;
    uint32_t used = 0, index = 0;
    uint64_t fence = 0;
    bool timed = false, traced = false, built = false, fogged = false; uint32_t parts = 0; // parts: which of the timed parts ran, one bit each
    std::vector<ComPtr<IUnknown>> keep;        // released once the card is done
    std::vector<Block> freeData, freeScene;
    struct Measured { std::shared_ptr<SpotSet> set; uint32_t at, count; };
    std::vector<Measured> measured; ComPtr<ID3D12Resource> pieces;
    struct Check { uint32_t at, count, stride, format; float lo[3], hi[3]; };
    std::vector<Check> checks;
};
static std::vector<std::unique_ptr<Slot>> g_slots;
static ComPtr<ID3D12Resource> g_scratch, g_tlas, g_tlasScratch;
static uint64_t g_scratchSize = 32u << 20;
struct Table { ComPtr<ID3D12Resource> res; uint64_t size = 0; };
static Table g_tInstances, g_tGeometries, g_tMaterialOf, g_tMaterials;
static bool g_tlasReady, g_cubes, g_tlasOld; // g_cubes: the last picture was lit from voxels, so nothing keeps up the scene for rays; g_tlasOld: it has not been kept up and has to be built before the next ray
static Stats g_stats;
static Packet g_params[64];
// For tests: passes that are left out, to find the one that upsets the card. 1 rays of the picture, 2 fog and light grid, 4 sea, 8 smoothing and light memory, 16 glass, 32 bending of animated shapes, 64 points of light found in the scene, 128 all of it, only the scene is kept up to date
static volatile uint32_t g_leaveOut;
API void SNM_LeaveOut(uint32_t passes) { g_leaveOut = passes; }
static uint32_t g_nextParams;

// Whether this card can trace rays, and nobody asked to do without them (-photic-no-rays, for tests). Without: no ray tracing shapes are built, and only shaders without ray queries are loaded.
static int g_card = -1; static bool g_rays; // g_card: -1 not looked yet, 0 cannot do any of it, 1 without rays, 2 with rays
static int LookAtCard()
{
    ID3D12Device* dev = g_d3d ? g_d3d->GetDevice() : nullptr; if (g_card >= 0 || !dev) return g_card > 0 ? g_card : 0;
    D3D12_FEATURE_DATA_D3D12_OPTIONS o = {}; D3D12_FEATURE_DATA_D3D12_OPTIONS5 o5 = {}; int model = 0;
    dev->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS, &o, sizeof o); dev->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS5, &o5, sizeof o5);
    for (auto ask : { D3D_SHADER_MODEL_6_5, D3D_SHADER_MODEL_6_0 }) { D3D12_FEATURE_DATA_SHADER_MODEL sm = { ask }; if (SUCCEEDED(dev->CheckFeatureSupport(D3D12_FEATURE_SHADER_MODEL, &sm, sizeof sm))) { model = sm.HighestShaderModel; break; } } // an older Windows does not know the newer ones and says nothing
    bool asked = wcsstr(GetCommandLineW(), L"-photic-no-rays") != nullptr;
    g_rays = !asked && o5.RaytracingTier >= D3D12_RAYTRACING_TIER_1_1 && model >= D3D_SHADER_MODEL_6_5;
    g_card = g_rays ? 2 : model >= D3D_SHADER_MODEL_6_0 && o.TypedUAVLoadAdditionalFormats && o.ResourceBindingTier >= D3D12_RESOURCE_BINDING_TIER_2 ? 1 : 0;
    Log("ray tracing tier %d, shader model 0x%x, binding tier %d, reads from any picture %d: %s", (int)o5.RaytracingTier, model, (int)o.ResourceBindingTier, (int)o.TypedUAVLoadAdditionalFormats, g_card == 2 ? "with rays" : g_card == 0 ? "this card or driver is too old" : asked ? "without rays, as asked" : "without rays");
    return g_card;
}
// Every pass twice: with rays, and without for cards that have none and for the mode Voxel. The second kind is made when it is first needed. Path tracing and glass (RAYS) only exist with rays, the light of Voxel (VOXELS) only without.
struct Pass { ComPtr<ID3D12PipelineState>* now; D3D12_SHADER_BYTECODE code[2]; const char* what; ComPtr<ID3D12PipelineState> made[2]; };
#define PASS(to, x, what) { std::addressof(to), { { g_##x, sizeof g_##x }, { nr_##x, sizeof nr_##x } }, what }
#define RAYS(to, x, what) { std::addressof(to), { { g_##x, sizeof g_##x }, {} }, what }
#define VOXELS(to, x, what) { std::addressof(to), { {}, { nr_##x, sizeof nr_##x } }, what }
static Pass g_passes[] =
{
    PASS(g_pso, trace, "trace shader"),
    VOXELS(g_psoGather, gather, "gather shader"),
    PASS(g_psoCompare, compare, "comparing shader"),
    PASS(g_psoSettle, settle, "cache shader"),
    PASS(g_psoTemporal, temporal, "temporal shader"),
    PASS(g_psoSmooth, smooth, "smoothing shader"),
    RAYS(g_psoReference, reference, "reference shader"),
    RAYS(g_psoPaths, paths, "path tracing shader"),
    PASS(g_psoLightGrid, lightGrid, "light grid shader"),
    PASS(g_psoLightFog, lightFog, "fog light shader"),
    PASS(g_psoSiltBed, siltBedCode, "silt ground shader"),
    PASS(g_psoSiltMove, siltMoveCode, "silt shader"),
    PASS(g_psoSiltPress, siltPressCode, "silt pressure shader"),
    PASS(g_psoSiltDone, siltDoneCode, "silt flow shader"),
    PASS(g_psoSiltKeep, siltKeepCode, "silt memory shader"),
    PASS(g_psoLightPoints, lightPoints, "point light shader"),
    PASS(g_psoAddUp, addUp, "fog shader"),
    PASS(g_psoFit, fit, "fog table shader"),
    PASS(g_psoFindGlow, findGlow, "glow finding shader"),
    PASS(g_psoSeaRays, seaRays, "sea shader"),
    PASS(g_psoSeaCalm, seaCalm, "sea smoothing shader"),
    RAYS(g_psoGlassRays, glassRays, "glass shader"),
    RAYS(g_psoGlassCalm, glassCalm, "glass smoothing shader"),
};
static int g_kind = -1; // which of the two is in use
static bool UseShaders(bool rays)
{
    int k = rays ? 0 : 1; if (g_kind == k) return true;
    for (auto& p : g_passes) if (!p.made[k] && p.code[k].pShaderBytecode)
    {
        D3D12_COMPUTE_PIPELINE_STATE_DESC d = {}; d.pRootSignature = g_root.Get(); d.CS = p.code[k];
        if (!Ok(g_dev->CreateComputePipelineState(&d, IID_PPV_ARGS(p.made[k].GetAddressOf())), p.what)) return false;
    }
    for (auto& p : g_passes) *p.now = p.made[k];
    g_kind = k; return true;
}

static bool g_wantHooks; static void TraceHere(ID3D12GraphicsCommandList* list, UINT id);
static bool CreateDeviceObjects()
{
    if (g_ready) return true;
    if (g_failed || !g_d3d) return false;
    ID3D12Device* dev = g_d3d->GetDevice();
    if (!dev) { Log("no DirectX 12 device"); return false; }
    if (!Ok(dev->QueryInterface(IID_PPV_ARGS(&g_dev)), "ray tracing device")) return false;
    {
        D3D12_QUERY_HEAP_DESC d = { D3D12_QUERY_HEAP_TYPE_TIMESTAMP, 2 * kUnityParts }; g_partTimes = Buffer(16 * kUnityParts, D3D12_HEAP_TYPE_READBACK, D3D12_RESOURCE_STATE_COPY_DEST); void* at = nullptr;
        if (g_partTimes && SUCCEEDED(g_dev->CreateQueryHeap(&d, IID_PPV_ARGS(&g_partQueries))) && SUCCEEDED(g_partTimes->Map(0, nullptr, &at))) g_partRead = (volatile uint64_t*)at; // stays open: a torn number is thrown away
    }
    if (!HookHandover()) return false;
    g_wantHooks = true;
    if (!LookAtCard()) { g_failed = true; return false; }

    D3D12_DESCRIPTOR_RANGE1 ranges[10] = {}, inOut[2] = {};
    inOut[0] = { D3D12_DESCRIPTOR_RANGE_TYPE_SRV, kVolumeIn, 0, 2, D3D12_DESCRIPTOR_RANGE_FLAG_DATA_VOLATILE, 0 };
    inOut[1] = { D3D12_DESCRIPTOR_RANGE_TYPE_UAV, kVolumeOut, 0, 2, D3D12_DESCRIPTOR_RANGE_FLAG_DATA_VOLATILE, kVolumeIn };
    ranges[0] = { D3D12_DESCRIPTOR_RANGE_TYPE_SRV, 3, 5, 0, D3D12_DESCRIPTOR_RANGE_FLAG_DATA_VOLATILE, 0 };
    ranges[1] = { D3D12_DESCRIPTOR_RANGE_TYPE_UAV, 2 + kWork, 0, 0, D3D12_DESCRIPTOR_RANGE_FLAG_DATA_VOLATILE, 3 };
    ranges[2] = { D3D12_DESCRIPTOR_RANGE_TYPE_SRV, kMaxPages, 0, 1, D3D12_DESCRIPTOR_RANGE_FLAG_DATA_VOLATILE, 5 + kWork };
    ranges[4] = { D3D12_DESCRIPTOR_RANGE_TYPE_UAV, 1, 2 + kWork, 0, D3D12_DESCRIPTOR_RANGE_FLAG_DATA_VOLATILE, 10 + kWork + kMaxPages };
    ranges[5] = { D3D12_DESCRIPTOR_RANGE_TYPE_SRV, 2, 14, 0, D3D12_DESCRIPTOR_RANGE_FLAG_DATA_VOLATILE, 11 + kWork + kMaxPages };
    ranges[6] = { D3D12_DESCRIPTOR_RANGE_TYPE_UAV, 1, 3 + kWork, 0, D3D12_DESCRIPTOR_RANGE_FLAG_DATA_VOLATILE, 13 + kWork + kMaxPages };
    ranges[3] = { D3D12_DESCRIPTOR_RANGE_TYPE_SRV, 5, 9, 0, D3D12_DESCRIPTOR_RANGE_FLAG_DATA_VOLATILE, 5 + kWork + kMaxPages };
    ranges[7] = { D3D12_DESCRIPTOR_RANGE_TYPE_SRV, 1, 16, 0, D3D12_DESCRIPTOR_RANGE_FLAG_DATA_VOLATILE, 14 + kWork + kMaxPages };
    ranges[8] = { D3D12_DESCRIPTOR_RANGE_TYPE_SRV, 2, 17, 0, D3D12_DESCRIPTOR_RANGE_FLAG_DATA_VOLATILE, 15 + kWork + kMaxPages };
    ranges[9] = { D3D12_DESCRIPTOR_RANGE_TYPE_UAV, 2, 4 + kWork, 0, D3D12_DESCRIPTOR_RANGE_FLAG_DATA_VOLATILE, 17 + kWork + kMaxPages };
    D3D12_ROOT_PARAMETER1 p[19] = {};
    p[18].ParameterType = D3D12_ROOT_PARAMETER_TYPE_SRV; p[18].Descriptor = { 3, 3, D3D12_ROOT_DESCRIPTOR_FLAG_DATA_VOLATILE }; // voxels.hlsli
    p[17].ParameterType = D3D12_ROOT_PARAMETER_TYPE_SRV; p[17].Descriptor = { 2, 3, D3D12_ROOT_DESCRIPTOR_FLAG_DATA_VOLATILE };
    p[16].ParameterType = D3D12_ROOT_PARAMETER_TYPE_SRV; p[16].Descriptor = { 1, 3, D3D12_ROOT_DESCRIPTOR_FLAG_DATA_VOLATILE };
    p[14].ParameterType = D3D12_ROOT_PARAMETER_TYPE_SRV; p[14].Descriptor = { 0, 3, D3D12_ROOT_DESCRIPTOR_FLAG_DATA_VOLATILE };
    p[15].ParameterType = D3D12_ROOT_PARAMETER_TYPE_UAV; p[15].Descriptor = { 0, 3, D3D12_ROOT_DESCRIPTOR_FLAG_DATA_VOLATILE };
    p[12].ParameterType = D3D12_ROOT_PARAMETER_TYPE_CBV; p[12].Descriptor = { 2, 0, D3D12_ROOT_DESCRIPTOR_FLAG_DATA_VOLATILE };
    p[13].ParameterType = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE; p[13].DescriptorTable = { 2, inOut };
    p[0].ParameterType = D3D12_ROOT_PARAMETER_TYPE_CBV;
    for (uint32_t i = 0; i < 5; i++) { p[1 + i].ParameterType = D3D12_ROOT_PARAMETER_TYPE_SRV; p[1 + i].Descriptor.ShaderRegister = i; p[1 + i].Descriptor.Flags = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_VOLATILE; }
    p[6].ParameterType = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE; p[6].DescriptorTable = { 10, ranges };
    p[7].ParameterType = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS; p[7].Constants = { 1, 0, 8 };
    p[8].ParameterType = D3D12_ROOT_PARAMETER_TYPE_SRV; p[8].Descriptor = { 8, 0, D3D12_ROOT_DESCRIPTOR_FLAG_DATA_VOLATILE };
    for (uint32_t i = 0; i < 3; i++) { p[9 + i].ParameterType = D3D12_ROOT_PARAMETER_TYPE_UAV; p[9 + i].Descriptor = { i, 1, D3D12_ROOT_DESCRIPTOR_FLAG_DATA_VOLATILE }; }
    D3D12_STATIC_SAMPLER_DESC s[2] = {};
    for (auto& x : s) { x.Filter = D3D12_FILTER_MIN_MAG_MIP_LINEAR; x.AddressU = x.AddressV = x.AddressW = D3D12_TEXTURE_ADDRESS_MODE_WRAP; x.MaxLOD = D3D12_FLOAT32_MAX; }
    s[1].AddressU = s[1].AddressV = s[1].AddressW = D3D12_TEXTURE_ADDRESS_MODE_CLAMP; s[1].ShaderRegister = 1;
    D3D12_VERSIONED_ROOT_SIGNATURE_DESC rd = {}; rd.Version = D3D_ROOT_SIGNATURE_VERSION_1_1; rd.Desc_1_1 = { 19, p, 2, s, D3D12_ROOT_SIGNATURE_FLAG_NONE };
    ComPtr<ID3DBlob> blob, err;
    HMODULE d3d12 = GetModuleHandleW(L"d3d12.dll");
    auto serialize = (PFN_D3D12_SERIALIZE_VERSIONED_ROOT_SIGNATURE)GetProcAddress(d3d12, "D3D12SerializeVersionedRootSignature");
    HRESULT hr = serialize ? serialize(&rd, &blob, &err) : E_FAIL;
    if (err) Log("%s", (char*)err->GetBufferPointer());
    if (!Ok(hr, "root signature layout")) return false;
    if (!Ok(g_dev->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(), IID_PPV_ARGS(&g_root)), "root signature")) return false;
    if (!UseShaders(g_rays)) return false;

    {
        D3D12_ROOT_PARAMETER b[5] = {}; for (auto& x : b) x.ShaderVisibility = D3D12_SHADER_VISIBILITY_ALL;
        b[0].ParameterType = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS; b[0].Constants = { 0, 0, 12 };
        b[1].ParameterType = D3D12_ROOT_PARAMETER_TYPE_SRV;
        for (uint32_t i = 0; i < 3; i++) { b[2 + i].ParameterType = D3D12_ROOT_PARAMETER_TYPE_UAV; b[2 + i].Descriptor.ShaderRegister = i; }
        D3D12_VERSIONED_ROOT_SIGNATURE_DESC bd = {}; bd.Version = D3D_ROOT_SIGNATURE_VERSION_1_0; bd.Desc_1_0 = { 5, b, 0, nullptr, D3D12_ROOT_SIGNATURE_FLAG_NONE };
        ComPtr<ID3DBlob> bb, be;
        if (!Ok(serialize(&bd, &bb, &be), "bending layout") || !Ok(g_dev->CreateRootSignature(0, bb->GetBufferPointer(), bb->GetBufferSize(), IID_PPV_ARGS(&g_rootBend)), "bending root signature")) return false;
        D3D12_COMPUTE_PIPELINE_STATE_DESC cp = {}; cp.pRootSignature = g_rootBend.Get(); if (g_rays) cp.CS = { g_bend, sizeof g_bend }; else cp.CS = { nr_bend, sizeof nr_bend };
        if (!Ok(g_dev->CreateComputePipelineState(&cp, IID_PPV_ARGS(&g_psoBend)), "bending shader")) return false;
    }

    D3D12_DESCRIPTOR_HEAP_DESC hd = { D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV, kDescriptors * kMaxSlots, D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE };
    if (!Ok(g_dev->CreateDescriptorHeap(&hd, IID_PPV_ARGS(&g_heap)), "descriptor heap")) return false;
    g_descSize = g_dev->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
    D3D12_QUERY_HEAP_DESC qd = { D3D12_QUERY_HEAP_TYPE_TIMESTAMP, kTimers * kMaxSlots };
    if (!Ok(g_dev->CreateQueryHeap(&qd, IID_PPV_ARGS(&g_queries)), "timers")) return false;
    UINT64 freq = 0;
    if (g_d3d->GetCommandQueue() && SUCCEEDED(g_d3d->GetCommandQueue()->GetTimestampFrequency(&freq)) && freq) g_tickMs = 1000.0 / freq;

    g_noScene = Buffer(65536, D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATE_COMMON);
    if (g_rays)
    {
        D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_INPUTS in = {};
        in.Type = D3D12_RAYTRACING_ACCELERATION_STRUCTURE_TYPE_TOP_LEVEL; in.DescsLayout = D3D12_ELEMENTS_LAYOUT_ARRAY; in.NumDescs = kMaxInstances;
        in.Flags = D3D12_RAYTRACING_ACCELERATION_STRUCTURE_BUILD_FLAG_PREFER_FAST_TRACE;
        D3D12_RAYTRACING_ACCELERATION_STRUCTURE_PREBUILD_INFO info = {};
        g_dev->GetRaytracingAccelerationStructurePrebuildInfo(&in, &info);
        g_tlas = Buffer(info.ResultDataMaxSizeInBytes, D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATE_RAYTRACING_ACCELERATION_STRUCTURE, true);
        g_tlasScratch = Buffer(info.ScratchDataSizeInBytes, D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATE_COMMON, true);
        g_scratch = Buffer(g_scratchSize, D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATE_COMMON, true);
    }
    const uint32_t cell[3] = { 4, 16, 8 };
    for (int i = 0; i < 3; i++) g_cache[i] = Buffer((uint64_t)kCells * cell[i], D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATE_COMMON, true); // new memory is all zero, which means empty
    g_ready = !g_failed;
    return g_ready;
}

static float Half(uint16_t h)
{
    int e = (h >> 10) & 31, m = h & 1023; float v = e == 0 ? ldexpf((float)m, -24) : ldexpf((float)(m | 1024), e - 25);
    return h & 0x8000 ? -v : v;
}

// Called when the card has finished a slot: reads the timers and the mesh checks, and frees what it held.
static void Finish(Slot& s)
{
    if (s.timed)
    {
        uint64_t* t = nullptr; D3D12_RANGE r = { 0, 8 * kTimers };
        if (SUCCEEDED(s.readback->Map(0, &r, (void**)&t)))
        {
            if (s.built) g_stats.buildMs = (t[1] - t[0]) * g_tickMs;
            if (s.fogged || s.traced) g_stats.volumeMs = s.fogged ? (t[4] - t[3]) * g_tickMs : 0; // the other packets of a frame have no fog
            if (s.traced) for (uint32_t i = 0; i < kOwnParts; i++) g_stats.part[i] = s.parts >> i & 1 ? (t[6 + 2 * i] - t[5 + 2 * i]) * g_tickMs : 0;
            if (s.traced) { g_stats.traceMs = (t[2] - t[1]) * g_tickMs - g_stats.volumeMs; g_stats.frames++; }
            D3D12_RANGE none = {}; s.readback->Unmap(0, &none);
        }
        s.timed = false;
    }
    if (!s.checks.empty())
    {
        uint8_t* p = nullptr;
        if (SUCCEEDED(s.verify->Map(0, nullptr, (void**)&p)))
        {
            for (auto& c : s.checks)
            {
                float lo[3] = { 1e30f, 1e30f, 1e30f }, hi[3] = { -1e30f, -1e30f, -1e30f };
                for (uint32_t v = 0; v < c.count; v++)
                    for (int k = 0; k < 3; k++)
                    {
                        const uint8_t* q = p + c.at + (size_t)v * c.stride;
                        float f = c.format == 0 ? ((const float*)q)[k] : c.format == 1 ? Half(((const uint16_t*)q)[k]) : (std::max)(((const int16_t*)q)[k] / 32767.0f, -1.0f);
                        lo[k] = (std::min)(lo[k], f); hi[k] = (std::max)(hi[k], f);
                    }
                bool bad = false; float size = 0;
                for (int k = 0; k < 3; k++) size = (std::max)(size, c.hi[k] - c.lo[k]);
                float slack = size * 0.01f + 0.001f;
                for (int k = 0; k < 3; k++) if (!(lo[k] >= c.lo[k] - slack && hi[k] <= c.hi[k] + slack)) bad = true;
                g_stats.checked++;
                if (bad && g_stats.badMeshes++ < 5)
                    Log("mesh check: %u vertices, stride %u, format %u: found (%.2f %.2f %.2f)-(%.2f %.2f %.2f), Unity says (%.2f %.2f %.2f)-(%.2f %.2f %.2f)", c.count, c.stride, c.format,
                        lo[0], lo[1], lo[2], hi[0], hi[1], hi[2], c.lo[0], c.lo[1], c.lo[2], c.hi[0], c.hi[1], c.hi[2]);
            }
            D3D12_RANGE none = {}; s.verify->Unmap(0, &none);
        }
        s.checks.clear();
    }
    if (!s.measured.empty())
    {
        uint8_t* p = nullptr;
        if (SUCCEEDED(s.pieces->Map(0, nullptr, (void**)&p)))
        {
            for (auto& m : s.measured) Group((const float*)(p + m.at), m.count, *m.set);
            D3D12_RANGE none = {}; s.pieces->Unmap(0, &none);
        }
        s.measured.clear(); s.pieces.Reset();
    }
    s.verify.Reset();
    s.keep.clear();
    for (auto& b : s.freeData) g_data.Free(b);
    for (auto& b : s.freeScene) g_scenes.Free(b);
    s.freeData.clear(); s.freeScene.clear();
    s.fence = 0;
}

static Slot* Acquire(bool ownList = true)
{
    uint64_t done = g_fence->GetCompletedValue();
    Slot* pick = nullptr;
    // Oldest first, so the statistics end on the newest.
    std::vector<Slot*> finished;
    for (auto& s : g_slots) if (s->fence && s->fence <= done) finished.push_back(s.get());
    std::sort(finished.begin(), finished.end(), [](Slot* a, Slot* b) { return a->fence < b->fence; });
    for (auto* s : finished) Finish(*s);
    for (auto& s : g_slots) if (!s->fence) { pick = s.get(); break; }
    if (!pick)
    {
        if (g_slots.size() >= kMaxSlots) return nullptr;
        auto s = std::make_unique<Slot>();
        s->index = (uint32_t)g_slots.size();
        if (!Ok(g_dev->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&s->alloc)), "command allocator")) return nullptr;
        if (!Ok(g_dev->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, s->alloc.Get(), nullptr, IID_PPV_ARGS(&s->list)), "command list")) return nullptr;
        s->list->Close();
        s->list->SetName(L"Photic commands"); s->alloc->SetName(L"Photic commands memory");
        s->upload = Buffer(kUploadSize, D3D12_HEAP_TYPE_UPLOAD, D3D12_RESOURCE_STATE_GENERIC_READ);
        s->readback = Buffer(256, D3D12_HEAP_TYPE_READBACK, D3D12_RESOURCE_STATE_COPY_DEST);
        if (g_failed) return nullptr;
        D3D12_RANGE none = {}; s->upload->Map(0, &none, (void**)&s->mapped);
        pick = s.get();
        g_slots.push_back(std::move(s));
    }
    pick->used = 0; pick->traced = false; pick->built = false; pick->fogged = false; pick->parts = 0;
    if (ownList) { pick->alloc->Reset(); pick->list->Reset(pick->alloc.Get(), nullptr); }
    return pick;
}

static void Barrier(ID3D12GraphicsCommandList4* l, ID3D12Resource* r, State a, State b)
{
    D3D12_RESOURCE_BARRIER x = {}; x.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION; x.Transition = { r, D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES, a, b };
    l->ResourceBarrier(1, &x);
}
static void UavBarrier(ID3D12GraphicsCommandList4* l, ID3D12Resource* r = nullptr)
{
    D3D12_RESOURCE_BARRIER x = {}; x.Type = D3D12_RESOURCE_BARRIER_TYPE_UAV; x.UAV.pResource = r;
    l->ResourceBarrier(1, &x);
}
static bool Upload(Slot& s, const void* data, uint64_t size, uint64_t& at)
{
    uint64_t a = (s.used + 255) & ~255ull;
    if (a + size > kUploadSize) return false;
    memcpy(s.mapped + a, data, size);
    s.used = (uint32_t)(a + size); at = a;
    return true;
}
static bool Fill(Slot& s, Table& t, const void* data, uint64_t size)
{
    if (!size) return t.res != nullptr;
    if (t.size < size)
    {
        if (t.res) s.keep.push_back(t.res);
        t.size = (size * 3 / 2 + 65535) & ~65535ull;
        t.res = Buffer(t.size, D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATE_COMMON);
        if (!t.res) return false;
    }
    uint64_t at;
    if (!Upload(s, data, size, at)) { Log("scene tables do not fit the upload buffer"); return false; }
    Barrier(s.list.Get(), t.res.Get(), D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_DEST);
    s.list->CopyBufferRegion(t.res.Get(), 0, s.upload.Get(), at, size);
    Barrier(s.list.Get(), t.res.Get(), D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_COMMON);
    return true;
}

static bool Copy(Slot& s, ID3D12Resource* from, ID3D12Resource* to, uint64_t at, uint64_t want)
{
    if (from->GetDesc().Width < want) return false;
    s.list->CopyBufferRegion(to, at, from, 0, want);
    return true;
}

// A mesh in its page: positions, then texture coordinates if they were kept apart, then indices.
static uint32_t UvsAt(const MeshDesc& d) { return (d.vertexCount * d.posStride + 15) & ~15u; }
static uint32_t IndicesAt(const MeshDesc& d) { return (UvsAt(d) + (d.uvFormat != 255 && d.uvs != d.positions ? d.vertexCount * d.uvStride : 0) + 15) & ~15u; }

// Copies waiting meshes out of Unity and builds their ray tracing shape, a limited number per frame.
static bool BuildMeshes(Slot& s, uint32_t budget)
{
    uint64_t frame = g_d3d->GetNextFrameFenceValue();
    struct Job { std::shared_ptr<Mesh> m; std::vector<D3D12_RAYTRACING_GEOMETRY_DESC> geo; D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_DESC desc; uint64_t scratch; };
    std::vector<Job> jobs;
    uint32_t triangles = 0, taken = 0; bool built = false;
    uint64_t verifySize = 0;
    std::vector<bool> pageUsed(kMaxPages, false);
    jobs.reserve(g_queue.size());
    auto* l = s.list.Get();

    ComPtr<ID3D12Resource> direct; uint8_t* directTo = nullptr; uint64_t directAt = 0, directSize = 0;
    for (size_t i = 0; i < g_queue.size() && i < 256; i++)
    {
        auto it = g_meshes.find(g_queue[i]);
        if (it != g_meshes.end()) directSize += (it->second->bytes.size() + 15) & ~15ull;
    }

    for (; taken < g_queue.size() && taken < 256 && (triangles < budget || (g_rays ? jobs.empty() : !built)) && jobs.size() < 256; taken++)
    {
        auto it = g_meshes.find(g_queue[taken]);
        if (it == g_meshes.end()) continue;
        auto m = it->second;
        if (frame < m->readyAt) break;
        const MeshDesc& d = m->d;
        uint64_t posSize = (uint64_t)d.vertexCount * d.posStride, uvSize = d.uvFormat != 255 && d.uvs != d.positions ? (uint64_t)d.vertexCount * d.uvStride : 0;
        uint64_t idxSize = (uint64_t)d.indexCount * d.indexSize;
        uint64_t uvAt = (posSize + 15) & ~15ull, idxAt = (uvAt + uvSize + 15) & ~15ull;
        if (!g_data.Alloc(idxAt + idxSize + 8, m->data)) { Log("mesh skipped: %llu bytes do not fit", idxAt + idxSize); continue; }
        ID3D12Resource* page = g_data.pages[m->data.page].res.Get();
        if (!pageUsed[m->data.page]) { pageUsed[m->data.page] = true; Barrier(l, page, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_DEST); }
        bool ok = true;
        if (!m->bytes.empty())
        {
            if (!direct)
            {
                D3D12_RANGE none = { 0, 0 };
                direct = Buffer(directSize, D3D12_HEAP_TYPE_UPLOAD, D3D12_RESOURCE_STATE_GENERIC_READ);
                if (!direct || FAILED(direct->Map(0, &none, (void**)&directTo))) { Log("no memory to upload meshes"); return false; }
                s.keep.push_back(direct);
            }
            memcpy(directTo + directAt, m->bytes.data(), m->bytes.size());
            l->CopyBufferRegion(page, m->data.at, direct.Get(), directAt, m->bytes.size());
            directAt += (m->bytes.size() + 15) & ~15ull;
            std::vector<uint8_t>().swap(m->bytes);
        }
        else ok = Copy(s, m->pos.Get(), page, m->data.at, posSize) && (!uvSize || Copy(s, m->uv.Get(), page, m->data.at + uvAt, uvSize))
               && Copy(s, m->idx.Get(), page, m->data.at + idxAt, idxSize);
        if (m->pos) s.keep.push_back(m->pos); if (m->uv) s.keep.push_back(m->uv); if (m->idx) s.keep.push_back(m->idx);
        m->pos.Reset(); m->uv.Reset(); m->idx.Reset();
        if (!ok) { Log("mesh skipped: Unity's buffer is smaller than the mesh (%u vertices x %u, %u indices)", d.vertexCount, d.posStride, d.indexCount); s.freeData.push_back(m->data); m->data = Block(); continue; }

        if (m->subs[0].onlyGlows) { for (auto& sub : m->subs) triangles += sub.indexCount / 30; m->built = true; built = true; continue; }
        if (!g_rays) { for (auto& sub : m->subs) m->triangles += sub.indexCount / 3; triangles += m->triangles; m->built = built = true; continue; }
        Job j; j.m = m;
        for (auto& sub : m->subs)
        {
            D3D12_RAYTRACING_GEOMETRY_DESC g = {};
            g.Type = D3D12_RAYTRACING_GEOMETRY_TYPE_TRIANGLES;
            auto& t = g.Triangles;
            t.VertexFormat = d.posFormat == 0 ? DXGI_FORMAT_R32G32B32_FLOAT : d.posFormat == 1 ? DXGI_FORMAT_R16G16B16A16_FLOAT : DXGI_FORMAT_R16G16B16A16_SNORM;
            t.VertexCount = d.vertexCount - sub.baseVertex;
            t.VertexBuffer = { g_data.At(m->data, d.posOffset + sub.baseVertex * d.posStride), d.posStride };
            t.IndexFormat = d.indexSize == 2 ? DXGI_FORMAT_R16_UINT : DXGI_FORMAT_R32_UINT;
            t.IndexCount = sub.indexCount;
            t.IndexBuffer = g_data.At(m->data, (uint32_t)idxAt + sub.indexStart * d.indexSize);
            j.geo.push_back(g);
            m->triangles += sub.indexCount / 3;
        }
        j.desc = {};
        auto& in = j.desc.Inputs;
        in.Type = D3D12_RAYTRACING_ACCELERATION_STRUCTURE_TYPE_BOTTOM_LEVEL; in.DescsLayout = D3D12_ELEMENTS_LAYOUT_ARRAY;
        in.Flags = D3D12_RAYTRACING_ACCELERATION_STRUCTURE_BUILD_FLAG_PREFER_FAST_TRACE;
        in.NumDescs = (UINT)j.geo.size(); in.pGeometryDescs = j.geo.data();
        D3D12_RAYTRACING_ACCELERATION_STRUCTURE_PREBUILD_INFO info = {};
        g_dev->GetRaytracingAccelerationStructurePrebuildInfo(&in, &info);
        if (!info.ResultDataMaxSizeInBytes || !g_scenes.Alloc(info.ResultDataMaxSizeInBytes, m->blas)) { Log("mesh skipped: shape of %llu bytes does not fit", info.ResultDataMaxSizeInBytes); s.freeData.push_back(m->data); m->data = Block(); continue; }
        j.desc.DestAccelerationStructureData = g_scenes.At(m->blas);
        j.scratch = (info.ScratchDataSizeInBytes + 255) & ~255ull;
        triangles += m->triangles;
        if (g_stats.checked + (uint32_t)jobs.size() < 100000 && verifySize + posSize < (48u << 20))
        {
            Slot::Check c = { (uint32_t)verifySize + d.posOffset, d.vertexCount, d.posStride, d.posFormat };
            memcpy(c.lo, d.boundsMin, 12); memcpy(c.hi, d.boundsMax, 12);
            s.checks.push_back(c);
            verifySize += (posSize + 15) & ~15ull;
        }
        jobs.push_back(std::move(j));
        jobs.back().desc.Inputs.pGeometryDescs = jobs.back().geo.data();
    }
    g_queue.erase(g_queue.begin(), g_queue.begin() + taken);
    for (uint32_t p = 0; p < kMaxPages; p++) if (pageUsed[p]) Barrier(l, g_data.pages[p].res.Get(), D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_COPY_SOURCE);

    if (!s.checks.empty())
    {
        s.verify = Buffer(verifySize, D3D12_HEAP_TYPE_READBACK, D3D12_RESOURCE_STATE_COPY_DEST);
        uint32_t c = 0; uint64_t at = 0;
        if (s.verify) for (auto& j : jobs)
        {
            uint64_t posSize = (uint64_t)j.m->d.vertexCount * j.m->d.posStride;
            if (c >= s.checks.size() || s.checks[c].at != at + j.m->d.posOffset) continue;
            l->CopyBufferRegion(s.verify.Get(), at, g_data.pages[j.m->data.page].res.Get(), j.m->data.at, posSize & ~3ull);
            at += (posSize + 15) & ~15ull; c++;
        }
        else s.checks.clear();
    }
    for (uint32_t p = 0; p < kMaxPages; p++) if (pageUsed[p]) Barrier(l, g_data.pages[p].res.Get(), D3D12_RESOURCE_STATE_COPY_SOURCE, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);

    uint64_t at = 0;
    for (auto& j : jobs)
    {
        if (j.scratch > g_scratchSize)
        {
            s.keep.push_back(g_scratch); g_scratchSize = j.scratch * 5 / 4;
            g_scratch = Buffer(g_scratchSize, D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATE_COMMON, true); at = 0;
            if (!g_scratch) return false;
        }
        if (at + j.scratch > g_scratchSize) { UavBarrier(l); at = 0; }
        j.desc.ScratchAccelerationStructureData = g_scratch->GetGPUVirtualAddress() + at;
        at += j.scratch;
        l->BuildRaytracingAccelerationStructure(&j.desc, 0, nullptr);
        j.m->built = true;
    }
    if (!jobs.empty()) UavBarrier(l);
    for (uint32_t p = 0; p < kMaxPages; p++) if (pageUsed[p]) Barrier(l, g_data.pages[p].res.Get(), D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, D3D12_RESOURCE_STATE_COMMON);
    return !jobs.empty() || built;
}

// Bends the animated shapes near the player into this frame's pose, and fits their ray tracing shapes to it.
static void BendMeshes(Slot& s, const std::vector<Bend>& bends, const std::vector<Row3>& bones)
{
    auto* l = s.list.Get(); std::vector<Mesh*> now; std::vector<const Bend*> how; std::vector<Mesh*> fresh; std::vector<bool> used(kMaxPages, false);
    for (auto& b : bends)
    {
        auto it = g_meshes.find(b.mesh); if (it == g_meshes.end() || !it->second->rest) continue;
        Mesh& m = *it->second; Mesh& r = *m.rest; if (!r.built || (size_t)b.first + b.count > bones.size() || !b.count) continue;
        if (!r.skinReady)
        {
            uint64_t size = (uint64_t)r.d.vertexCount * r.skin.stride; if (!size) continue;
            if (r.skinData.page == ~0u && !g_data.Alloc((size + 3) & ~3ull, r.skinData)) continue;
            r.skinReady = true; fresh.push_back(&r);
        }
        if (m.data.page == ~0u && !g_data.Alloc((uint64_t)m.d.vertexCount * 12, m.data)) continue;
        used[r.data.page] = used[r.skinData.page] = used[m.data.page] = true; now.push_back(&m); how.push_back(&b);
    }
    if (now.empty() && fresh.empty()) return;
    for (Mesh* r : fresh)
    {
        auto* page = g_data.pages[r->skinData.page].res.Get(); uint64_t size = (uint64_t)r->d.vertexCount * r->skin.stride; ComPtr<ID3D12Resource> from = r->skinFrom;
        if (!from)
        {
            from = Buffer(size, D3D12_HEAP_TYPE_UPLOAD, D3D12_RESOURCE_STATE_GENERIC_READ); uint8_t* to = nullptr; D3D12_RANGE none = { 0, 0 };
            if (!from || FAILED(from->Map(0, &none, (void**)&to))) return;
            memcpy(to, r->skinBytes.data(), (size_t)size); from->Unmap(0, nullptr); std::vector<uint8_t>().swap(r->skinBytes);
        }
        Barrier(l, page, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_DEST);
        if (from->GetDesc().Width >= size) l->CopyBufferRegion(page, r->skinData.at, from.Get(), 0, size); else Log("the bones of a shape of %u corners are not where they should be", r->d.vertexCount);
        Barrier(l, page, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_COMMON);
        s.keep.push_back(from); r->skinFrom.Reset();
    }
    uint64_t bonesAt; if (!Upload(s, bones.data(), bones.size() * sizeof(Row3), bonesAt)) { Log("too many bones for the upload buffer"); return; }
    for (uint32_t p = 0; p < kMaxPages; p++) if (used[p]) Barrier(l, g_data.pages[p].res.Get(), D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
    l->SetComputeRootSignature(g_rootBend.Get()); l->SetPipelineState(g_psoBend.Get());
    for (size_t i = 0; i < now.size(); i++)
    {
        Mesh& m = *now[i]; Mesh& r = *m.rest; auto& k = r.skin;
        uint32_t c[12] = { r.d.vertexCount, r.d.posOffset, r.d.posStride, r.d.posFormat, k.stride, k.weightAt, k.weightFormat, k.weights, k.boneAt, k.boneFormat, k.bones, how[i]->count };
        l->SetComputeRoot32BitConstants(0, 12, c, 0);
        l->SetComputeRootShaderResourceView(1, s.upload->GetGPUVirtualAddress() + bonesAt + (uint64_t)how[i]->first * sizeof(Row3));
        l->SetComputeRootUnorderedAccessView(2, g_data.At(r.data)); l->SetComputeRootUnorderedAccessView(3, g_data.At(r.skinData)); l->SetComputeRootUnorderedAccessView(4, g_data.At(m.data));
        l->Dispatch((r.d.vertexCount + 63) / 64, 1, 1);
    }
    for (uint32_t p = 0; p < kMaxPages; p++) if (used[p]) Barrier(l, g_data.pages[p].res.Get(), D3D12_RESOURCE_STATE_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
    uint64_t at = 0;
    for (Mesh* m : now)
    {
        if (g_cubes && m->built) continue; // follows with its next move once rays are back
        if (!g_rays) { if (!m->built) { m->built = true; m->triangles = m->rest->triangles; g_sceneDirty = true; } continue; }
        Mesh& r = *m->rest; const MeshDesc& d = r.d; std::vector<D3D12_RAYTRACING_GEOMETRY_DESC> geo; uint32_t idxAt = IndicesAt(d);
        for (auto& sub : r.subs)
        {
            D3D12_RAYTRACING_GEOMETRY_DESC g = {}; g.Type = D3D12_RAYTRACING_GEOMETRY_TYPE_TRIANGLES; auto& t = g.Triangles;
            t.VertexFormat = DXGI_FORMAT_R32G32B32_FLOAT; t.VertexCount = d.vertexCount - sub.baseVertex; t.VertexBuffer = { g_data.At(m->data, sub.baseVertex * 12), 12 };
            t.IndexFormat = d.indexSize == 2 ? DXGI_FORMAT_R16_UINT : DXGI_FORMAT_R32_UINT; t.IndexCount = sub.indexCount; t.IndexBuffer = g_data.At(r.data, idxAt + sub.indexStart * d.indexSize);
            geo.push_back(g);
        }
        D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_DESC b = {}; auto& in = b.Inputs;
        in.Type = D3D12_RAYTRACING_ACCELERATION_STRUCTURE_TYPE_BOTTOM_LEVEL; in.DescsLayout = D3D12_ELEMENTS_LAYOUT_ARRAY; in.NumDescs = (UINT)geo.size(); in.pGeometryDescs = geo.data();
        in.Flags = D3D12_RAYTRACING_ACCELERATION_STRUCTURE_BUILD_FLAG_ALLOW_UPDATE | D3D12_RAYTRACING_ACCELERATION_STRUCTURE_BUILD_FLAG_PREFER_FAST_TRACE;
        D3D12_RAYTRACING_ACCELERATION_STRUCTURE_PREBUILD_INFO info = {}; g_dev->GetRaytracingAccelerationStructurePrebuildInfo(&in, &info);
        if (!m->built && !g_scenes.Alloc(info.ResultDataMaxSizeInBytes, m->blas)) continue;
        uint64_t scratch = ((m->built ? info.UpdateScratchDataSizeInBytes : info.ScratchDataSizeInBytes) + 255) & ~255ull;
        if (scratch > g_scratchSize)
        {
            s.keep.push_back(g_scratch); g_scratchSize = scratch * 5 / 4; g_scratch = Buffer(g_scratchSize, D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATE_COMMON, true); at = 0; if (!g_scratch) return;
        }
        if (at + scratch > g_scratchSize) { UavBarrier(l); at = 0; }
        b.DestAccelerationStructureData = g_scenes.At(m->blas); b.ScratchAccelerationStructureData = g_scratch->GetGPUVirtualAddress() + at; at += scratch;
        if (m->built) { b.SourceAccelerationStructureData = b.DestAccelerationStructureData; in.Flags |= D3D12_RAYTRACING_ACCELERATION_STRUCTURE_BUILD_FLAG_PERFORM_UPDATE; }
        else { m->built = true; m->triangles = r.triangles; g_sceneDirty = true; }
        l->BuildRaytracingAccelerationStructure(&b, 0, nullptr);
    }
    UavBarrier(l); g_moved = true;
    for (uint32_t p = 0; p < kMaxPages; p++) if (used[p]) Barrier(l, g_data.pages[p].res.Get(), D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, D3D12_RESOURCE_STATE_COMMON);
}

static void BuildTopLevel(Slot& s)
{
    auto& tlas = g_tlasDescs;
    g_moved = false; g_tlasReady = false; g_placesOld = true;
    if (tlas.empty()) return;
    if (!g_rays || g_cubes) { g_tlasReady = true; g_tlasOld = g_rays; return; } g_tlasOld = false;
    uint64_t at;
    if (!Upload(s, tlas.data(), tlas.size() * sizeof tlas[0], at)) { Log("too many objects for the upload buffer"); return; }
    D3D12_BUILD_RAYTRACING_ACCELERATION_STRUCTURE_DESC d = {};
    d.Inputs.Type = D3D12_RAYTRACING_ACCELERATION_STRUCTURE_TYPE_TOP_LEVEL; d.Inputs.DescsLayout = D3D12_ELEMENTS_LAYOUT_ARRAY;
    d.Inputs.Flags = D3D12_RAYTRACING_ACCELERATION_STRUCTURE_BUILD_FLAG_PREFER_FAST_TRACE;
    d.Inputs.NumDescs = (UINT)tlas.size(); d.Inputs.InstanceDescs = s.upload->GetGPUVirtualAddress() + at;
    d.DestAccelerationStructureData = g_tlas->GetGPUVirtualAddress(); d.ScratchAccelerationStructureData = g_tlasScratch->GetGPUVirtualAddress();
    UavBarrier(s.list.Get());
    s.list->BuildRaytracingAccelerationStructure(&d, 0, nullptr);
    UavBarrier(s.list.Get());
    g_tlasReady = true;
}

// Lists every object with its shape, position and materials. Runs only when objects or meshes were added or removed.
static void BuildScene(Slot& s)
{
    std::vector<GeometryGpu> geometries;
    for (auto& kv : g_meshes)
    {
        Mesh& m = *kv.second;
        if (!m.built) continue;
        const MeshDesc& d = m.d;
        const Mesh& flat = m.rest ? *m.rest : m; // where triangles and texture coordinates are
        uint32_t uvAt = UvsAt(d), idxAt = IndicesAt(d); bool separate = d.uvFormat != 255 && d.uvs != d.positions;
        m.firstGeometry = (uint32_t)geometries.size();
        uint32_t firstTriangle = 0;
        for (auto& sub : flat.subs)
        {
            GeometryGpu g = {}; g.pad1 = firstTriangle | (&sub == &flat.subs.back() ? 1u << 31 : 0); firstTriangle += sub.indexCount / 3; // for the voxels, which know triangles by their number in the whole shape
            g.page = flat.data.page; g.indexAt = flat.data.at + idxAt + sub.indexStart * d.indexSize; g.indexSize = d.indexSize; g.baseVertex = sub.baseVertex;
            g.posPage = m.data.page; g.posAt = m.data.at + (m.rest ? 0 : d.posOffset); g.posStride = m.rest ? 12 : d.posStride; g.posFormat = m.rest ? 0 : d.posFormat;
            g.uvAt = flat.data.at + (separate ? uvAt : 0) + d.uvOffset; g.uvStride = d.uvStride; g.uvFormat = d.uvFormat;
            geometries.push_back(g);
        }
    }
    auto& tlas = g_tlasDescs; tlas.clear(); g_tlasOf.assign(g_scene.instances.size(), ~0u); g_glowing.clear();
    if (g_spotSets.size() > 4000) for (auto it = g_spotSets.begin(); it != g_spotSets.end();) it = it->second.use_count() == 1 ? g_spotSets.erase(it) : std::next(it);
    std::vector<InstanceGpu> instances;
    uint32_t triangles = 0;
    for (uint32_t n = 0; n < g_scene.instances.size(); n++)
    {
        auto& i = g_scene.instances[n];
        auto it = g_meshes.find(i.mesh); if (it != g_meshes.end() && it->second->rest && !it->second->built) it = g_meshes.find(it->second->restId); // not bent yet
        if (it == g_meshes.end() || !it->second->built || tlas.size() >= kMaxInstances) continue;
        D3D12_RAYTRACING_INSTANCE_DESC r = {};
        memcpy(r.Transform, i.transform, 48);
        r.InstanceID = (UINT)tlas.size(); r.InstanceMask = i.flags & 16 ? 0 : i.flags & 4 ? 2 : (i.flags & 64 ? 5 : 1) | ((i.flags & 0x108) == 0x100 ? 0 : 8); // as in scene.hlsli; 4: soft.hlsli; 0x100, only where 8 is not set: part of the vehicle around the eye
        r.Flags = D3D12_RAYTRACING_INSTANCE_FLAG_TRIANGLE_CULL_DISABLE | (i.flags & 9 ? D3D12_RAYTRACING_INSTANCE_FLAG_FORCE_NON_OPAQUE : D3D12_RAYTRACING_INSTANCE_FLAG_FORCE_OPAQUE);
        if (it->second->blas.page != ~0u) r.AccelerationStructure = g_scenes.At(it->second->blas); // none for things that only glow: the card skips those
        auto& subs = it->second->rest ? it->second->rest->subs : it->second->subs;
        if (!(i.flags & 16)) for (uint32_t k = 0; k < subs.size() && i.firstMaterial + k < g_scene.materialOf.size(); k++)
        {
            uint32_t at = g_scene.materialOf[i.firstMaterial + k]; auto& m = g_scene.materials[at];
            if (m.glowMap < 0 && (m.ground & 3) != 2 || m.ground && m.glowMap < 0 && m.capGlow < 0 || m.glow[0] + m.glow[1] + m.glow[2] <= 0) continue;
            GlowKey key; memset(&key, 0, sizeof key); key.mesh = it->second->rest ? it->second->restId : it->first; key.part = k; key.texture = m.glowTexture; memcpy(key.st, m.st, 16);
            auto& set = g_spotSets[key]; if (!set) set = std::make_shared<SpotSet>();
            g_glowing.push_back({ (uint32_t)tlas.size(), it->second->firstGeometry + k, at, subs[k].indexCount / 3, (i.flags & 2) != 0, (i.flags & 128) != 0, i.glow, set });
        }
        g_tlasOf[n] = (uint32_t)tlas.size(); tlas.push_back(r);
        instances.push_back({ it->second->firstGeometry, i.firstMaterial, i.glow, i.flags >> 1 & 1, i.flags & 8 ? i.flags >> 8 : ~0u, i.flags >> 5 & 1 });
        triangles += it->second->triangles;
    }
    g_stats.glowing = (uint32_t)g_glowing.size(); g_stats.instances = (uint32_t)tlas.size(); g_stats.triangles = triangles;
    g_sceneDirty = false;
    g_tlasReady = false;
    if (tlas.empty()) return;
    if (!Fill(s, g_tGeometries, geometries.data(), geometries.size() * sizeof(GeometryGpu)) || !Fill(s, g_tInstances, instances.data(), instances.size() * sizeof(InstanceGpu))
        || !Fill(s, g_tMaterialOf, g_scene.materialOf.data(), g_scene.materialOf.size() * 4) || !Fill(s, g_tMaterials, g_scene.materials.data(), g_scene.materials.size() * sizeof(MaterialDesc))) return;
    BuildTopLevel(s);
}

#include "voxels.h"

// Unity makes its textures without saying what the numbers are. A view must say it: one without crashes the driver much later, in some other place.
// So every such format is in this list, also those that nothing uses yet.
static DXGI_FORMAT Typed(DXGI_FORMAT f)
{
    switch (f)
    {
    case DXGI_FORMAT_R32G32B32A32_TYPELESS: return DXGI_FORMAT_R32G32B32A32_FLOAT;
    case DXGI_FORMAT_R16G16B16A16_TYPELESS: return DXGI_FORMAT_R16G16B16A16_FLOAT;
    case DXGI_FORMAT_R32G32B32_TYPELESS: return DXGI_FORMAT_R32G32B32_FLOAT;
    case DXGI_FORMAT_R32G32_TYPELESS: return DXGI_FORMAT_R32G32_FLOAT;
    case DXGI_FORMAT_R32_TYPELESS: return DXGI_FORMAT_R32_FLOAT;
    case DXGI_FORMAT_R16G16_TYPELESS: return DXGI_FORMAT_R16G16_FLOAT;
    case DXGI_FORMAT_R16_TYPELESS: return DXGI_FORMAT_R16_FLOAT;
    case DXGI_FORMAT_R10G10B10A2_TYPELESS: return DXGI_FORMAT_R10G10B10A2_UNORM;
    case DXGI_FORMAT_R8G8_TYPELESS: return DXGI_FORMAT_R8G8_UNORM;
    case DXGI_FORMAT_R8_TYPELESS: return DXGI_FORMAT_R8_UNORM;
    case DXGI_FORMAT_R32G8X24_TYPELESS: return DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS;
    case DXGI_FORMAT_R24G8_TYPELESS: return DXGI_FORMAT_R24_UNORM_X8_TYPELESS;
    case DXGI_FORMAT_B8G8R8X8_TYPELESS: return DXGI_FORMAT_B8G8R8X8_UNORM_SRGB;
    case DXGI_FORMAT_BC2_TYPELESS: return DXGI_FORMAT_BC2_UNORM_SRGB;
    case DXGI_FORMAT_BC4_TYPELESS: return DXGI_FORMAT_BC4_UNORM;
    case DXGI_FORMAT_BC5_TYPELESS: return DXGI_FORMAT_BC5_UNORM;
    case DXGI_FORMAT_R8G8B8A8_TYPELESS: return DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
    case DXGI_FORMAT_B8G8R8A8_TYPELESS: return DXGI_FORMAT_B8G8R8A8_UNORM_SRGB;
    case DXGI_FORMAT_BC1_TYPELESS: return DXGI_FORMAT_BC1_UNORM_SRGB;
    case DXGI_FORMAT_BC3_TYPELESS: return DXGI_FORMAT_BC3_UNORM_SRGB;
    case DXGI_FORMAT_BC6H_TYPELESS: return DXGI_FORMAT_BC6H_UF16;
    case DXGI_FORMAT_BC7_TYPELESS: return DXGI_FORMAT_BC7_UNORM_SRGB;
    default: return f;
    }
}

static bool MakeWork(Slot& s, uint32_t w, uint32_t h)
{
    if (g_workWidth == w && g_workHeight == h) return true;
    for (uint32_t i = 0; i < kWork; i++)
    {
        if (g_work[i]) s.keep.push_back(g_work[i]);
        g_work[i].Reset();
        D3D12_HEAP_PROPERTIES hp = { D3D12_HEAP_TYPE_DEFAULT };
        D3D12_RESOURCE_DESC d = {};
        d.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D; d.Width = w; d.Height = h; d.DepthOrArraySize = 1; d.MipLevels = 1; d.SampleDesc.Count = 1;
        d.Format = i == 4 || i == 5 ? DXGI_FORMAT_R32G32B32A32_FLOAT : DXGI_FORMAT_R16G16B16A16_FLOAT;
        d.Flags = D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
        if (!Ok(g_dev->CreateCommittedResource(&hp, D3D12_HEAP_FLAG_NONE, &d, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, nullptr, IID_PPV_ARGS(&g_work[i])), "light texture")) return false;
        g_work[i]->SetName(L"Photic light");
    }
    g_workWidth = w; g_workHeight = h;
    return true;
}

// The rays of the glass may be finer than those of the light.
static ComPtr<ID3D12Resource> g_glassWork[2]; static uint32_t g_glassWidth, g_glassHeight;
static bool MakeGlassWork(Slot& s, uint32_t w, uint32_t h)
{
    if (g_glassWidth == w && g_glassHeight == h) return true;
    g_glassWidth = g_glassHeight = 0;
    for (auto& t : g_glassWork)
    {
        if (t) s.keep.push_back(t);
        t.Reset(); D3D12_HEAP_PROPERTIES hp = { D3D12_HEAP_TYPE_DEFAULT }; D3D12_RESOURCE_DESC d = {};
        d.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D; d.Width = w; d.Height = h; d.DepthOrArraySize = 1; d.MipLevels = 1; d.SampleDesc.Count = 1; d.Format = DXGI_FORMAT_R16G16B16A16_FLOAT; d.Flags = D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
        if (!Ok(g_dev->CreateCommittedResource(&hp, D3D12_HEAP_FLAG_NONE, &d, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, nullptr, IID_PPV_ARGS(&t)), "glass texture")) return false;
        t->SetName(L"Photic glass rays");
    }
    g_glassWidth = w; g_glassHeight = h; return true;
}

// ---- Fog and light in open water, see volume.hlsl ----
static const uint32_t kCube = 32;
static ComPtr<ID3D12Resource> g_water[3], g_gridLight[2], g_gridToward[2], g_lit[2], g_seen[2], g_stain[2]; // rest in the state for reading in shaders
static uint32_t g_fogSize[3], g_volumeTurn;
static bool g_fogNew;
static const uint32_t kSiltSize[3] = { 80, 80, 80 }; static ComPtr<ID3D12Resource> g_silt[2], g_siltPress, g_siltBed, g_siltTotal; static uint32_t g_siltTurn; static int32_t g_siltAt[4]; // where the box was at the last step; the fourth is 1 when it holds something
static std::shared_ptr<WaterLevel> g_newWater[3]; static std::shared_ptr<SedimentBox> g_newSediment; static ComPtr<ID3D12Resource> g_sediment, g_siltGround, g_siltFar, g_siltTint, g_siltRaised; static int32_t g_sedimentAt[4], g_farAt[4]; static uint32_t g_lampsNew, g_lampsOld;
static const State kRead = D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, kWrite = D3D12_RESOURCE_STATE_UNORDERED_ACCESS;

static ComPtr<ID3D12Resource> Texture3(uint32_t w, uint32_t h, uint32_t d, DXGI_FORMAT f, bool written)
{
    D3D12_HEAP_PROPERTIES hp = { D3D12_HEAP_TYPE_DEFAULT };
    D3D12_RESOURCE_DESC r = {};
    r.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE3D; r.Width = w; r.Height = h; r.DepthOrArraySize = (UINT16)d; r.MipLevels = 1; r.SampleDesc.Count = 1; r.Format = f;
    r.Flags = written ? D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS : D3D12_RESOURCE_FLAG_NONE;
    ComPtr<ID3D12Resource> t;
    if (Ok(g_dev->CreateCommittedResource(&hp, D3D12_HEAP_FLAG_NONE, &r, kRead, nullptr, IID_PPV_ARGS(&t)), "3D texture")) t->SetName(L"Photic volume");
    return t;
}
static bool MakeVolume(Slot& s, const VolumeParams& v)
{
    const DXGI_FORMAT four = DXGI_FORMAT_R16G16B16A16_FLOAT;
    if (!g_water[0])
    {
        for (auto& t : g_water) t = Texture3(kCube, kCube, kCube * 3, four, false);
        for (int i = 0; i < 2; i++) { g_gridLight[i] = Texture3(kCube, kCube, kCube * 3, four, true); g_gridToward[i] = Texture3(kCube, kCube, kCube * 3, four, true); }
    }
    if (!g_silt[0])
    {
        for (auto& t : g_silt) t = Texture3(kSiltSize[0], kSiltSize[1], kSiltSize[2], four, true);
        g_siltPress = Texture3(kSiltSize[0], kSiltSize[1], kSiltSize[2], DXGI_FORMAT_R32_FLOAT, true); g_siltBed = Texture3(kSiltSize[0], kSiltSize[1], kSiltSize[2], DXGI_FORMAT_R32_UINT, true); g_siltTotal = Texture3(2, 1, 1, DXGI_FORMAT_R32_UINT, true); g_siltFar = Texture3(128, 64, 128, DXGI_FORMAT_R16G16_FLOAT, true); g_sediment = Texture3(64, 16, 64, DXGI_FORMAT_R32_UINT, false);
        g_siltTint = Texture3(128, 64, 128, four, true); g_siltRaised = Texture3(32, 32, 32, DXGI_FORMAT_R32_UINT, true); g_siltGround = Texture3(16, 16, 16, DXGI_FORMAT_R8G8B8A8_UNORM, false); if (g_failed) return false;
        Barrier(s.list.Get(), g_siltRaised.Get(), kRead, kWrite);
        Barrier(s.list.Get(), g_siltTotal.Get(), kRead, kWrite); Barrier(s.list.Get(), g_siltPress.Get(), kRead, kWrite); Barrier(s.list.Get(), g_siltBed.Get(), kRead, kWrite); // these stay writable
    }
    if (memcmp(g_fogSize, v.grid, 12))
    {
        memcpy(g_fogSize, v.grid, 12); g_fogNew = true;
        for (int i = 0; i < 2; i++)
        {
            if (g_lit[i]) { s.keep.push_back(g_lit[i]); s.keep.push_back(g_seen[i]); s.keep.push_back(g_stain[i]); }
            g_lit[i] = Texture3(v.grid[0], v.grid[1], v.grid[2], four, true); g_seen[i] = Texture3(v.grid[0], v.grid[1], v.grid[2], four, true); g_stain[i] = Texture3(v.grid[0], v.grid[1], v.grid[2], four, true);
        }
    }
    return !g_failed;
}
static void UploadWater(Slot& s)
{
    for (uint32_t level = 0; level < 3; level++)
    {
        auto w = std::move(g_newWater[level]); g_newWater[level].reset();
        if (!w) continue;
        const uint32_t cells = kCube * kCube * kCube, bytes = cells * 8;
        uint32_t base = (s.used + 511) & ~511u;                     // textures want 512, and rows of 256, which 32 cells of 8 bytes happen to be
        if (base + bytes * 3 > kUploadSize) { Log("water does not fit the upload buffer"); g_newWater[level] = w; return; }
        s.used = base + bytes * 3;
        for (uint32_t t = 0; t < 3; t++)
        {
            auto* to = (uint16_t*)(s.mapped + base + t * bytes);
            for (uint32_t i = 0; i < cells; i++) DirectX::PackedVector::XMConvertFloatToHalfStream(to + i * 4, 2, w->cells.data() + (size_t)i * 12 + t * 4, 4, 4);
            Barrier(s.list.Get(), g_water[t].Get(), kRead, D3D12_RESOURCE_STATE_COPY_DEST);
            D3D12_TEXTURE_COPY_LOCATION a = {}, b = {};
            a.pResource = g_water[t].Get(); a.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
            b.pResource = s.upload.Get(); b.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
            b.PlacedFootprint.Offset = base + t * bytes; b.PlacedFootprint.Footprint = { DXGI_FORMAT_R16G16B16A16_FLOAT, kCube, kCube, kCube, kCube * 8 };
            s.list->CopyTextureRegion(&a, 0, 0, level * kCube, &b, nullptr);
            Barrier(s.list.Get(), g_water[t].Get(), D3D12_RESOURCE_STATE_COPY_DEST, kRead);
        }
    }
}
static void UploadSediment(Slot& s)
{
    auto w = std::move(g_newSediment); g_newSediment.reset(); if (!w) return; const uint32_t bytes = 64 * 64 * 64, colors = 256 * 16 * 16, base = (s.used + 511) & ~511u;
    if (base + bytes + colors > kUploadSize) { g_newSediment = w; return; } // next frame, then
    s.used = base + bytes + colors; memcpy(s.mapped + base, w->cells.data(), bytes); for (uint32_t i = 0; i < 256; i++) memcpy(s.mapped + base + bytes + i * 256, w->cells.data() + bytes + i * 64, 64); memcpy(g_sedimentAt, w->at, 16); // a row of a texture takes 256 bytes at least
    auto copy = [&](ID3D12Resource* to, uint64_t from, DXGI_FORMAT format, uint32_t x, uint32_t y, uint32_t z)
    {
        Barrier(s.list.Get(), to, kRead, D3D12_RESOURCE_STATE_COPY_DEST); D3D12_TEXTURE_COPY_LOCATION a = {}, b = {}; a.pResource = to; a.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        b.pResource = s.upload.Get(); b.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT; b.PlacedFootprint.Offset = from; b.PlacedFootprint.Footprint = { format, x, y, z, 256 };
        s.list->CopyTextureRegion(&a, 0, 0, 0, &b, nullptr); Barrier(s.list.Get(), to, D3D12_RESOURCE_STATE_COPY_DEST, kRead);
    };
    copy(g_sediment.Get(), base, DXGI_FORMAT_R32_UINT, 64, 16, 64); copy(g_siltGround.Get(), base + bytes, DXGI_FORMAT_R8G8B8A8_UNORM, 16, 16, 16);
}
// Everything the traced light uses is still bound. cpu and gpu point at the free places behind its descriptors.
// Measures shapes that have not been looked at yet. The answer is there a few frames later.
static void FindGlow(Slot& s, const FrameParams& p)
{
    struct Job { Glowing* g; uint32_t split, at, count; };
    std::vector<Job> jobs; uint32_t bytes = 0;
    for (auto& g : g_glowing)
    {
        if (g.set->state != 0) continue;
        { int kind = g_scene.materials[g.material].ground; if ((kind & 3) && !(kind & 4) && ++g.set->waited < 30) continue; } // The layers over it may come some frames later, and they decide what of it is seen
        uint32_t split = g_scene.materials[g.material].ground & 3 ? (g.triangles < 500 ? 2 : 1) : g.triangles < 200 ? 4 : g.triangles < 3000 ? 2 : 1, count = g.triangles * split * split;
        if (count > 200000) { Log("too many triangles to look for glow: %u", g.triangles); g.set->state = 2; continue; }
        if (!jobs.empty() && bytes + count * kPieceSize > (4u << 20)) break;
        g.set->state = 1; jobs.push_back({ &g, split, bytes, count }); bytes += (count * kPieceSize + 255) & ~255u;
    }
    if (jobs.empty()) return;
    // The ground's textures depend on the frame's settings, and those are only bound after this. Without them the card reads from nowhere and resets itself.
    uint64_t frameAt; if (!Upload(s, &p, offsetof(FrameParams, lamps), frameAt)) { for (auto& j : jobs) j.g->set->state = 0; return; }
    s.list->SetComputeRootConstantBufferView(0, s.upload->GetGPUVirtualAddress() + frameAt);
    auto out = Buffer(bytes, D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATE_COMMON, true);
    s.pieces = Buffer(bytes, D3D12_HEAP_TYPE_READBACK, D3D12_RESOURCE_STATE_COPY_DEST);
    if (!out || !s.pieces) { for (auto& j : jobs) j.g->set->state = 2; s.pieces.Reset(); return; }
    s.keep.push_back(out);
    auto* l = s.list.Get();
    l->SetPipelineState(g_psoFindGlow.Get());
    for (auto& j : jobs)
    {
        uint32_t c[8] = { j.g->geometry, j.g->material, j.split, j.g->triangles };
        const float (*t)[4] = g_tlasDescs[j.g->entry].Transform; const float place[4] = { t[0][3], t[1][3], t[2][3], t[0][0] }; memcpy(c + 4, place, 16); // the ground's texture depends on where it lies
        l->SetComputeRoot32BitConstants(7, 8, c, 0);
        l->SetComputeRootUnorderedAccessView(15, out->GetGPUVirtualAddress() + j.at);
        l->Dispatch((j.count + 63) / 64, 1, 1);
        s.measured.push_back({ j.g->set, j.at, j.count });
    }
    Barrier(l, out.Get(), D3D12_RESOURCE_STATE_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_COPY_SOURCE);
    l->CopyBufferRegion(s.pieces.Get(), 0, out.Get(), 0, bytes);
}
// Everything that glows near the camera, for this frame.
// counted: for every object, how much of its glow ended up in the list, 0 to 1. Rays that hit it by chance must not count that part again.
static uint32_t PlaceSpots(const FrameParams& p, const std::vector<Spot>& placed, std::vector<SpotGpu>& out, std::vector<PointGpu>& points, std::vector<float>& counted)
{
    struct Source { const Spot* spot; const float (*t)[4]; float scale, light[3]; bool flat; int64_t entry; };
    static std::vector<std::pair<float, float>> share; share.assign(g_tlasDescs.size(), { 0.0f, 0.0f }); // per object: light in the list, light in all
    static std::vector<Source> source; source.clear();
    const float faintest = 0.0005f, farthest = 60, view = 250;
    out.clear(); std::vector<float> weight; std::map<uint32_t, std::pair<float, float>> by;
    for (auto& g : g_glowing)
    {
        if (g.set->state != 2 || g.set->fine.empty() || g.power <= 0) continue;
        auto& m = g_scene.materials[g.material]; const float (*t)[4] = g_tlasDescs[g.entry].Transform;
        float det = t[0][0] * (t[1][1] * t[2][2] - t[1][2] * t[2][1]) - t[0][1] * (t[1][0] * t[2][2] - t[1][2] * t[2][0]) + t[0][2] * (t[1][0] * t[2][1] - t[1][1] * t[2][0]);
        float scale = cbrtf(fabsf(det)); if (!(scale > 1e-6f)) continue;
        float far2 = 0; for (int k = 0; k < 3; k++) far2 += (t[k][3] - p.eye[k]) * (t[k][3] - p.eye[k]);
        float dist = sqrtf(far2), reach = g.set->reach * scale * 1.8f;
        if (dist > view + reach) continue;
        // Outside, many things glow differently at night; as in scene.hlsli. Leaves and the like shine to both sides.
        float power = g.power * m.strength * (g.indoors ? 1 : 1 + (m.glow[3] - 1) * p.down[3]) * scale * scale * (m.cutoff > 0 ? 2 : 1);
        bool one = reach < dist * 0.04f;
        const Spot* from = one ? &g.set->whole : g.set->fine.data();
        for (size_t i = 0, n = one ? 1 : g.set->fine.size(); i < n; i++)
        {
            SpotGpu o; float d2 = 0, len = 0, was = 0, most = 0;
            Source from1 = { from + i, t, scale, {}, m.cutoff <= 0, (int64_t)g.entry };
            for (int k = 0; k < 3; k++)
            {
                from1.light[k] = m.glow[k] * power;
                o.at[k] = t[k][0] * from[i].at[0] + t[k][1] * from[i].at[1] + t[k][2] * from[i].at[2] + t[k][3]; d2 += (o.at[k] - p.eye[k]) * (o.at[k] - p.eye[k]);
                o.normal[k] = t[k][0] * from[i].normal[0] + t[k][1] * from[i].normal[1] + t[k][2] * from[i].normal[2]; len += o.normal[k] * o.normal[k]; was += from[i].normal[k] * from[i].normal[k];
                o.light[k] = from[i].light[k] * m.glow[k] * power; most = (std::max)(most, o.light[k]);
            }
            // No surface may be brighter than a single ray may add in gi.hlsl, or the fog would show a tiny fish as a ball of light.
            float surface = most / (std::max)(1e-9f, from[i].area * scale * scale * (m.cutoff > 0 ? 2 : 1)) * p.glowBoost;
            if (surface > p.brightest) { float k = p.brightest / surface; most *= k; for (float& x : o.light) x *= k; for (float& x : from1.light) x *= k; }
            len = m.cutoff > 0 || len <= 0 ? 0 : sqrtf(was / len); for (float& x : o.normal) x *= len;
            o.size = from[i].size * scale; o.indoors = (g.indoors ? 1 : 0) | (uint32_t)((std::max)(m.nearby, 0.0f) * 16) << 1;
            o.range = (std::min)(farthest, sqrtf(most * p.glowBoost / (12.566f * faintest)));
            share[g.entry].second += most;
            if (!(o.range > 0.3f) || sqrtf(d2) - o.range > view) continue;
            auto& b = by[g.material]; b.first += most; b.second = (std::max)(b.second, surface);
            out.push_back(o); weight.push_back(most / (std::max)(d2, 4.0f)); source.push_back(from1);
        }
    }
    static const float still[3][4] = { { 1, 0, 0, 0 }, { 0, 1, 0, 0 }, { 0, 0, 1, 0 } };
    for (auto& f : placed)
    {
        SpotGpu o = {}; float d2 = 0, most = 0; Source from1 = { &f, still, 1, { 1, 1, 1 }, false, -1 };
        for (int k = 0; k < 3; k++) { o.at[k] = f.at[k]; o.light[k] = f.light[k]; d2 += (f.at[k] - p.eye[k]) * (f.at[k] - p.eye[k]); most = (std::max)(most, o.light[k]); }
        float surface = most / (std::max)(1e-9f, f.area) * p.glowBoost;
        if (surface > p.brightest) { float k = p.brightest / surface; most *= k; for (float& x : o.light) x *= k; for (float& x : from1.light) x *= k; }
        o.size = f.size; o.range = (std::min)(farthest, sqrtf(most * p.glowBoost / (12.566f * faintest)));
        if (!(o.range > 0.3f) || sqrtf(d2) - o.range > view) continue;
        out.push_back(o); weight.push_back(most / (std::max)(d2, 4.0f)); source.push_back(from1);
    }
    for (int k = 0; k < 12; k++)
    {
        auto top = std::max_element(by.begin(), by.end(), [](auto& a, auto& b) { return a.second.first < b.second.first; });
        g_stats.strongMaterial[k] = top == by.end() ? ~0u : top->first; g_stats.strongLight[k] = top == by.end() ? 0 : top->second.first; g_stats.strongGlow[k] = top == by.end() ? 0 : top->second.second;
        if (top != by.end()) by.erase(top);
    }
    if (out.size() > kSpots)
    {
        // Too many: the least important go. Those that only just make it are faded, so that nothing pops when the order changes.
        auto sorted = weight; std::nth_element(sorted.begin(), sorted.begin() + kSpots, sorted.end(), std::greater<float>());
        float least = sorted[kSpots]; size_t n = 0;
        for (size_t i = 0; i < out.size(); i++)
        {
            if (weight[i] <= least) continue;
            float k = (std::min)(1.0f, (weight[i] / least - 1) * 2); auto o = out[i]; auto s = source[i]; for (float& x : o.light) x *= k; for (float& x : s.light) x *= k;
            source[n] = s; out[n++] = o;
        }
        out.resize(n);
    }
    for (size_t i = 0; i < out.size(); i++) if (source[i].entry >= 0) share[(size_t)source[i].entry].first += (std::max)(out[i].light[0], (std::max)(out[i].light[1], out[i].light[2]));
    counted.resize(share.size()); for (size_t i = 0; i < share.size(); i++) counted[i] = share[i].second > 0 ? (std::min)(1.0f, share[i].first / share[i].second) : 0;
    points.resize(out.size() * kPoints);
    for (size_t i = 0; i < out.size(); i++)
    {
        auto& s = source[i]; auto t = s.t;
        for (uint32_t n = 0; n < kPoints; n++)
        {
            const Point& a = s.spot->points[n]; PointGpu& o = points[i * kPoints + n]; float way[3], len = 0;
            for (int k = 0; k < 3; k++)
            {
                o.at[k] = t[k][0] * a.at[0] + t[k][1] * a.at[1] + t[k][2] * a.at[2] + t[k][3]; o.light[k] = a.light[k] * s.light[k];
                way[k] = t[k][0] * a.normal[0] + t[k][1] * a.normal[1] + t[k][2] * a.normal[2]; len += way[k] * way[k];
            }
            o.size = out[i].size * 0.35f; len = s.flat && len > 0 ? 511 / sqrtf(len) : 0; o.normal = 0;
            for (int k = 0; k < 3; k++) o.normal |= (uint32_t)(int32_t)lroundf(way[k] * len + 512) << (10 * k); // 512 in all three: shines to all sides
        }
    }
    return g_stats.spots = (uint32_t)out.size();
}

// Times one of the plugin's own parts. A part that did not run is filled in at the end.
struct Timed
{
    Slot& s; uint32_t part;
    Timed(Slot& s, uint32_t part) : s(s), part(part) { s.list->EndQuery(g_queries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, s.index * kTimers + 5 + 2 * part); s.parts |= 1u << part; }
    ~Timed() { s.list->EndQuery(g_queries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, s.index * kTimers + 6 + 2 * part); }
};
#include "air.h"
static bool TraceVolume(Slot& s, VolumeParams v, D3D12_CPU_DESCRIPTOR_HANDLE cpu, D3D12_GPU_DESCRIPTOR_HANDLE gpu)
{
    if (!v.sumLight || !v.sumThrough || !v.fitLoss || !v.fitGlow || !v.lightHere || !v.pointsOut || !MakeVolume(s, v)) return false;
    // Silt: with the time standing still the last step is shown again, where it was.
    bool flows = v.silt[3] != 0 && v.siltStep[0] > 0, rests = (v.silt[3] & 2) != 0; memcpy(v.siltWas, g_siltAt, 16);
    if (flows) { if (!rests) g_siltTurn++; memcpy(g_siltAt, v.silt, 16); } else if (v.silt[3] == 0) g_siltAt[3] = 0; else memcpy(v.silt, g_siltAt, 16);
    auto *silt = g_silt[g_siltTurn & 1].Get(), *siltOld = g_silt[1 - (g_siltTurn & 1)].Get();
    auto* l = s.list.Get();
    l->EndQuery(g_queries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, s.index * kTimers + 3);
    s.fogged = true;
    if (g_fogNew) { v.depth[3] = 0; g_fogNew = false; }
    UploadWater(s); UploadSediment(s); memcpy(v.sediment, g_sedimentAt, 16); v.siltLook[1] = (float)g_lampsNew; v.siltLook[2] = (float)g_lampsOld;
    // The coarse silt goes along in steps of its own cells.
    memcpy(v.siltFarWas, g_farAt, 16); if (flows && !rests) { for (int i = 0; i < 3; i++) { int32_t mid = v.silt[i] + 40; g_farAt[i] = (mid >= 0 ? mid / 5 : -((4 - mid) / 5)) - (i == 1 ? 32 : 64); } g_farAt[3] = 1; } else if (v.silt[3] == 0) g_farAt[3] = 0; memcpy(v.siltFar, g_farAt, 16);
    uint32_t now = ++g_volumeTurn & 1, then = 1 - now;
    auto* sumLight = (ID3D12Resource*)v.sumLight; auto* sumThrough = (ID3D12Resource*)v.sumThrough;
    ID3D12Resource* in[kVolumeIn] = { g_water[0].Get(), g_water[1].Get(), g_water[2].Get(), g_gridLight[then].Get(), g_gridToward[then].Get(), g_gridLight[now].Get(), g_gridToward[now].Get(), g_lit[then].Get(), g_seen[then].Get(), sumLight, sumThrough, g_stain[then].Get(), siltOld, silt, g_siltFar.Get(), g_sediment.Get(), g_siltTint.Get(), g_siltGround.Get() };
    ID3D12Resource* out[kVolumeOut] = { g_gridLight[now].Get(), g_gridToward[now].Get(), g_lit[now].Get(), g_seen[now].Get(), sumLight, sumThrough, (ID3D12Resource*)v.fitLoss, (ID3D12Resource*)v.fitGlow, (ID3D12Resource*)v.lightHere, g_stain[now].Get(), silt, g_siltPress.Get(), g_siltBed.Get(), (ID3D12Resource*)v.pointsOut, g_siltTotal.Get(), g_siltFar.Get(), g_siltTint.Get(), g_siltRaised.Get() };
    for (auto* t : in)
    {
        D3D12_SHADER_RESOURCE_VIEW_DESC d = {}; d.Format = Typed(t->GetDesc().Format); d.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE3D; d.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING; d.Texture3D.MipLevels = 1;
        g_dev->CreateShaderResourceView(t, &d, cpu); cpu.ptr += g_descSize;
    }
    for (auto* t : out)
    {
        auto r = t->GetDesc(); D3D12_UNORDERED_ACCESS_VIEW_DESC d = {}; d.Format = Typed(r.Format);
        if (r.Dimension == D3D12_RESOURCE_DIMENSION_TEXTURE3D) { d.ViewDimension = D3D12_UAV_DIMENSION_TEXTURE3D; d.Texture3D.WSize = r.DepthOrArraySize; }
        else d.ViewDimension = D3D12_UAV_DIMENSION_TEXTURE2D;
        g_dev->CreateUnorderedAccessView(t, nullptr, &d, cpu); cpu.ptr += g_descSize;
    }
    uint64_t at;
    if (!Upload(s, &v, offsetof(VolumeParams, sumLight), at)) return false;
    l->SetComputeRootConstantBufferView(12, s.upload->GetGPUVirtualAddress() + at);
    l->SetComputeRootDescriptorTable(13, gpu);

    for (int i : { 0, 1, 2, 3, 9 }) Barrier(l, out[i], kRead, kWrite);
    l->SetPipelineState(g_psoLightGrid.Get());
    { budget::Scope b(l, budget::Grid); l->Dispatch(kCube / 4, kCube / 4, kCube * 3 / 4); }
    Barrier(l, out[0], kWrite, kRead); Barrier(l, out[1], kWrite, kRead);
    UavBarrier(l);

    if (flows)
    {
        const uint32_t x = kSiltSize[0] / 4, y = kSiltSize[1] / 4, z = kSiltSize[2] / 4; Barrier(l, silt, kRead, kWrite);
        budget::Scope b(l, budget::SiltMoves); l->SetPipelineState(g_psoSiltBed.Get()); l->Dispatch(x, y, z); UavBarrier(l);
        if (!rests) {
        l->SetPipelineState(g_psoSiltMove.Get()); l->Dispatch(x, y, z); UavBarrier(l);
        l->SetPipelineState(g_psoSiltPress.Get()); for (uint32_t i = 0; i < 16; i++) { uint32_t c[4] = { i & 1 }; l->SetComputeRoot32BitConstants(7, 4, c, 0); l->Dispatch(x, y, z); UavBarrier(l); }
        l->SetPipelineState(g_psoSiltDone.Get()); l->Dispatch(x, y, z); UavBarrier(l);
        for (auto* t : { g_siltFar.Get(), g_siltTint.Get() }) Barrier(l, t, kRead, kWrite); l->SetPipelineState(g_psoSiltKeep.Get()); l->Dispatch(32, 16, 32); for (auto* t : { g_siltFar.Get(), g_siltTint.Get() }) Barrier(l, t, kWrite, kRead); UavBarrier(l);
        }
        Barrier(l, silt, kWrite, kRead);
    }
    { budget::Scope b(l, budget::Points); l->SetPipelineState(g_psoLightPoints.Get()); l->Dispatch(8, 1, 1); UavBarrier(l); }
    l->SetPipelineState(g_psoLightFog.Get());
    { budget::Scope b(l, budget::Fog); l->Dispatch((v.grid[0] + 7) / 8, (v.grid[1] + 7) / 8, (v.grid[2] + 3) / 4); }
    UavBarrier(l);
    budget::Scope sum(l, budget::FogSum);
    l->SetPipelineState(g_psoAddUp.Get());
    l->Dispatch((v.grid[0] + 7) / 8, (v.grid[1] + 7) / 8, 1);
    Barrier(l, out[2], kWrite, kRead); Barrier(l, out[3], kWrite, kRead); Barrier(l, out[9], kWrite, kRead);
    // Unity thinks of these two as being written to, so they go back to that.
    Barrier(l, sumLight, kWrite, kRead); Barrier(l, sumThrough, kWrite, kRead);
    l->SetPipelineState(g_psoFit.Get());
    uint32_t n = (uint32_t)v.fit[0];
    l->Dispatch((n + 7) / 8, (n * n + 7) / 8, 1);
    Barrier(l, sumLight, kRead, kWrite); Barrier(l, sumThrough, kRead, kWrite);
    UavBarrier(l);
    l->EndQuery(g_queries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, s.index * kTimers + 4);
    return true;
}

static void TraceRays(Slot& s, FrameParams p, const std::vector<Lamp>& lamps, const VolumeParams* volume, const std::vector<Spot>& placed)
{
    const bool rays = g_rays && !((uint32_t)p.sunColor[3] & 4194304); if (!UseShaders(rays)) return; g_cubes = !rays; if (rays && g_tlasOld) { g_moved = true; return; } // the switch: mode Voxel. Back from it, one picture passes without new light
    if (!rays) { if (p.trace > 2) p.trace = 2; p.glassPlace = nullptr; }
    bool light = p.trace >= 2 && p.surface, slow = p.trace == 3;
    const bool cubes = !rays && voxels::Prepare(s, g_placesOld); if (cubes) g_placesOld = false;
    const D3D12_GPU_VIRTUAL_ADDRESS scene = (rays ? g_tlas : cubes ? voxels::g_places.res : g_noScene)->GetGPUVirtualAddress();
    if (p.trace >= 2 && !p.surface) return;
    if (light && (g_workWidth != p.width || g_workHeight != p.height)) p.prevEye[3] = 0, p.bounces = 0; // nothing to build on yet
    if (light && !MakeWork(s, p.width, p.height)) return;
    auto* out = (ID3D12Resource*)p.output; ID3D12Resource* maps[2] = { (ID3D12Resource*)p.albedoMaps, (ID3D12Resource*)p.glowMaps };
    auto cpu = g_heap->GetCPUDescriptorHandleForHeapStart(); cpu.ptr += (SIZE_T)s.index * kDescriptors * g_descSize;
    auto gpu = g_heap->GetGPUDescriptorHandleForHeapStart(); gpu.ptr += (UINT64)s.index * kDescriptors * g_descSize;
    for (auto* m : maps)
    {
        auto d = m->GetDesc();
        D3D12_SHADER_RESOURCE_VIEW_DESC v = {}; v.Format = Typed(d.Format); v.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2DARRAY; v.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;
        v.Texture2DArray.MipLevels = d.MipLevels; v.Texture2DArray.ArraySize = d.DepthOrArraySize;
        g_dev->CreateShaderResourceView(m, &v, cpu); cpu.ptr += g_descSize;
    }
    {
        auto* m = (ID3D12Resource*)p.surface;
        D3D12_SHADER_RESOURCE_VIEW_DESC v = {}; v.Format = DXGI_FORMAT_R32G32B32A32_FLOAT; v.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2D; v.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;
        v.Texture2D.MipLevels = 1;
        g_dev->CreateShaderResourceView(m, &v, cpu); cpu.ptr += g_descSize;
    }
    D3D12_UNORDERED_ACCESS_VIEW_DESC u = {}; u.Format = Typed(out->GetDesc().Format); u.ViewDimension = D3D12_UAV_DIMENSION_TEXTURE2D;
    g_dev->CreateUnorderedAccessView(out, nullptr, &u, cpu); cpu.ptr += g_descSize;
    for (uint32_t i = 0; i < kWork; i++, cpu.ptr += g_descSize)
    {
        D3D12_UNORDERED_ACCESS_VIEW_DESC w = {}; w.ViewDimension = D3D12_UAV_DIMENSION_TEXTURE2D; w.Format = g_work[i] ? g_work[i]->GetDesc().Format : DXGI_FORMAT_R16G16B16A16_FLOAT;
        g_dev->CreateUnorderedAccessView(g_work[i].Get(), nullptr, &w, cpu);
    }
    {
        auto* m = (ID3D12Resource*)p.shine;
        D3D12_UNORDERED_ACCESS_VIEW_DESC w = {}; w.ViewDimension = D3D12_UAV_DIMENSION_TEXTURE2D; w.Format = m ? Typed(m->GetDesc().Format) : DXGI_FORMAT_R16G16B16A16_FLOAT;
        g_dev->CreateUnorderedAccessView(m, nullptr, &w, cpu); cpu.ptr += g_descSize;
    }
    for (uint32_t i = 0; i < kMaxPages; i++, cpu.ptr += g_descSize)
    {
        D3D12_SHADER_RESOURCE_VIEW_DESC v = {}; v.Format = DXGI_FORMAT_R32_TYPELESS; v.ViewDimension = D3D12_SRV_DIMENSION_BUFFER; v.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;
        v.Buffer.NumElements = kPageSize / 4; v.Buffer.Flags = D3D12_BUFFER_SRV_FLAG_RAW;
        g_dev->CreateShaderResourceView(i < g_data.pages.size() ? g_data.pages[i].res.Get() : nullptr, &v, cpu);
    }
    for (void* sky : { p.skyCube, p.skyCube2 })
    {
        auto* m = (ID3D12Resource*)sky;
        D3D12_SHADER_RESOURCE_VIEW_DESC v = {}; v.Format = m ? Typed(m->GetDesc().Format) : DXGI_FORMAT_R16G16B16A16_FLOAT; v.ViewDimension = D3D12_SRV_DIMENSION_TEXTURECUBE;
        v.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING; v.TextureCube.MipLevels = m ? m->GetDesc().MipLevels : 1;
        g_dev->CreateShaderResourceView(m, &v, cpu); cpu.ptr += g_descSize;
    }
    for (void* sea : { p.seaPlace, p.seaOld })
    {
        auto* m = (ID3D12Resource*)sea; D3D12_SHADER_RESOURCE_VIEW_DESC v = {}; v.Format = m ? Typed(m->GetDesc().Format) : DXGI_FORMAT_R16G16B16A16_FLOAT; v.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2D;
        v.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING; v.Texture2D.MipLevels = 1; g_dev->CreateShaderResourceView(m, &v, cpu); cpu.ptr += g_descSize;
    }
    {
        auto* m = (ID3D12Resource*)p.ripples; D3D12_SHADER_RESOURCE_VIEW_DESC v = {}; v.Format = m ? Typed(m->GetDesc().Format) : DXGI_FORMAT_R16_FLOAT; v.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2DARRAY;
        v.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING; v.Texture2DArray.MipLevels = m ? m->GetDesc().MipLevels : 1; v.Texture2DArray.ArraySize = m ? m->GetDesc().DepthOrArraySize : 1;
        g_dev->CreateShaderResourceView(m, &v, cpu); cpu.ptr += g_descSize; if (!m) p.ripple[2] = p.ripple[3] = 0;
    }
    {
        auto* m = (ID3D12Resource*)p.seaOut; D3D12_UNORDERED_ACCESS_VIEW_DESC w = {}; w.ViewDimension = D3D12_UAV_DIMENSION_TEXTURE2D; w.Format = m ? Typed(m->GetDesc().Format) : DXGI_FORMAT_R16G16B16A16_FLOAT;
        g_dev->CreateUnorderedAccessView(m, nullptr, &w, cpu); cpu.ptr += g_descSize;
    }
    for (void* glass : { p.glassPlace, p.glassOld })
    {
        auto* m = (ID3D12Resource*)glass; D3D12_SHADER_RESOURCE_VIEW_DESC v = {}; v.Format = m ? Typed(m->GetDesc().Format) : DXGI_FORMAT_R16G16B16A16_FLOAT; v.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2D;
        v.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING; v.Texture2D.MipLevels = 1; g_dev->CreateShaderResourceView(m, &v, cpu); cpu.ptr += g_descSize;
    }
    {
        auto* m = (ID3D12Resource*)p.glassOut; D3D12_UNORDERED_ACCESS_VIEW_DESC w = {}; w.ViewDimension = D3D12_UAV_DIMENSION_TEXTURE2D; w.Format = m ? Typed(m->GetDesc().Format) : DXGI_FORMAT_R16G16B16A16_FLOAT;
        g_dev->CreateUnorderedAccessView(m, nullptr, &w, cpu); cpu.ptr += g_descSize;
    }
    {
        auto* m = (ID3D12Resource*)p.skyMap; D3D12_SHADER_RESOURCE_VIEW_DESC v = {}; v.Format = m ? Typed(m->GetDesc().Format) : DXGI_FORMAT_R16G16B16A16_FLOAT; v.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2D;
        v.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING; v.Texture2D.MipLevels = m ? m->GetDesc().MipLevels : 1; g_dev->CreateShaderResourceView(m, &v, cpu); cpu.ptr += g_descSize; if (!m) p.air[0] = 0;
    }
    for (void* sharp : p.sharp)
    {
        auto* m = (ID3D12Resource*)sharp; D3D12_SHADER_RESOURCE_VIEW_DESC v = {}; v.Format = m ? Typed(m->GetDesc().Format) : DXGI_FORMAT_R8G8B8A8_UNORM; v.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2DARRAY;
        v.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING; v.Texture2DArray.MipLevels = m ? m->GetDesc().MipLevels : 1; v.Texture2DArray.ArraySize = m ? m->GetDesc().DepthOrArraySize : 1;
        g_dev->CreateShaderResourceView(m, &v, cpu); cpu.ptr += g_descSize;
    }
    uint32_t glassW = 0, glassH = 0; if (light && p.glassPlace) { auto d = ((ID3D12Resource*)p.glassPlace)->GetDesc(); glassW = (uint32_t)d.Width; glassH = d.Height; if (!MakeGlassWork(s, glassW, glassH)) return; }
    for (auto& t : g_glassWork)
    {
        D3D12_UNORDERED_ACCESS_VIEW_DESC w = {}; w.ViewDimension = D3D12_UAV_DIMENSION_TEXTURE2D; w.Format = DXGI_FORMAT_R16G16B16A16_FLOAT; g_dev->CreateUnorderedAccessView(t.Get(), nullptr, &w, cpu); cpu.ptr += g_descSize;
    }
    uint64_t at;
    auto* l = s.list.Get();
    ID3D12DescriptorHeap* heaps[] = { g_heap.Get() };
    l->SetDescriptorHeaps(1, heaps);
    l->SetComputeRootSignature(g_root.Get());
    l->SetComputeRootShaderResourceView(1, scene);
    l->SetComputeRootShaderResourceView(2, g_tInstances.res->GetGPUVirtualAddress());
    l->SetComputeRootShaderResourceView(3, g_tGeometries.res->GetGPUVirtualAddress());
    l->SetComputeRootShaderResourceView(4, g_tMaterialOf.res->GetGPUVirtualAddress());
    l->SetComputeRootShaderResourceView(5, g_tMaterials.res->GetGPUVirtualAddress());
    l->SetComputeRootDescriptorTable(6, gpu); l->SetComputeRootShaderResourceView(18, (cubes ? voxels::g_store : g_noScene)->GetGPUVirtualAddress()); if (cubes) { budget::Scope b(l, budget::Scene); voxels::Build(l, p.eye); }
    uint64_t lampsAt = 0; Lamp none = {};
    // Behind them those that moved or changed, as they are and as they were: the fog forgets old light where these shine (LightFog).
    static std::vector<Lamp> before; auto list = lamps; auto in = [](const std::vector<Lamp>& all, const Lamp& a) { for (auto& b : all) if (!memcmp(&a, &b, sizeof(Lamp))) return true; return false; };
    for (auto& a : lamps) if (!in(before, a)) list.push_back(a); g_lampsNew = (uint32_t)(list.size() - lamps.size()); for (auto& a : before) if (!in(lamps, a)) list.push_back(a); g_lampsOld = (uint32_t)(list.size() - lamps.size()) - g_lampsNew; before = lamps;
    if (!Upload(s, list.empty() ? &none : list.data(), (std::max)((size_t)1, list.size()) * sizeof(Lamp), lampsAt)) return;
    l->SetComputeRootShaderResourceView(8, s.upload->GetGPUVirtualAddress() + lampsAt);
    for (int i = 0; i < 3; i++) l->SetComputeRootUnorderedAccessView(9 + i, g_cache[i]->GetGPUVirtualAddress());
    uint32_t gx = (p.width + 7) / 8, gy = (p.height + 7) / 8;
    // Glowing things as points of light, for surfaces and for the water.
    p.sky[2] = 0;
    if (light)
    {
        if (p.check == 0 && !(g_leaveOut & 64)) { budget::Scope b(l, budget::Glow); FindGlow(s, p); }
        static std::vector<SpotGpu> spots; static std::vector<PointGpu> points; static std::vector<float> counted; SpotGpu dark = {}; PointGpu none2[kPoints] = {}; float zero = 0; uint64_t spotsAt = 0, pointsAt = 0, countedAt = 0;
        if (p.check == 0) p.sky[2] = (float)PlaceSpots(p, placed, spots, points, counted); else { spots.clear(); points.clear(); counted.clear(); }
        if (!Upload(s, spots.empty() ? &dark : spots.data(), (std::max)((size_t)1, spots.size()) * sizeof(SpotGpu), spotsAt)) return;
        if (!Upload(s, points.empty() ? none2 : points.data(), (std::max)((size_t)kPoints, points.size()) * sizeof(PointGpu), pointsAt)) return;
        if (!Upload(s, counted.empty() ? &zero : counted.data(), (std::max)((size_t)1, counted.size()) * sizeof(float), countedAt)) return;
        l->SetComputeRootShaderResourceView(14, s.upload->GetGPUVirtualAddress() + spotsAt);
        l->SetComputeRootShaderResourceView(16, s.upload->GetGPUVirtualAddress() + pointsAt);
        l->SetComputeRootShaderResourceView(17, s.upload->GetGPUVirtualAddress() + countedAt);
    }
    const float glowSpots = p.sky[2]; if ((uint32_t)p.sunColor[3] & 8) p.sky[2] = 0; // for tests: surfaces find glowing things by chance only
    if (!Upload(s, &p, offsetof(FrameParams, lamps), at)) return;
    l->SetComputeRootConstantBufferView(0, s.upload->GetGPUVirtualAddress() + at);
    l->SetPipelineState(slow ? g_psoReference.Get() : light && p.check > 0 ? g_psoCompare.Get() : p.trace == 4 ? g_psoPaths.Get() : light ? g_psoGather.Get() : g_pso.Get());
    if (!(g_leaveOut & 1)) { Timed t(s, 0); budget::Scope b(l, budget::Rays); l->Dispatch(gx, gy, 1); UavBarrier(l); }
    auto behind = gpu; behind.ptr += (UINT64)(kDescriptors - kVolumeIn - kVolumeOut) * g_descSize;
    bool sea = light && p.seaPlace && p.seaOut && p.seaOld && p.check == 0 && !(g_leaveOut & 4);
    if (light && volume && p.check == 0 && !(g_leaveOut & 2))
    {
        VolumeParams v = *volume; v.fit[2] = glowSpots;
        TraceVolume(s, v, cpu, behind);
    }
    if (sea)
    {
        Timed t(s, 2); { budget::Scope b(l, budget::SeaRays); l->SetPipelineState(g_psoSeaRays.Get()); l->Dispatch(gx, gy, 1); UavBarrier(l); }
        budget::Scope b(l, budget::SeaCalm); l->SetPipelineState(g_psoSeaCalm.Get()); l->Dispatch(gx, gy, 1); UavBarrier(l);
    }
    if (light && !slow && p.check == 0 && !(g_leaveOut & 8))
    {
        Timed t(s, 1); l->SetPipelineState(g_psoSettle.Get());
        { budget::Scope b(l, budget::Settle); l->Dispatch(kCells / 64, 1, 1); }
        { budget::Scope b(l, budget::Blend); l->SetPipelineState(g_psoTemporal.Get());
        l->Dispatch(gx, gy, 1);
        UavBarrier(l); }
        budget::Scope b(l, budget::Smooth);
        l->SetPipelineState(g_psoSmooth.Get());
        const uint32_t passes = (std::max)(1u, (std::min)(7u, p.triangleBudget)); // no triangles are built while tracing, so this carries the setting
        for (uint32_t i = 0; i < passes; i++)
        {
            uint32_t c[4] = { 1u << i, 7 - (i & 1), 6 + (i & 1), i + 1 == passes };
            l->SetComputeRoot32BitConstants(7, 4, c, 0);
            l->Dispatch(gx, gy, 1);
            UavBarrier(l);
        }
    }
    // Last, because what is seen through glass takes its light from the finished picture.
    if (light && p.glassPlace && p.glassOut && p.glassOld && p.check == 0 && !(g_leaveOut & 16))
    {
        const uint32_t x = (glassW + 7) / 8, y = (glassH + 7) / 8, c[4] = { glassW, glassH, glassW > p.width * 3 / 2, 0 };
        Timed t(s, 3); l->SetComputeRoot32BitConstants(7, 4, c, 0); { budget::Scope b(l, budget::GlassRays); l->SetPipelineState(g_psoGlassRays.Get()); l->Dispatch((glassW + 15) / 16, (glassH + 15) / 16, 1); UavBarrier(l); }
        budget::Scope b(l, budget::GlassCalm); l->SetPipelineState(g_psoGlassCalm.Get()); l->Dispatch(x, y, 1); UavBarrier(l);
    }
    if (light && p.check == 0) air::Cast(l, scene, rays);
    s.traced = true;
}

// Runs on Unity's render thread.
static volatile LONG g_mark = 0;   // the last marker the render thread has reached

static void EndTimers(Slot& s)
{
    auto* l = s.list.Get(); const uint32_t q = s.index * kTimers;
    l->EndQuery(g_queries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, q + 2);
    if (!s.fogged) for (uint32_t i = 3; i < 5; i++) l->EndQuery(g_queries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, q + i);
    for (uint32_t i = 0; i < 2 * kOwnParts; i++) if (!(s.parts >> i / 2 & 1)) l->EndQuery(g_queries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, q + 5 + i);
    l->ResolveQueryData(g_queries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, q, kTimers, s.readback.Get(), 0);
}

// ---- In the same frame ----
// Rays that start from this frame's surfaces and light this frame's picture have to be cast in the middle of Unity's own list: after it has
// drawn the surfaces, before it uses the light. frame_hooks.cpp finds that place, and puts back what Unity had set. Runs on whichever thread records the list.
static std::atomic<bool> g_inFrame;
// The numbers for C#, as they are when the render thread is done.
static std::mutex g_statsLock; static Stats g_statsOut;
static void TellStats()
{
    g_stats.meshes = (uint32_t)g_meshes.size(); g_stats.waiting = (uint32_t)g_queue.size();
    g_stats.dataMB = (uint32_t)(g_data.used >> 20); g_stats.sceneMB = (uint32_t)(g_scenes.used >> 20); g_stats.slots = (uint32_t)g_slots.size();
    std::lock_guard<std::mutex> hold(g_statsLock); g_statsOut = g_stats;
}
static void TraceHere(ID3D12GraphicsCommandList* list, UINT id)
{
    std::lock_guard<std::mutex> hold(g_lock);
    if (g_failed || !g_root || list->GetType() != D3D12_COMMAND_LIST_TYPE_DIRECT) return;
    struct Last { ~Last() { TellStats(); } } last;
    Packet& packet = g_params[id - 1]; if (packet.done) return; // a second picture in the same frame uses the same commands again, and the light is there already
    packet.done = true; const FrameParams& p = packet.p;
    for (int i = 0; i < 3; i++) if (packet.water[i]) { g_newWater[i] = packet.water[i]; packet.water[i].reset(); } if (packet.sediment) { g_newSediment = packet.sediment; packet.sediment.reset(); }
    if (g_leaveOut & 128) return; if (p.trace < 2 || !g_tlasReady || !p.output || !p.albedoMaps || !p.glowMaps) return;
    LARGE_INTEGER f, t0, t1; QueryPerformanceFrequency(&f); QueryPerformanceCounter(&t0);
    ComPtr<ID3D12GraphicsCommandList4> unitys; if (FAILED(list->QueryInterface(IID_PPV_ARGS(&unitys)))) return;
    Slot* s = Acquire(false); if (!s) return;
    auto own = s->list; s->list = unitys;
    const uint32_t q = s->index * kTimers; for (uint32_t i = 0; i < 2; i++) unitys->EndQuery(g_queries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, q + i);
    TraceRays(*s, p, packet.lamps, packet.hasVolume ? &packet.v : nullptr, packet.placed);
    EndTimers(*s);
    s->list = own; s->fence = ++g_fenceNext; s->timed = true;
    { std::lock_guard<std::mutex> hand(g_handLock); g_behind[list].push_back({ nullptr, s->fence }); g_behindCount++; }
    QueryPerformanceCounter(&t1); g_stats.cpuMs = (t1.QuadPart - t0.QuadPart) * 1000.0 / f.QuadPart;
}

static void UpdateScene(SceneNews& n)
{
    auto& s = g_scene; if (n.all) { s.instances.clear(); s.materialOf.clear(); s.materials.clear(); }
    s.instances.resize(n.count); for (size_t i = 0; i < n.at.size(); i++) if (n.at[i] < n.count) s.instances[n.at[i]] = n.values[i];
    s.materialOf.resize(n.lists); if (!n.list.empty() && n.listFrom + n.list.size() <= n.lists) memcpy(s.materialOf.data() + n.listFrom, n.list.data(), n.list.size() * 4);
    s.materials.resize(n.materials); for (size_t i = 0; i < n.materialAt.size(); i++) if (n.materialAt[i] < n.materials) s.materials[n.materialAt[i]] = n.looks[i];
    g_sceneDirty = true;
}
static void MoveThings(const RowNews& r)
{
    for (size_t i = 0; i < r.at.size(); i++)
    {
        uint32_t at = r.at[i]; if (at >= g_scene.instances.size()) continue; memcpy(g_scene.instances[at].transform, &r.rows[i], 48);
        if (!g_sceneDirty && at < g_tlasOf.size() && g_tlasOf[at] < g_tlasDescs.size()) memcpy(g_tlasDescs[g_tlasOf[at]].Transform, &r.rows[i], 48);
    }
    g_moved = true;
}
static void UNITY_INTERFACE_API OnRenderEvent(int id, void* data)
{
    if (id == 1) { InterlockedExchange(&g_mark, (LONG)(intptr_t)data); return; }
    std::lock_guard<std::mutex> hold(g_lock);
    if (g_failed || !data || !CreateDeviceObjects()) return;
    struct Last { ~Last() { TellStats(); } } last; TakeNews();
    if (g_wantHooks) { g_wantHooks = false; g_inFrame = hooks::InstallMarker(g_dev.Get(), TraceHere); if (!g_inFrame) Log("rays start one frame late: no place found in Unity's own list"); }
    LARGE_INTEGER f, t0, t1; QueryPerformanceFrequency(&f); QueryPerformanceCounter(&t0);
    Packet& packet = *(Packet*)data;
    FrameParams p = packet.p;
    if (packet.number)
    {
        if (packet.number != g_scenePacket + 1 && !(packet.scene.any && packet.scene.all)) g_sceneLost = 1; // some of the news never came
        g_scenePacket = packet.number; packet.number = 0;
        for (uint32_t gone : packet.gone) { auto it = g_meshes.find(gone); if (it != g_meshes.end()) { g_removed.push_back(it->second); g_meshes.erase(it); } } packet.gone.clear();
        if (packet.scene.any) { UpdateScene(packet.scene); packet.scene.Clear(); }
        if (!packet.rows.at.empty()) { MoveThings(packet.rows); packet.rows.Clear(); }
    }
    for (int i = 0; i < 3; i++) if (packet.water[i]) { g_newWater[i] = packet.water[i]; packet.water[i].reset(); } if (packet.sediment) { g_newSediment = packet.sediment; packet.sediment.reset(); }
    // Asking Unity for a mesh it has not drawn yet makes it upload that mesh, which can land after our own commands.
    uint64_t frame = g_d3d->GetNextFrameFenceValue();
    bool meshReady = false;
    for (uint32_t id : g_queue)
    {
        auto it = g_meshes.find(id);
        if (it == g_meshes.end()) { meshReady = true; continue; }
        if (!it->second->readyAt) it->second->readyAt = it->second->bytes.empty() ? frame + 2 : frame;
        if (it->second->readyAt <= frame) meshReady = true;
    }
    // Light traced at the start of a frame uses last frame's surfaces, so the scene must stay as it was then.
    // With rays in the same frame the work comes in two parts: new shapes at the start of a frame (check = 1), when Unity uses none of its own, and all the rest right before the camera draws (check = 2).
    bool update = p.trace < 2 && !(p.trace == 0 && p.check == 1);
    if (p.trace >= 2 || p.trace == 0 && p.check == 2) meshReady = false;
    bool work = meshReady || (update && (!packet.bends.empty() || !g_removed.empty() || g_sceneDirty || g_moved)) || (p.trace && g_tlasReady);
    if (!work) { g_stats.cpuMs = 0; return; }
    Slot* s = Acquire();
    if (!s) return;
    uint32_t q = s->index * kTimers;
    s->list->EndQuery(g_queries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, q);
    if (update) for (auto& m : g_removed) { s->freeData.push_back(m->data); s->freeData.push_back(m->skinData); s->freeScene.push_back(m->blas); g_sceneDirty = true; }
    if (update) g_removed.clear();
    if (meshReady) { budget::Scope b(s->list.Get(), budget::Meshes); if (BuildMeshes(*s, p.triangleBudget)) g_sceneDirty = true; }
    if (update && !packet.bends.empty() && !(g_leaveOut & 32)) { budget::Scope b(s->list.Get(), budget::Bend); BendMeshes(*s, packet.bends, packet.bones); }
    s->built = p.trace < 2;
    if (update && (g_sceneDirty || g_moved)) { budget::Scope b(s->list.Get(), budget::Scene); if (g_sceneDirty) { BuildScene(*s); g_moved = false; } else BuildTopLevel(*s); }
    s->list->EndQuery(g_queries.Get(), D3D12_QUERY_TYPE_TIMESTAMP, q + 1);
    if (p.trace && g_tlasReady && p.output && p.albedoMaps && p.glowMaps) TraceRays(*s, p, packet.lamps, packet.hasVolume ? &packet.v : nullptr, packet.placed);
    EndTimers(*s);
    if (!Ok(s->list->Close(), "recording commands")) return;
    if (t_waiting.list && g_missed++ < 5) Log("a list was never picked up: Unity recorded no marker for it");
    s->fence = ++g_fenceNext;
    t_waiting = { s->list.Get(), s->fence };
    s->timed = true;
    QueryPerformanceCounter(&t1);
    g_stats.cpuMs = (t1.QuadPart - t0.QuadPart) * 1000.0 / f.QuadPart;
}

// ---- Called from C# on the main thread ----
API void UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces* u)
{
    std::lock_guard<std::mutex> hold(g_lock);
    g_unity = u;
    auto* g = u->Get<IUnityGraphics>();
    Log("connected to Unity, renderer %d", g ? (int)g->GetRenderer() : -1);
    if (g && g->GetRenderer() == kUnityGfxRendererD3D12) g_d3d = u->Get<IUnityGraphicsD3D12v5>();
    if (g_d3d) ListenToChecker(g_d3d->GetDevice());
}
API void UNITY_INTERFACE_API UnityPluginUnload() {}
/// 1 when connected to a DirectX 12 device.
API int SNM_Connected() { std::lock_guard<std::mutex> hold(g_lock); return g_d3d ? 1 : 0; }
/// 0: this card can do none of it, 1: all but the rays, 2: rays too.
API int SNM_Card() { std::lock_guard<std::mutex> hold(g_lock); return LookAtCard(); }
/// 1 when rays can be cast in the middle of a frame.
API int SNM_InFrame() { return g_inFrame ? 1 : 0; }
/// What the marker for that is called: SNM_Params hands out one of 64.
API uint32_t SNM_PacketId(void* at) { return (uint32_t)((Packet*)at - g_params) + 1; }
API int SNM_Mark() { return (int)g_mark; }
API void* SNM_RenderEvent() { return (void*)OnRenderEvent; }
API int SNM_TakeLog(char* out, int size)
{
    std::lock_guard<std::mutex> hold(g_logLock);
    int n = (std::min)((int)g_log.size(), size);
    memcpy(out, g_log.data(), n); g_log.erase(0, n);
    return n;
}
API uint32_t SNM_AddMesh(const MeshDesc* d)
{
    if (!d->positions || !d->indices || !d->vertexCount || !d->indexCount || !d->subCount) return 0;
    if (d->posFormat != 0 && d->posFormat != 1 && d->posFormat != 5) return 0;
    auto m = std::make_shared<Mesh>();
    m->d = *d;
    m->subs.assign(d->subs, d->subs + d->subCount);
    for (auto& s : m->subs) if ((uint64_t)s.indexStart + s.indexCount > d->indexCount || s.baseVertex >= d->vertexCount) return 0;
    m->pos = (ID3D12Resource*)d->positions; m->idx = (ID3D12Resource*)d->indices;
    if (d->uvFormat != 255 && d->uvs) m->uv = (ID3D12Resource*)d->uvs;
    std::lock_guard<std::mutex> hold(g_newsLock);
    uint32_t id = g_nextMesh++; g_sent[id] = m; g_news.push_back({ id, m });
    return id;
}
// The same, but with the data itself instead of Unity's buffers. Indices come in as 32 bits and are stored in indexSize bytes.
API uint32_t SNM_AddMeshData(const MeshDesc* d)
{
    if (!d->positions || !d->indices || !d->vertexCount || !d->indexCount || !d->subCount) return 0;
    auto m = std::make_shared<Mesh>();
    m->d = *d;
    m->subs.assign(d->subs, d->subs + d->subCount);
    for (auto& s : m->subs) if ((uint64_t)s.indexStart + s.indexCount > d->indexCount) return 0;
    auto* from = (const uint32_t*)d->indices;
    for (uint32_t i = 0; i < d->indexCount; i++) if (from[i] >= d->vertexCount) return 0;
    uint64_t posSize = (uint64_t)d->vertexCount * d->posStride, uvSize = d->uvFormat != 255 ? (uint64_t)d->vertexCount * d->uvStride : 0;
    uint64_t uvAt = (posSize + 15) & ~15ull, idxAt = (uvAt + uvSize + 15) & ~15ull;
    m->bytes.resize(idxAt + (uint64_t)d->indexCount * d->indexSize);
    memcpy(m->bytes.data(), d->positions, posSize);
    if (uvSize) memcpy(m->bytes.data() + uvAt, d->uvs, uvSize);
    if (d->indexSize == 4) memcpy(m->bytes.data() + idxAt, from, d->indexCount * 4ull);
    else { auto* to = (uint16_t*)(m->bytes.data() + idxAt); for (uint32_t i = 0; i < d->indexCount; i++) to[i] = (uint16_t)from[i]; }
    std::lock_guard<std::mutex> hold(g_newsLock);
    uint32_t id = g_nextMesh++; g_sent[id] = m; g_news.push_back({ id, m });
    return id;
}
/// Which bones move each corner of a mesh. Needed once, before its first bent copy is drawn.
API void SNM_SetSkin(uint32_t id, const SkinDesc* k)
{
    std::lock_guard<std::mutex> hold(g_newsLock); // the render thread looks at these only for bent copies, and those are made after this
    auto it = g_sent.find(id); if (it == g_sent.end() || it->second->skin.stride || !k->data || !k->stride) return;
    Mesh& m = *it->second; if (k->bytes && (uint64_t)m.d.vertexCount * k->stride > k->bytes) return;
    m.skin = *k; if (k->bytes) m.skinBytes.assign((uint8_t*)k->data, (uint8_t*)k->data + k->bytes); else m.skinFrom = (ID3D12Resource*)k->data;
}
/// A copy of a mesh that can be bent with SNM_Bend. Use it for one object only. Until its first pose it looks like the mesh itself.
API uint32_t SNM_AddBent(uint32_t id)
{
    std::lock_guard<std::mutex> hold(g_newsLock);
    auto it = g_sent.find(id); if (it == g_sent.end() || !it->second->skin.stride) return 0;
    auto m = std::make_shared<Mesh>(); m->d = it->second->d; m->rest = it->second; m->restId = id;
    uint32_t n = g_nextMesh++; g_sent[n] = m; g_news.push_back({ n, m }); return n;
}
/// This frame's pose: for every bone the first three rows of a matrix within the object's own space.
API void SNM_Bend(uint32_t id, const Row3* bones, uint32_t n)
{
    g_newBends.push_back({ id, (uint32_t)g_newBones.size(), n }); g_newBones.insert(g_newBones.end(), bones, bones + n);
}
/// 1 once rays can meet it.
API int SNM_Built(uint32_t id) { std::lock_guard<std::mutex> hold(g_newsLock); auto it = g_sent.find(id); return it != g_sent.end() && it->second->built ? 1 : 0; }
API void SNM_RemoveMesh(uint32_t id)
{
    std::lock_guard<std::mutex> hold(g_newsLock);
    if (g_sent.erase(id)) g_newGone.push_back(id);
}
/// What changed in the list of traced things, see SceneNews. at: which of the "count" things; null for the first n. list: what is new at the end of the list of materials, from listFrom on. Returns 0 when everything has to be sent (all = 1).
struct SceneChange { const uint32_t* at; const InstanceDesc* values; uint32_t n, count; const uint32_t* list; uint32_t listFrom, lists; const uint32_t* materialAt; const MaterialDesc* looks; uint32_t looked, materials, all; };
API int SNM_ChangeScene(const SceneChange* c)
{
    auto& n = g_newScene; if (!c->all && n.any) return 0; if (c->all) { g_sceneLost = 0; g_newRows.Clear(); }
    n.Clear(); n.any = true; n.all = c->all != 0; n.count = c->count; n.lists = c->lists; n.listFrom = c->listFrom; n.materials = c->materials;
    n.values.assign(c->values, c->values + c->n); if (c->at) n.at.assign(c->at, c->at + c->n); else { n.at.resize(c->n); for (uint32_t i = 0; i < c->n; i++) n.at[i] = i; }
    n.list.assign(c->list, c->list + (c->lists - c->listFrom)); n.looks.assign(c->looks, c->looks + c->looked);
    if (c->materialAt) n.materialAt.assign(c->materialAt, c->materialAt + c->looked); else { n.materialAt.resize(c->looked); for (uint32_t i = 0; i < c->looked; i++) n.materialAt[i] = i; }
    return 1;
}
/// 1 when some news about the scene got lost, and all of it has to be sent again.
API int SNM_SceneLost() { return g_sceneLost; }
/// New places for some of the things in the list; rows holds those of all things.
API void SNM_MoveThings(const uint32_t* at, const Row3* rows, uint32_t n)
{
    auto& r = g_newRows; size_t had = r.at.size(); r.at.insert(r.at.end(), at, at + n); r.rows.resize(had + n); for (uint32_t i = 0; i < n; i++) r.rows[had + i] = rows[at[i]];
}
/// For tests: how many of these things, lists or materials are not the same on this side. Call it when nothing is on its way. -1: another number of them.
API int SNM_CompareScene(const InstanceDesc* i, uint32_t ni, const uint32_t* mo, uint32_t nmo, const MaterialDesc* m, uint32_t nm)
{
    std::lock_guard<std::mutex> hold(g_lock); if (g_scene.instances.size() != ni || g_scene.materialOf.size() != nmo || g_scene.materials.size() != nm) return -1; int bad = 0;
    for (uint32_t k = 0; k < ni; k++) bad += memcmp(&g_scene.instances[k], i + k, sizeof *i) != 0; for (uint32_t k = 0; k < nm; k++) bad += memcmp(&g_scene.materials[k], m + k, sizeof *m) != 0; bad += memcmp(g_scene.materialOf.data(), mo, nmo * 4) != 0;
    if (!g_sceneDirty) for (uint32_t k = 0; k < g_tlasOf.size() && k < ni; k++) if (g_tlasOf[k] < g_tlasDescs.size()) bad += memcmp(g_tlasDescs[g_tlasOf[k]].Transform, i[k].transform, 48) != 0; // and what the card gets
    return bad;
}
/// How strong the glowing surfaces around some places are, to find lamps that only stand in for them. at: place and radius. Gives light in all directions, before the
/// player's own strengths, so that a slider does not change the answer. A radius below 0: creatures do not count, they only swim by. Four numbers for each place: the light now, at this
/// share of night, by colour; and the brightest colour as if it were day. Returns 0 when the render thread is at work: ask again in the next frame rather than wait for it, unless "wait" says so.
API int SNM_GlowAround(const float* at, uint32_t n, float night, float* out, int wait)
{
    std::unique_lock<std::mutex> hold(g_lock, std::defer_lock); if (wait) hold.lock(); else if (!hold.try_lock()) return 0; for (uint32_t i = 0; i < n * 4; i++) out[i] = 0;
    for (auto& g : g_glowing)
    {
        if (!g.set || g.set->state != 2 || g.set->fine.empty() || g.entry >= g_tlasDescs.size() || g.material >= g_scene.materials.size()) continue;
        auto& m = g_scene.materials[g.material]; const float (*t)[4] = g_tlasDescs[g.entry].Transform;
        float det = t[0][0] * (t[1][1] * t[2][2] - t[1][2] * t[2][1]) - t[0][1] * (t[1][0] * t[2][2] - t[1][2] * t[2][0]) + t[0][2] * (t[1][0] * t[2][1] - t[1][1] * t[2][0]);
        float scale = cbrtf(fabsf(det)), reach = g.set->reach * scale * 1.8f; if (!(scale > 1e-6f)) continue; float now = g.indoors ? 1 : 1 + (m.glow[3] - 1) * night;
        for (uint32_t i = 0; i < n; i++)
        {
            const float* q = at + i * 4; if (g.creature && q[3] < 0) continue; float around = fabsf(q[3]), d2 = 0; for (int k = 0; k < 3; k++) d2 += (t[k][3] - q[k]) * (t[k][3] - q[k]);
            if (d2 > (reach + around) * (reach + around)) continue;
            for (auto& f : g.set->fine)
            {
                float e2 = 0, most = 0; for (int k = 0; k < 3; k++) { float x = t[k][0] * f.at[0] + t[k][1] * f.at[1] + t[k][2] * f.at[2] + t[k][3] - q[k]; e2 += x * x; most = (std::max)(most, f.light[k] * m.glow[k]); }
                if (e2 >= around * around) continue; float k = m.strength * scale * scale * (m.cutoff > 0 ? 2 : 1); out[i * 4 + 3] += most * k; for (int c = 0; c < 3; c++) out[i * 4 + c] += f.light[c] * m.glow[c] * k * now;
            }
        }
    }
    return 1;
}
/// Packs up everything new for one frame. The pointer stays valid until 64 more were requested.
API void* SNM_Params(const FrameParams* p)
{
    Packet* at = &g_params[g_nextParams++ % 64]; // no lock: the render thread was done with this one some twenty frames ago
    at->lamps.clear(); at->placed.clear();
    if (p->trace >= 2 && p->lamps) at->lamps.assign(p->lamps, p->lamps + (size_t)p->sunDir[3]);
    if (p->trace >= 2 && p->placed) at->placed.assign(p->placed, p->placed + p->placedCount);
    at->hasVolume = p->volume != nullptr;
    if (p->volume)
    {
        at->v = *p->volume;
        for (int i = 0; i < 3; i++) if (at->v.newWater[i]) { at->water[i] = std::make_shared<WaterLevel>(); at->water[i]->cells.assign(at->v.newWater[i], at->v.newWater[i] + 32 * 32 * 32 * 12); }
        if (at->v.newSediment) { at->sediment = std::make_shared<SedimentBox>(); at->sediment->cells.assign(at->v.newSediment, at->v.newSediment + 64 * 64 * 64 + 16 * 16 * 16 * 4); memcpy(at->sediment->at, at->v.newSedimentAt, 16); }
    }
    at->p = *p; at->done = false; at->bends.clear(); at->bones.clear(); at->scene.Clear(); at->rows.Clear(); at->number = 0; g_newGone.insert(g_newGone.end(), at->gone.begin(), at->gone.end()); at->gone.clear(); /* never taken over */ if (p->trace >= 2 || p->trace == 0 && p->check == 1) return at; // the news about the scene is for the next one that brings it up to date
    std::swap(at->scene, g_newScene); std::swap(at->rows, g_newRows); at->gone.swap(g_newGone); at->number = ++g_newPacket; // the memory goes round instead of being asked for anew
    at->bends.swap(g_newBends); at->bones.swap(g_newBones);
    return at;
}
// For finding hitches: clocks the driver calls that can hold a frame up. The recorder of the test runner switches it on.
// For the frame budget: every reading of the card's clock since the last call. Returns how many; tickMs = how long one tick is.
API int SNM_Budget(int on) { std::lock_guard<std::mutex> hold(g_lock); if (on && !budget::Make()) return 0; budget::g_on = on != 0; return 1; }
API int SNM_ReadBudget(budget::Reading* out, int room, double* tickMs, uint32_t* lost) { *tickMs = g_tickMs; *lost = budget::g_lost; return budget::Read(out, room); }
/// For the test "shader-variants": puts another version of a pass in place, so that old and new can be compared in turns within one launch. code = null: back to the one that is built in. 1 = done.
API int SNM_Swap(const char* pass, const void* code, uint32_t size)
{
    std::lock_guard<std::mutex> hold(g_lock); if (!g_ready) return 0;
    static const std::map<std::string, ComPtr<ID3D12PipelineState>*> all = { { "Paths", std::addressof(g_psoPaths) }, { "Gather", std::addressof(g_psoGather) }, { "Settle", std::addressof(g_psoSettle) }, { "Temporal", std::addressof(g_psoTemporal) }, { "Smooth", std::addressof(g_psoSmooth) }, { "LightGrid", std::addressof(g_psoLightGrid) },
        { "LightFog", std::addressof(g_psoLightFog) }, { "AddUp", std::addressof(g_psoAddUp) }, { "LightPoints", std::addressof(g_psoLightPoints) }, { "SeaRays", std::addressof(g_psoSeaRays) }, { "SeaCalm", std::addressof(g_psoSeaCalm) }, { "GlassRays", std::addressof(g_psoGlassRays) }, { "GlassCalm", std::addressof(g_psoGlassCalm) } }; // not "&": that empties a ComPtr
    static std::map<std::string, ComPtr<ID3D12PipelineState>> own; static std::map<std::string, ComPtr<ID3D12PipelineState>> made; // kept until the game closes: the card may still be using them
    auto it = all.find(pass); if (it == all.end()) return 0; own.emplace(pass, *it->second); if (!code) { *it->second = own[pass]; return 1; }
    auto& p = made[std::string(pass) + std::string((const char*)code, size)]; if (!p) { D3D12_COMPUTE_PIPELINE_STATE_DESC d = {}; d.pRootSignature = g_root.Get(); d.CS = { code, size }; HRESULT hr = g_dev->CreateComputePipelineState(&d, IID_PPV_ARGS(&p)); if (FAILED(hr)) { Log("no pipeline for a version of %s: 0x%08X", pass, (unsigned)hr); return 0; } }
    *it->second = p; return 1;
}
API int SNM_ClockDriver() { return g_d3d && g_d3d->GetDevice() && hooks::InstallClock(g_d3d->GetDevice(), g_d3d->GetCommandQueue()); }
/// Small buffers of the whole game in large blocks of memory, see frame_hooks.h.
API int SNM_PoolMemory(int on) { if (!g_d3d || !g_d3d->GetDevice()) return 0; bool ok = !on || hooks::InstallMemory(g_d3d->GetDevice()); hooks::UseMemory(on != 0); return ok; }
API int SNM_GuardBudget(uint32_t* over) { return g_d3d && g_d3d->GetDevice() && hooks::GuardBudget(g_d3d->GetDevice(), over); }
API int SNM_GuardSamplers(uint32_t* made, uint32_t* swapped) { return g_d3d && g_d3d->GetDevice() && hooks::GuardSamplers(g_d3d->GetDevice(), made, swapped); }
API void SNM_MemoryUse(hooks::MemoryUse* u) { *u = hooks::GetMemoryUse(); }
API void SNM_ReadClock(hooks::Clock* all) { hooks::ReadClock(all); }
API void SNM_GetStats(Stats* s)
{
    { std::lock_guard<std::mutex> hold(g_statsLock); *s = g_statsOut; }
    for (uint32_t i = 0; i < kUnityParts && kOwnParts + i < 12; i++) // the parts that Unity records; 0 when one has not run for half a second
    {
        uint64_t from = g_partRead ? g_partRead[2 * i] : 0, to = g_partRead ? g_partRead[2 * i + 1] : 0; double ms = to > from ? (to - from) * g_tickMs : 0;
        s->part[kOwnParts + i] = ms < 100 && GetTickCount64() - g_partSeen[i] < 500 ? ms : 0;
    }
    std::lock_guard<std::mutex> hold(g_newsLock); for (auto& n : g_news) if (!n.mesh->rest) { s->waiting++; s->meshes++; } // not taken over yet
}
