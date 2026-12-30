// Where the sun reaches the air: two maps of 512 x 512 seen from the sun, 3 km and 256 m wide, that lie still in the world. Each holds how far up towards the sun
// the first thing stands. The fog above water (Air.compute) looks its shadows up here. A sixteenth of both is traced again each frame, 32768 rays.
// Has a root signature of its own (air.h).
#ifndef NO_RAYS
RaytracingAccelerationStructure Scene : register(t0);
#endif
RWStructuredBuffer<float> Map : register(u0);
cbuffer P : register(b0)
{
    float4 u, v, w;                            // across the light, and towards it; w.w = where rays start, up along it
    int4 first;                                // the corner of each map, in its own points
    float2 size; float sea; uint side;         // metres per point; height of the water; points per side
    uint turn;
};
static const uint order[16] = { 0, 10, 2, 8, 5, 15, 7, 13, 1, 11, 3, 9, 4, 14, 6, 12 };
[numthreads(8, 8, 1)]
void AirShadow(uint3 id : SV_DispatchThreadID)
{
    uint layer = id.z & 1, part = order[(turn + (id.z >> 1)) & 15]; int2 c = (layer ? first.zw : first.xy) + int2(id.xy * 4 + uint2(part & 3, part >> 2)); float metre = size[layer];
    float2 at = (c + 0.5) * metre; RayDesc r; r.Origin = u.xyz * at.x + v.xyz * at.y + w.xyz * w.w; r.Direction = -w.xyz; r.TMin = 0; r.TMax = 4000;
    if (w.y > 0.02) r.TMax = min(r.TMax, (r.Origin.y - sea + 1) / w.y); // nothing under water matters here
    float up = -1e6;
#ifndef NO_RAYS
    if (r.TMax > 0)
    {
        RayQuery<RAY_FLAG_FORCE_OPAQUE | RAY_FLAG_SKIP_PROCEDURAL_PRIMITIVES> q; q.TraceRayInline(Scene, RAY_FLAG_NONE, 1, r); q.Proceed();
        if (q.CommittedStatus() == COMMITTED_TRIANGLE_HIT) up = w.w - q.CommittedRayT();
    }
#endif
    uint2 slot = uint2(c) & (side - 1); Map[slot.x + (slot.y + layer * side) * side] = up;
}
