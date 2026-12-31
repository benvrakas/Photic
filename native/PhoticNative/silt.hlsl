// Silt in the water around the player: a box of 80x80x80 cells of half a metre in which water flows and carries stirred-up dust along. Whatever swims pushes the water, moving water lifts dust from the
// ground, and it swirls on, spreads through a cave and settles again. The box goes with the player; a cell of the world keeps its place in the textures (coordinates wrap around), so nothing is copied.
// Four steps: SiltBed finds out where rock is, SiltMove carries and stirs, SiltPress (many times) and SiltDone make the water go around walls instead of into them. LightFog in volume.hlsl shows the result.
#include "volume.hlsl"

RWTexture3D<float4> Flow : register(u10, space2);      // metres per second, and light taken per metre
RWTexture3D<float> Press : register(u11, space2);
RWTexture3D<uint> Bed : register(u12, space2);         // 1 = rock, air or indoors, 2 = something overhead, 4 = ground right below, 8, 16, 32 = a wall between here and the next cell along x, y, z; second byte: the sediment that belongs there; upper half: what is left of it
RWTexture3D<uint> Total : register(u14, space2);       // dust in the box before and after it was carried: carrying alone would lose a fifth of it in five seconds
Texture3D<float4> FlowOld : register(t12, space2);

int3 Wrap(int3 c) { return ((c % kSilt) + kSilt) % kSilt; }
int3 CellOf(uint3 id) { return vSilt.xyz + Wrap(int3(id) - vSilt.xyz); }
bool Inside(int3 c, int3 low) { return all(c >= low) && all(c < low + kSilt); }
bool Solid(int3 c) { return Inside(c, vSilt.xyz) && (Bed[Wrap(c)] & 1); }

// Whether something thin stands between a cell and the next one along an axis: a trunk, a wreck's side.
bool Walled(int3 c, uint b, int k, int way) { if (way > 0) return (b >> k & 8) != 0; int3 at = c; at[k]--; return Inside(at, vSilt.xyz) && (Bed[Wrap(at)] >> k & 8) != 0; }
bool Shut(int3 c, uint b, int k, int way) { int3 at = c; at[k] += way; return Solid(at) || Walled(c, b, k, way); }

