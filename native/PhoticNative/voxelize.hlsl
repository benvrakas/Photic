// Fills the voxels of voxels.hlsli with the triangles of the game. Works box by box; a box is a number of whole blocks of one level. For each box: Empty gives its blocks back to the store, Fill (writing = 0) marks which voxels something runs through,
// Store takes a block for every group of 4 x 4 x 4 in which something is, and Fill (writing = 1) writes the surfaces into them.
#define NO_RAYS
#include "scene.hlsli"
RWByteAddressBuffer Into : register(u0, space3);
// The root constants of Step, with other meanings.
#define kGeometry stepSize
#define kThing (readFrom & 0x3fff)
#define kHoles (readFrom >> 14 & 1)
#define kLevel (readFrom >> 15 & 3)
#define kWriting (readFrom >> 17 & 1)
#define kTriangles writeTo
#define kFirstTriangle last
static const int3 lo = int3(asint(place.x) << 16 >> 16, asint(place.x) >> 16, asint(place.y) << 16 >> 16); // first block
static const uint3 many = uint3(asuint(place.z) & 255, asuint(place.z) >> 8 & 255, asuint(place.z) >> 16 & 255);

[numthreads(4, 4, 4)]
void VoxelEmpty(uint3 id : SV_DispatchThreadID)
{
    if (any(id >= many)) return; uint b = BlockOf(kLevel, lo + int3(id)), was = Into.Load(kPlaceAt + b * 4);
    if (was > 0) { uint at; Into.InterlockedAdd(64, 1, at); Into.Store(kFreeAt + at * 4, was); Into.Store(kPlaceAt + b * 4, 0); }
    Into.Store2(kMaskAt + b * 8, 0);
}
[numthreads(4, 4, 4)]
void VoxelStore(uint3 id : SV_DispatchThreadID)
{
    if (any(id >= many)) return; uint b = BlockOf(kLevel, lo + int3(id)); if (!any(Into.Load2(kMaskAt + b * 8))) return;
    int left; Into.InterlockedAdd(64, -1, left); if (left <= 0) { Into.InterlockedAdd(64, 1); return; } // the store is empty: this place lets rays through
    uint got = Into.Load(kFreeAt + (left - 1) * 4); Into.Store(kPlaceAt + b * 4, got); uint at = kDataAt + (got - 1) * kBlockSize; for (uint i = 0; i < kBlockSize; i += 16) Into.Store4(at + i, 0);
}
// After a level has changed: which groups of 4 x 4 x 4 blocks have anything in them.
[numthreads(4, 4, 4)]
void VoxelWide(uint3 id : SV_DispatchThreadID)
{
    uint2 all = 0; [loop] for (uint i = 0; i < 64; i++) if (any(Into.Load2(kMaskAt + BlockOf(kLevel, int3(id * 4 + uint3(i & 3, i >> 2 & 3, i >> 4))) * 8))) { if (i < 32) all.x |= 1u << i; else all.y |= 1u << (i - 32); }
    Into.Store2(WideOf(kLevel, int3(id * 4)), all);
}
// Once, for a new store: every block is free.
[numthreads(64, 1, 1)]
void VoxelNew(uint id : SV_DispatchThreadID) { if (id < kBlocks) Into.Store(kFreeAt + id * 4, id + 1); if (id == 0) Into.Store(64, kBlocks); }
// A level is ready, or has moved on.
[numthreads(1, 1, 1)]
void VoxelReady() { Into.Store4(kLevel * 16, uint4(asuint(lo), kWriting)); }

float Cross2(float2 a, float2 b) { return a.x * b.y - a.y * b.x; }
[numthreads(64, 1, 1)]
void VoxelFill(uint id : SV_DispatchThreadID)
{
    if (id >= kTriangles) return; Geometry g = Geometries[kGeometry]; Place t = Places[kThing]; uint3 c = Triangle(g, id); float size = kFinest * (1u << kLevel);
    float3 p[3]; [unroll] for (uint k = 0; k < 3; k++) { float4 q = float4(Position(g, c[k]), 1); p[k] = float3(dot(t.x, q), dot(t.y, q), dot(t.z, q)) / size - lo * 4.0; } // in voxels, from the corner of the box
    float3 low = min(p[0], min(p[1], p[2])), high = max(p[0], max(p[1], p[2])); int3 from = max(int3(floor(low)), 0), to = min(int3(floor(high)), int3(many) * 4 - 1); if (any(from > to) || any(isnan(low + high))) return;
    float3 n = cross(p[1] - p[0], p[2] - p[0]), m = abs(n); float most = max(m.x, max(m.y, m.z)); if (!(most > 1e-9)) return; uint axis = m.x >= most ? 0 : m.y >= most ? 1 : 2; n = Turned(n, axis); n /= n.x;
    float3 a[3]; [unroll] for (uint j = 0; j < 3; j++) a[j] = Turned(p[j], axis); float3 f = Turned(from, axis), l = Turned(to, axis); float along = dot(n, a[0]), turn = Cross2(a[1].yz - a[0].yz, a[2].yz - a[0].yz) < 0 ? -1 : 1, spread = (abs(n.y) + abs(n.z)) * 0.5;
    [loop] for (float y = f.y; y <= l.y; y++) [loop] for (float z = f.z; z <= l.z; z++)
    {
        float2 mid = float2(y, z) + 0.5; bool in_ = true; // does the triangle, seen along its main axis, touch this column?
        [unroll] for (uint e = 0; e < 3; e++) { float2 s = a[(e + 1) % 3].yz - a[e].yz; if (Cross2(s, mid - a[e].yz) * turn < -0.5 * (abs(s.x) + abs(s.y)) - 1e-4) in_ = false; }
        if (!in_) continue; float at = along - n.y * mid.x - n.z * mid.y, first = max(floor(at - spread), f.x), end = min(floor(at + spread), l.x);
        [loop] for (float x = first; x <= end; x++)
        {
            int3 v = int3(TurnedBack(float3(x, y, z), axis)); uint b = BlockOf(kLevel, lo + (v >> 2)), cell = CellOf(v);
            if (kWriting) { uint got = Into.Load(kPlaceAt + b * 4); if (got > 0) Into.Store2(kDataAt + (got - 1) * kBlockSize + (cell * 3 + axis) * 8, uint2(PackPlane(n.y, n.z, at - x - 0.5, kHoles), kThing << 18 | min(kFirstTriangle + id, 0x3ffff))); }
            else Into.InterlockedOr(kMaskAt + b * 8 + (cell < 32 ? 0 : 4), 1u << (cell & 31));
        }
    }
}
