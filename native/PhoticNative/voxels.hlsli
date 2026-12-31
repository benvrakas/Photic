// The scene in small cubes, for cards that can't trace rays. Made by voxelize.hlsl and voxels.h, read by scene.hlsli when compiled with NO_RAYS.
// Levels of 128 x 128 x 128 voxels around the camera, each twice as coarse as the one before. Blocks of 4 x 4 x 4 voxels have a mask of what is filled, so that a ray jumps over empty ones, and only blocks with something in them take a place in the store.
// A voxel holds up to three surfaces, one for each main axis of the normal: the plane, and which triangle it is. A ray stops only where it really crosses a plane. So thin walls and corners hold, and a surface does not shadow itself.
static const uint kLevels = 4, kSide = 32, kBlocksPerLevel = kSide * kSide * kSide, kBlocks = 24576; // kSide = blocks along a level. Same in voxels.h
static const float kFinest = 0.25;                                        // metres per voxel of the first level
static const uint kMaskAt = 256, kPlaceAt = kMaskAt + kLevels * kBlocksPerLevel * 8, kFreeAt = kPlaceAt + kLevels * kBlocksPerLevel * 4, kDataAt = kFreeAt + kBlocks * 4, kBlockSize = 64 * 3 * 8, kWideAt = kDataAt + kBlocks * kBlockSize;
// At kWideAt: for every 4 x 4 x 4 blocks, which of them have anything in them. A ray crosses 16 empty voxels at once.
static const float kFine = 8;                                             // metres a ray goes in the first level before it takes the next, twice as far in each: far from its start a ray only gathers light, and shadows are soft there
// From 0 on, 16 bytes per level: first block (x, y, z), 1 = ready. At 64: how many blocks are free.
uint BlockOf(uint level, int3 block) { uint3 b = (uint3)block & (kSide - 1); return level * kBlocksPerLevel + b.x + (b.y + b.z * kSide) * kSide; }
uint WideOf(uint level, int3 block) { uint3 w = ((uint3)block & (kSide - 1)) >> 2; return kWideAt + (level * 512 + w.x + (w.y + w.z * 8) * 8) * 8; }
uint CellOf(int3 v) { uint3 c = (uint3)v & 3; return c.x + (c.y + c.z * 4) * 4; }
// A plane near the middle of its voxel: along = w - x * u - y * v, in voxels, "along" being the main axis and x, y the next two.
uint PackPlane(float u, float v, float w, bool holes) { uint3 q = (uint3)round(saturate(float3((u + 1) * 0.5, (v + 1) * 0.5, w / 3.5 + 0.5)) * 1023); return q.x | q.y << 10 | q.z << 20 | (holes ? 1u << 30 : 0) | 1u << 31; }
float3 OpenPlane(uint p) { float3 q = float3(p & 1023, p >> 10 & 1023, p >> 20 & 1023) / 1023; return float3(q.xy * 2 - 1, (q.z - 0.5) * 3.5); }
float3 Turned(float3 a, uint axis) { return axis == 0 ? a : axis == 1 ? a.yzx : a.zxy; }   // so that the main axis comes first
float3 TurnedBack(float3 a, uint axis) { return axis == 0 ? a : axis == 1 ? a.zxy : a.yzx; }

struct Place { float4 x, y, z; uint instance; uint3 pad; };               // rows of the way from its own space into the world; instance = its number in Instances, ~0 = gone
StructuredBuffer<Place> Places : register(t0);
ByteAddressBuffer Voxels : register(t3, space3);
struct VoxelSeen { float dist; float3 normal; uint thing, triangle_; };
struct VoxelRay { float3 from, dir; float at, far; uint level; };
// Goes on from ray.at to the next surface. False: nothing more within ray.far. holes: what is found may have holes at this place, see Trace.
bool VoxelNext(inout VoxelRay r, out VoxelSeen seen, out bool holes)
{
    seen = (VoxelSeen)0; holes = false;
    [loop] for (; r.level < kLevels; r.level++)
    {
        int4 first = asint(Voxels.Load4(r.level * 16)); if (first.w != 1) continue;
        float size = kFinest * (1u << r.level); float3 o = r.from / size - first.xyz * 4.0, d = r.dir / size; d = select(abs(d) < 1e-6, 1e-6, d); float3 inv = 1 / d, side = select(d > 0, 1.0, 0.0);
        float3 edge = (side * (kSide * 4.0) - o) * inv; float out_ = min(edge.x, min(edge.y, edge.z)), end = min(min(out_, r.far), r.level + 1 < kLevels ? kFine * (1u << r.level) : r.far), nudge = 0.002 * size; uint wideAt = 0; uint2 wide = 0;
        float3 start = o + d * (r.at + nudge); if (any(start < 0) || any(start >= kSide * 4.0)) continue;
        [loop] for (uint step = 0; step < 400 && r.at < end; step++)
        {
            float3 p = o + d * (r.at + nudge); int3 v = clamp(int3(floor(p)), 0, kSide * 4 - 1), b = v >> 2, there = b + first.xyz; uint at_ = WideOf(r.level, there); if (at_ != wideAt) { wideAt = at_; wide = Voxels.Load2(at_); }
            if (!any(wide)) { float3 t = ((((there >> 2) + side) * 4 - first.xyz) * 4 - o) * inv; r.at = max(min(t.x, min(t.y, t.z)), r.at + nudge); continue; }
            uint block = BlockOf(r.level, there), bit = CellOf(there); uint2 mask = (bit < 32 ? wide.x >> bit : wide.y >> (bit - 32)) & 1 ? Voxels.Load2(kMaskAt + block * 8) : 0;
            if (!any(mask)) { float3 t = ((b + side) * 4 - o) * inv; r.at = max(min(t.x, min(t.y, t.z)), r.at + nudge); continue; }
            float3 t = (v + side - o) * inv; float leaves = max(min(t.x, min(t.y, t.z)), r.at + nudge); uint cell = CellOf(v);
            if (!((cell < 32 ? mask.x >> cell : mask.y >> (cell - 32)) & 1)) { r.at = leaves; continue; }
            uint place = Voxels.Load(kPlaceAt + block * 4); float nearest = leaves + nudge * 25; bool found = false;
            if (place > 0) for (uint axis = 0; axis < 3; axis++)
            {
                uint2 s = Voxels.Load2(kDataAt + (place - 1) * kBlockSize + (cell * 3 + axis) * 8); if (s.x == 0) continue;
                float3 q = OpenPlane(s.x), n = float3(1, q.xy); float3 from = Turned(o - v - 0.5, axis), dir = Turned(d, axis); float down = dot(n, dir); if (abs(down) < 1e-6) continue;
                float at = (q.z - dot(n, from)) / down; if (at < r.at - nudge * 25 || at <= 0.001 || at >= nearest || at > r.far) continue;
                nearest = at; found = true; seen.dist = at; n = normalize(TurnedBack(n, axis)); seen.normal = dot(n, r.dir) > 0 ? -n : n; seen.thing = s.y >> 18; seen.triangle_ = s.y & 0x3ffff; holes = s.x >> 30 & 1;
            }
            r.at = leaves; if (found) return true;
        }
        if (r.at >= r.far) return false;
    }
    return false;
}