struct Seen1 { float dist; bool front, indoors, ground, still; };
Seen1 Look(float3 p, float3 dir, float far)
{
    Seen1 s = (Seen1)0; s.dist = -1;
#ifndef NO_RAYS
    RayDesc r; r.Origin = p; r.Direction = dir; r.TMin = 0; r.TMax = far; RayQuery<RAY_FLAG_CULL_NON_OPAQUE> q; q.TraceRayInline(Scene, RAY_FLAG_NONE, kSolid, r); q.Proceed();
    if (q.CommittedStatus() != COMMITTED_TRIANGLE_HIT) return s;
    Instance i = Instances[q.CommittedInstanceID()]; s.dist = q.CommittedRayT(); s.front = q.CommittedTriangleFrontFace(); s.indoors = i.indoors != 0; s.still = i.still != 0; s.ground = (Materials[MaterialOf[i.firstMaterial + q.CommittedGeometryIndex()]].ground & 3) != 0;
#else
    if (!(far > 0.001)) return s; VoxelRay r; r.from = p; r.dir = dir; r.at = 0; r.far = far; r.level = 0; VoxelSeen v; bool holes;
    [loop] for (uint k = 0; k < 24 && VoxelNext(r, v, holes); k++) if (!holes && Places[v.thing].instance != ~0u)
    {
        Geometry g; float2 uv; uint n, part; Material m = VoxelLook(v, p + dir * v.dist, g, uv, n, part); s.dist = v.dist; s.front = VoxelFront(v, g, dir); s.indoors = Instances[n].indoors != 0; s.still = Instances[n].still != 0; s.ground = (m.ground & 3) != 0; return s;
    }
#endif
    return s;
}
// 255 is a deep pocket, flat sand has about 110. The map counts whole metres and the ground drawn lies between them, so the metres around are looked at too.
uint SedimentAt(float3 p)
{
    int3 q = (int3)floor(p) - vSediment.xyz; if (vSediment.w == 0 || any(q < 2) || any(q >= 62)) return 90; uint most = 0;
    for (int k = 0; k < 5; k++) for (int y = -2; y <= 1; y++) { int3 a = q + int3(k == 1 ? 1 : k == 2 ? -1 : 0, y, k == 3 ? 1 : k == 4 ? -1 : 0); uint v = Sediment[uint3(a.x, a.y >> 2, a.z)] >> ((a.y & 3) * 8) & 255; most = max(most, k == 0 ? v : v * 3 / 4); }
    return most;
}
[numthreads(4, 4, 4)]
void SiltBed(uint3 id : SV_DispatchThreadID)
{
    int3 c = CellOf(id); bool known = vSiltWas.w != 0 && Inside(c, vSiltWas.xyz); uint b = known ? Bed[id] : 0xffff0000u, s = Mix(id.x + Mix(id.y + Mix(id.z + Mix(vGrid.w * 31))));
    if (!known) Press[id] = 0; if (id.y + id.z == 0 && id.x < 2) Total[id] = 0;
    uint most = (b >> 8 & 255) * 257, left = min(most, (b >> 16) + (uint)(most / 90.0 * vSiltStep.x + Rand(s))); // bare ground has its own amount back after a minute and a half
    if (known && (Mix(id.x + id.y * 80 + id.z * 6400) + vGrid.w) % 24 != 0) { if (vSiltMore.w <= 0) Bed[id] = left << 16 | (b & 0xffff); return; }
    float3 p = (c + 0.5) * kSiltCell; uint kind = 0, amount = 0;
    if (p.y > sunFade.w - 0.2) kind = 1;
    else
    {
        Seen1 up = Look(p, float3(0, 1, 0), 110), low = Look(p, float3(0, -1, 0), 60);
        if ((up.dist >= 0 && up.ground && !up.front) || (low.dist >= 0 && low.ground && !low.front) || (up.dist >= 0 && low.dist >= 0 && up.indoors && low.indoors)) kind = 1;
        else kind = (up.dist >= 0 && up.dist < 100 ? 2 : 0) | (low.dist >= 0 && low.dist < 1.4 && low.ground ? 4 : 0);
        if (kind & 4) amount = SedimentAt(p - float3(0, low.dist, 0));
        else if (kind != 1 && low.dist >= 0 && low.dist < 1.4 && low.still)
        {
            // Dust also gathers on what never moves: ledges and floors in hollow trunks, wrecks and ruins. The flatter and the more closed in, the more. The map only knows the terrain, so the rays decide here.
            float2 lean = float2(Look(p + float3(0.3, 0, 0), float3(0, -1, 0), 3).dist, Look(p + float3(0, 0, 0.3), float3(0, -1, 0), 3).dist); float flat = any(lean < 0) ? 0 : 1 / sqrt(1 + dot((lean - low.dist) / 0.3, (lean - low.dist) / 0.3)), shut = 0;
            if (flat > 0.6) for (uint n = 0; n < 4; n++) { float3 way = 0; way[n & 2] = n & 1 ? 1 : -1; if (Look(p, way, 6).dist >= 0) shut += 0.25; }
            amount = (uint)(255 * saturate((flat - 0.6) / 0.3) * ((up.dist >= 0 ? 0.35 : 0.1) + 0.35 * shut)); if (amount > 8) kind |= 4; else amount = 0;
        }
        if (kind != 1) for (int k = 0; k < 3; k++) { float3 way = 0; way[k] = 1; Seen1 next = Look(p, way, kSiltCell); if (next.dist >= 0 && (next.ground || next.still)) kind |= 8u << k; }
    }
    left = (b & 0xff00) == amount << 8 ? min(left, amount * 257) : known && (b & 4) ? min(amount * 257, b >> 16) : amount * 257; Bed[id] = left << 16 | amount << 8 | kind;
}

// Whirls that neither gather nor thin out anything.
float3 Whirl(float3 q) { float3 a = float3(sin(q.z) + cos(q.y), sin(q.x) + cos(q.z), sin(q.y) + cos(q.x)); q = q.yzx * 2.3 + a * 0.6 + 5; return a * 0.6 + float3(sin(q.z) + cos(q.y), sin(q.x) + cos(q.z), sin(q.y) + cos(q.x)) * 0.4; }
// What was at a place one step ago. Rock and cells that were not in the box do not count, or silt would thin out along every wall.
float4 Before(float3 p, int3 home, bool3 up, bool3 down)
{
    float3 f = p / kSiltCell - 0.5; int3 c = floor(f); f -= c; float4 sum = 0; float all1 = 0;
    for (uint n = 0; n < 8; n++)
    {
        int3 q = int3(n & 1, n >> 1 & 1, n >> 2), at = c + q; if (!Inside(at, vSiltWas.xyz) || !Inside(at, vSilt.xyz)) continue; if (any(select(at > home, up, false)) || any(select(at < home, down, false))) continue; uint3 t = Wrap(at); if (Bed[t] & 1) continue;
        float3 b = select(q != 0, f, 1 - f); float w = b.x * b.y * b.z; sum += FlowOld[t] * w; all1 += w;
    }
    return all1 > 1e-3 ? sum / all1 : 0;
}
// Eddies smaller than a cell even it out: from thick to thin, slowly in the open, faster in a cave, where nothing carries it away. This is what fills a hall up to its roof. How much comes in.
float Spread(int3 c, uint3 id, uint b, float dt, bool3 up, bool3 down)
{
    if (!Inside(c, vSiltWas.xyz)) return 0; float4 here = FlowOld[id]; float mine = here.w, sum = 0, mix1 = vSiltMore.z * (b & 2 ? 0.8 : 0.08), fast = length(here.xyz);
    for (uint n = 0; n < 6; n++) { int3 to = 0; to[n >> 1] = n & 1 ? 1 : -1; int3 at = c + to; if ((n & 1 ? up : down)[n >> 1] || !Inside(at, vSiltWas.xyz) || !Inside(at, vSilt.xyz)) continue; uint3 t = Wrap(at); if (Bed[t] & 1) continue; float4 o = FlowOld[t];
        // Stirred water mixes more, in all directions alike. The mean of both cells, so that what one gives the other gets.
        float k = mix1 + vSiltMore.z * 0.12 * min(fast + length(o.xyz), 5); sum += (o.w - mine) * min(k * dt / (kSiltCell * kSiltCell), 0.15); } // more than a sixth at once would make it flicker
    return sum;
}
// How much was lifted from the ground since the colours were last mixed, for each cell of 2.5 m. 32 cells along a side are more than the box is wide.
RWTexture3D<uint> Raised : register(u17, space2);
int3 RaisedAt(int3 far) { return (far % 32 + 32) % 32; }
static const float kUsed = 0.0012; // how much of the ground's dust goes for one unit of silt at the normal strength. More of it, and there is not enough to fill a hall by going to and fro; stronger dust means more of it in the ground too.
[numthreads(4, 4, 4)]
void SiltMove(uint3 id : SV_DispatchThreadID)
{
    uint b = Bed[id]; if (b & 1) { Flow[id] = 0; return; }
    int3 c = CellOf(id); float3 p = (c + 0.5) * kSiltCell; float dt = vSiltStep.x, t = vSiltMore.y, swirl = vSiltMore.x; bool known = vSiltWas.w != 0;
    // Water is never quite still: slow eddies, large and small, spread what floats until it fills a cave.
    float3 drift = (Whirl(p * 0.45 + float3(t * 0.05, 0, t * -0.04)) * 0.22 + Whirl(p * 1.3 - t * 0.07) * 0.08) * swirl; float4 s = 0;
    drift += Whirl(p * 0.28 + float3(t * -0.012, t * 0.015, t * 0.01)) * vSiltMore.z * (b & 2 ? 0.45 : 0.1); // ten metres across: these carry it up to the roof of a tall cave
    bool3 up, down; [unroll] for (int k = 0; k < 3; k++) { up[k] = Shut(c, b, k, 1); down[k] = Shut(c, b, k, -1); if (up[k] || down[k]) drift[k] = 0; } // not into walls, or they would swallow it
    if (known && (vSilt.w & 8)) { if (!Inside(c, vSiltWas.xyz)) { int3 f = (int3)floor(p / kFarCell) - vFarWas.xyz; if (vFarWas.w != 0 && all(f > 0) && all(f < kFar - 1)) s.w = FarSilt(p); } }
    else if (known) { float3 v0 = Inside(c, vSiltWas.xyz) ? FlowOld[id].xyz : 0; s = Before(p - (v0 + drift) * dt, c, up, down); s.w += Spread(c, id, b, dt, up, down); if (!Inside(c, vSiltWas.xyz)) { int3 f = (int3)floor(p / kFarCell) - vFarWas.xyz; if (vFarWas.w != 0 && all(f > 0) && all(f < kFar - 1)) s.w = max(s.w, FarSilt(p)); } else { uint was; InterlockedAdd(Total[uint3(0, 0, 0)], (uint)(FlowOld[id].w * 1024), was); InterlockedAdd(Total[uint3(1, 0, 0)], (uint)(s.w * 1024), was); } }
    float3 v = s.xyz; float d = s.w, wash = 0, loose = 1, lifted = 0; float3 from = p;
    for (uint i = 0; i < 16; i++)
    {
        float4 a = vMovers[i * 3], m = vMovers[i * 3 + 1], more = vMovers[i * 3 + 2]; if (a.w <= 0) continue;
        float3 r = p - a.xyz; float rr = dot(r, r) / (a.w * a.w), near = exp(-rr), speed = length(m.xyz); if (rr > 40) continue;
        v = lerp(v, m.xyz * 0.75, 1 - exp(-near * 7 * dt)); // dragged along
        v += Whirl(p * (2.4 / a.w) + t * 1.7 + i * 3) * speed * near * swirl * 3 * dt;
        float w = speed * exp(-rr * 0.14); if (w > wash) { wash = w; loose = m.w; from = a.xyz; } d += more.x * near; lifted += more.x * near;
    }
    // A wake breaks up into whirls and dies away in a few seconds.
    float fast = length(v); v += Whirl(p * 1.1 + float3(0, t * 0.6, 0)) * min(fast, 4) * swirl * 0.5 * dt; v *= exp(-dt * 0.5); fast = length(v); if (fast > 10) v *= 10 / fast;
    if (b & 4)
    {
        // Whatever swims by reaches the ground all around it, a ledge beside it too, but not through rock.
        if (wash > max(fast * 0.8, 0.7)) { float3 way = from - p; float far = length(way); Seen1 hit = Look(p, way / max(far, 1e-3), max(far - 0.7, 0.01)); if (hit.dist >= 0 && (hit.ground || hit.still)) wash = 0; }
        float u = max(fast * 0.8, wash) - 0.7, left = vSiltMore.w > 0 ? (b >> 8 & 255) / 255.0 : (b >> 16) / 65535.0;
        // What is loosened whirls about. It is not lifted, so a cloud grows alike in all directions.
        if (u > 0) { float up = pow(min(u, 8), 1.5) * 0.5 * vSiltStep.y * dt * min(left * 2.3, 2) * loose; d += up; lifted += up; v += Whirl(p * 1.3 + t * 1.1) * min(u, 3) * 0.7 * dt; if (vSiltMore.w <= 0) Bed[id] = (uint)(saturate(left - up * kUsed / max(vSiltStep.y, 0.05)) * 65535) << 16 | (b & 0xffff); }
    }
    if (lifted > 2e-5 && vMovers[2].y > 0) { uint was; InterlockedAdd(Raised[RaisedAt((int3)floor(c / (float)kFarStep))], (uint)(min(lifted, 4) * 65536), was); }
    d = min(d * exp(-dt / (b & 2 ? vSiltStep.z : vSiltStep.w)), 4); float4 now = float4(v, d < 1e-4 ? 0 : d); Flow[id] = Broken(now) ? 0 : now;
}

static const int3 kSides[3] = { int3(1, 0, 0), int3(0, 1, 0), int3(0, 0, 1) };
[numthreads(4, 4, 4)]
void SiltPress(uint3 id : SV_DispatchThreadID)
{
    int3 c = CellOf(id); if (((c.x + c.y + c.z) & 1) != (int)stepSize) return; if (Bed[id] & 1) { Press[id] = 0; return; }
    float sum = 0, div = 0, open = 0; float3 mine = Flow[id].xyz;
    for (int k = 0; k < 3; k++) for (int way = -1; way <= 1; way += 2)
    {
        int3 at = c + kSides[k] * way; if (!Inside(at, vSilt.xyz)) { open++; div += way * 0.5 * mine[k]; continue; } // the open water around the box gives way
        uint3 t = Wrap(at); if ((Bed[t] & 1) || ((way > 0 ? Bed[id] : Bed[t]) >> k & 8)) continue; open++; sum += Press[t]; div += way * 0.5 * Flow[t][k];
    }
    Press[id] = open > 0 ? (sum - div) / open : 0;
}
[numthreads(4, 4, 4)]
void SiltDone(uint3 id : SV_DispatchThreadID)
{
    if (Bed[id] & 1) return; int3 c = CellOf(id); float mine = Press[id]; float4 f = Flow[id];
    for (int k = 0; k < 3; k++)
    {
        float side[2]; bool wall[2]; for (int w = 0; w < 2; w++) { int3 at = c + kSides[k] * (w * 2 - 1); wall[w] = Shut(c, Bed[id], k, w * 2 - 1); side[w] = !Inside(at, vSilt.xyz) ? 0 : wall[w] ? mine : Press[Wrap(at)]; }
        f[k] -= 0.5 * (side[1] - side[0]); if (wall[1]) f[k] = min(f[k], 0); if (wall[0]) f[k] = max(f[k], 0);
    }
    float had = Total[uint3(0, 0, 0)], got = Total[uint3(1, 0, 0)]; if (had > 1024 && got > 1024) f.w = min(f.w * clamp(had / got, 0.9, 1.1), 4);
    Flow[id] = Broken(f) ? 0 : f;
}

// The coarse silt around the box: where the box is, what is in it; elsewhere what was left there, which settles in its own time.
RWTexture3D<float2> FarOut : register(u15, space2);
RWTexture3D<float4> TintOut : register(u16, space2);
int3 FarWrap(int3 c) { return (c % kFar + kFar) % kFar; }
// The colour of a cloud is mixed from what was here, what flows and spreads in from the six cells around, and what was just lifted from the ground, each by its amount. One cell in eight per frame, never two neighbours at once.
void MixTint(int3 c, uint3 id, bool known, float here, float roof, float3 flow)
{
    uint3 r = RaisedAt(c); float come = Raised[r] / (65536.0 * 125); Raised[r] = 0; float4 ground = vSediment.w == 0 ? 0 : SiltGround.SampleLevel(Linear, ((c + 0.5) * kFarCell - vSediment.xyz) / 64, 0); if (ground.w <= 0.05) come = 0; /* thrown in high above the ground: takes the colour that flows in from below */ float3 sum = ground.rgb / max(ground.w, 0.05) * come;
    float dt = vSiltStep.x * 8, spread = (vSiltMore.z * lerp(0.08, 0.8, roof) + 0.12 * min(length(flow), 5)) / (kFarCell * kFarCell);
    for (uint n = 0; n < 6; n++)
    {
        int3 to = 0; to[n >> 1] = n & 1 ? 1 : -1; int3 at = c + to; if (any(at < vFar.xyz) || any(at >= vFar.xyz + kFar)) continue; uint3 t = FarWrap(at); float4 o = TintOut[t]; if (o.w < 0.5) continue;
        float w = FarOut[t].x * min((max(0, -dot(flow, to)) / kFarCell + spread) * dt, 0.5); sum += o.rgb * w; come += w;
    }
    if (come < 1e-7) return; float4 was = known ? TintOut[id] : 0; TintOut[id] = float4(lerp(was.rgb, sum / come, was.w < 0.5 ? 1 : saturate(come / max(here, come))), 1);
}
[numthreads(4, 4, 4)]
void SiltKeep(uint3 id : SV_DispatchThreadID)
{
    int3 c = vFar.xyz + ((int3(id) - vFar.xyz) % kFar + kFar) % kFar, low = c * kFarStep; bool known = vFarWas.w != 0 && all(c >= vFarWas.xyz) && all(c < vFarWas.xyz + kFar); float2 f = known ? FarOut[id] : 0; if (!known) TintOut[id] = 0;
    if (all(low >= vSilt.xyz) && all(low + kFarStep <= vSilt.xyz + kSilt))
    {
        float sum = 0, roof = 0, free = 0; float3 flow = 0; for (int i = 0; i < 125; i++) { uint3 t = Wrap(low + int3(i % 5, i / 5 % 5, i / 25)); uint b = Bed[t]; if (b & 1) continue; free++; roof += b >> 1 & 1; float4 s = Silt[t]; sum += s.w; flow += s.xyz; }
        f = free > 0 ? float2(sum, roof) / free : 0; if (vMovers[2].y > 0 && dot(c & 1, int3(1, 2, 4)) == (int)(vGrid.w & 7)) MixTint(c, id, known, sum / 125, f.y, flow / max(free, 1));
    }
    else f.x *= exp(-vSiltStep.x / lerp(vSiltStep.w, vSiltStep.z, f.y));
    FarOut[id] = any(isnan(f)) || any(isinf(f)) ? 0 : f;
}

// Light at single places, for splashes, trails and puffs (EffectLight.cs): what a small white thing there would send back.
RWTexture2D<float4> LightOut : register(u13, space2);
[numthreads(8, 1, 1)]
void LightPoints(uint3 id : SV_DispatchThreadID)
{
    if (id.x == 0) LightOut[uint2(64, 0)] = float4(Total[uint3(0, 0, 0)] / 1024.0, 0, 0, 0); // all silt in the box, for Silt.cs
    float4 at = vAsk[id.x]; if (at.w <= 0) { LightOut[id.xy] = 0; return; } float3 p = at.xyz; uint s = Mix(id.x * 977 + Mix(vGrid.w * 7919));
    float3 around, toward, sum = 0; float sky1, outside; LightAt(p, around, toward, sky1, outside);
    const uint count = 8; for (uint i = 0; i < count; i++) sum += DirectLight(p, Around(0, s), outside, s); // its lamps and the sun, each with its shadow
    float range = NearRange(p), total = 0, strength = 0; float3 best = 0; uint chosen = 0; // glowing things close by; those further away are in "around"
    for (uint n = 0; n < (uint)vFit.z; n++)
    {
        float3 d; float dist; float3 c = SpotLight(Spots[n], p, 0.05, d, dist); if (!any(c > 0) || dist >= range) continue; float most = max(c.r, max(c.g, c.b)); float3 k = NearShare(dist, range) * Through(p, d, dist); c *= k; float w = max(c.r, max(c.g, c.b)); total += w;
        if (Rand(s) * total < w) { best = k * most / max(w, 1e-9); strength = most; chosen = n; }
    }
    float3 light = around + sum * (2.0 / count);
    if (total > 1e-6) { float3 d; float dist; float3 c = PointLight(chosen, p, 0.05, strength, s, d, dist); if (any(c > 0) && Clear(p, d, PointReach(dist))) light += best * c * total; }
    Seen1 roof = Look(p, float3(0, 1, 0), 110); bool rock = roof.dist >= 0 && roof.ground && !roof.front; LightOut[id.xy] = float4(min(Sane(light), 50), rock ? 0.6 : 1 + SiltAt(p)); // the last number is for tests (KickedUp.Probe)
}
