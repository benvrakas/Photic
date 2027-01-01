// Traced light on the surfaces the game has drawn: gather with a few rays, then smooth over time and across neighbours.
#include "scene.hlsli"
#include "cache.hlsli"
#include "glowlist.hlsli"

// Work textures. The first six swap roles every frame.
static const uint kNow = frame & 1, kThen = 1 - kNow;
#define LIGHT(i) Work[0 + (i)]     // light, number of frames gathered
#define SPREAD(i) Work[2 + (i)]    // average brightness, average squared brightness; the same for reflections
#define SHAPE(i) Work[4 + (i)]     // copy of Surface
#define kRaw 6
#define kSmooth 7
#define kShineRaw 8
#define SHINE(i) Work[9 + (i)]     // reflected light, number of frames gathered
#define kShineSmooth 11
// Path tracing only: light straight from lamps and the sun. It has hardly any grain but moves fast, like a headlight, so it gets a short memory
// of its own and none of the wide smoothing, which would also blur its shadows.
#define STRAIGHT(i) Work[12 + (i)] // light, number of frames gathered
#define kStraightRaw 14
#define kSun 16                    // the sun on surfaces as if nothing were in its way: without grain and quick to change under the waves, so it is not blended over time. a = metres to what is in its way, kOpen = nothing, below 0 = not asked, because the surface faces away
#define VIS(i) Work[17 + (i)]      // share of the sun that gets here, number of frames gathered, metres to what is in its way
static const float kOpen = 60000;
// Smooth works on two pictures at once. Reflections sit in 8 and 11 while light sits in 6 and 7.
#define SHINEOF(i) ((i) == kRaw ? kShineRaw : kShineSmooth)

#define flags ((uint)sunColor.w) // Illumination.cs says what is in it. 4 = no smoothing; 16, for tests: no guard against broken values
float Boost(Hit h) { return GlowBoost(h.dist * h.dist, h.nearby) * h.strength; }

float Bright(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }
float3 WorldAt(uint2 id, float depth)
{
    float2 uv = (id + waves.z) / float2(width, height); // Surface holds the first of every 2x2 pixels, or every pixel
    return eye.xyz + (corner.xyz + right.xyz * uv.x + down.xyz * uv.y) * depth;
}

// The surface at a pixel: distance and normal. Gloss: 0 = no reflections, 4 = as sharp as it gets, see Shine.hlsl.
float4 SurfaceAt(uint2 id, out float gloss)
{
    float4 g = Surface[id]; float l = length(g.yzw);
#ifdef NO_RAYS
    gloss = 0; // the game draws its own reflections
#else
    gloss = g.x > 0 && sky.w > 0 ? max(l - 1, 0) : 0;
#endif
    g.yzw /= max(l, 1e-4);
    return g;
}
float4 SurfaceAt(uint2 id) { float gloss; return SurfaceAt(id, gloss); }

// The game's highlights follow a power of the angle: 128 * gloss.
float Power(float gloss) { return max(gloss * 128, 1); }
float3 ReflectAround(float3 view, float3 n, float power, inout uint s)
{
    float c = pow(1 - Rand(s) * 0.97, 1 / (power + 2)), q = sqrt(max(0, 1 - c * c)), a = Rand(s) * 6.2831853;
    float3 t = normalize(cross(abs(n.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0), n)), b = cross(n, t);
    float3 d = reflect(view, n * c + (t * cos(a) + b * sin(a)) * q);
    float below = dot(d, n);
    return normalize(below < 0.01 ? d - n * (2 * below - 0.02) : d);
}
// What a mirror shows of a glowing thing is its own brightness. The blurrier the reflection, the more it is lighting, which has the boost.
float ShineBoost(Hit h, float power) { return lerp(Boost(h), max(1, h.strength), saturate(power / 128)); }

// ---- Aiming at glowing things ----
// A small glowing thing is hit by few of the rays that leave a surface in random directions, which made its light grainy and restless. So every
// pixel also aims one ray at one of the spots in the list, picked by how much it gives here. Close by, chance does better, because a thing
// there fills much of the view. AimShare says how much of the light at a distance is aimed for; hits by chance count for the rest.
groupshared float4 places[16]; groupshared float spotWeight[kSpots]; groupshared float spotSum[64];
// For a block of 8x8 pixels: how much could each spot give here at most? Every pixel then picks from that.
void WeighSpots(uint2 block, uint me)
{
    if (me < 16) { uint2 id = block * 8 + uint2(me & 3, me >> 2) * 2 + 1; float d = id.x < width && id.y < height ? Surface[id].x : 0; places[me] = float4(d > 0 ? WorldAt(id, d) : 0, d); }
    GroupMemoryBarrierWithGroupSync();
    float3 lo = 1e9, hi = -1e9;
    for (uint k = 0; k < 16; k++) if (places[k].w > 0) { lo = min(lo, places[k].xyz); hi = max(hi, places[k].xyz); }
    float sum = 0;
    for (uint i = me * 8; i < me * 8 + 8; i++)
    {
        float w = 0;
        if (i < (uint)sky.z && lo.x <= hi.x)
        {
            Spot o = Spots[i]; float3 d = o.at - clamp(o.at, lo, hi); float dd = dot(d, d), x = dd / (o.range * o.range), dist = sqrt(dd);
            if (x < 1)
            {
                float facing = max(0.1, saturate(0.3 - dot(o.normal, normalize(o.at - (lo + hi) * 0.5 + 1e-4))) + (1 - length(o.normal)) * 0.25);
                float3 c = o.light * ((o.indoors & 1) ? 1 : exp(-water.rgb * max(0, dist - right.w)));
                w = max(c.r, max(c.g, c.b)) * facing * (1 - x) * (1 - x) / (dd + o.size * o.size + 0.1);
            }
        }
        spotWeight[i] = w; sum += w;
    }
    spotSum[me] = sum;
    GroupMemoryBarrierWithGroupSync();
}
float3 AimedLight(float3 p, float3 n, inout uint s)
{
    float total = 0; for (uint k = 0; k < 64; k++) total += spotSum[k];
    if (total <= 0) return 0;
    static const uint tries = 4;
    float all = 0, far = 0; float3 best = 0, dir = 0;
    for (uint t = 0; t < tries; t++)
    {
        float u = Rand(s) * total; uint b = 0; while (b < 63 && u >= spotSum[b]) u -= spotSum[b++];
        uint i = b * 8; while (i < b * 8 + 7 && u >= spotWeight[i]) u -= spotWeight[i++];
        float chance = spotWeight[i] / total; if (chance <= 0) continue;
        Spot o = PointOf(i, Rand(s)); float3 d; float dist;
        // SpotLight gives an average over all directions; a surface gets four times that, less when the light grazes it.
        float3 c = SpotLight(o, p, 0, d, dist) * (4 * saturate(dot(n, d)) * AimShare(dist));
        if (!(o.indoors & 1)) c *= Through(p, d, dist);
        float w = max(c.r, max(c.g, c.b)); if (w <= 0) continue;
        float3 unit = c / w; w /= chance; all += w;
        if (Rand(s) * all < w) { best = unit; dir = d; far = dist; }
    }
    float3 l = best * (all / tries); l *= min(1, brightest / max(Bright(l), 1e-6));
    return Bright(l) > 1e-5 && Clear(p, dir, PointReach(far)) ? l : 0;
}


void Feed(float3 p, float3 n, float outside, inout uint s)
{
    for (int k = 0; k < 2; k++)
    {
        float3 light = DirectLight(p, n, outside, s, false), dir = Around(n, s);
        Hit h = Trace(p, dir, 2, reach.y);
        float3 next = p + dir * h.dist + h.normal * 0.01;
#ifdef NO_RAYS
        float3 around = Surroundings(p, dir, 1); light += h.dist < 0 ? around : around * (1 - h.clear); // light from open water and the sky, as in Gather
#endif
        if (h.dist >= 0) light += (h.glow * Boost(h) + h.albedo * CachedLight(next, h.normal, s)) * h.clear;
        Remember(p, n, light, s);
        if (h.dist < 0) return;
        p = next; n = h.normal; outside = Instances[h.instance].indoors ? 0 : 1;
    }
}

// Works this frame's new light into the cache, and forgets cells nobody has touched for a while.
[numthreads(64, 1, 1)]
void Settle(uint3 id : SV_DispatchThreadID)
{
    if (CacheKeys.Load(id.x * 4) == 0) return;
    uint4 sum = CacheSums.Load4(id.x * 16);
    uint2 v = CacheLight.Load2(id.x * 8);
    uint samples = v.y >> 16 & 0xff, age = v.y >> 24;
    if (sum.w == 0)
    {
        if ((frame & 3) == 0) age++;
        if (age >= 120) { CacheKeys.Store(id.x * 4, 0); CacheLight.Store2(id.x * 8, 0); return; }
    }
    else
    {
        float3 old = float3(f16tof32(v.x & 0xffff), f16tof32(v.x >> 16), f16tof32(v.y & 0xffff)), now = sum.rgb / (kFixed * sum.w);
        float share = max((float)sum.w / (samples + sum.w), 0.004);
        float3 c = lerp(old, now, share);
        samples = min(samples + sum.w, (uint)memory.w); age = 0;
        v.x = f32tof16(c.r) | f32tof16(c.g) << 16; v.y = f32tof16(c.b);
        CacheSums.Store4(id.x * 16, 0);
    }
    CacheLight.Store2(id.x * 8, uint2(v.x, (v.y & 0xffff) | samples << 16 | age << 24));
}

// Highlights follow the game's own formula. It multiplies by the brightness of the lamp as well, with odd weights of its own.
float Weight(float3 lamp) { return dot(lamp, float3(0.039682, 0.458022, 0.006097)); }
// Where the light of a point in the picture starts. Ground near the camera is drawn with its real depth (Relief.cs), but rays only know the flat one. In a crack the point lies below that, and everything would be dark. So its light starts at the flat ground above it.
// And walls of rooms stick out through a ship's hull by a hand: the picture leaves their backs out, rays met them, and the hull had black smears there (KI-40). So light starts past the back of anything solid that is this close.
// The game also bends some solid things while it draws them: trunks and stems sway. Rays know them at rest, so a point of the picture can lie inside its own thing, or behind it if it is thin, and was black there.
// Such things (256 in Material.ground) are left whole: past their back, or past their front and then their back.
float3 Lifted(float3 p, float3 n, float far)
{
    bool deep = (flags & 128) && far <= 36, backs = far < 80; if (!deep && !backs) return p; float up = 0, free = 0; // free: as far as it is certain that this is outside
#ifndef NO_RAYS
    [loop] for (int k = 0; k < 3; k++)
    {
        RayDesc r; r.Origin = p + n * up; r.Direction = n; r.TMin = 0; r.TMax = 0.35 - up; RayQuery<RAY_FLAG_FORCE_OPAQUE | RAY_FLAG_SKIP_PROCEDURAL_PRIMITIVES> q; q.TraceRayInline(Scene, RAY_FLAG_NONE, 1, r); q.Proceed();
        if (q.CommittedStatus() != COMMITTED_TRIANGLE_HIT) break; Geometry g; Material m = Lookup(q.CommittedInstanceID(), q.CommittedGeometryIndex(), g); if (m.ground & 3) { if (deep) free = up + q.CommittedRayT() + 0.004; break; }
        if (backs && (m.ground & 256)) { up += q.CommittedRayT() + 0.004; if (!q.CommittedTriangleFrontFace()) free = up; if (up > 0.34) break; continue; }
        if (!backs || q.CommittedTriangleFrontFace() || m.cutoff > 0 || (m.ground & 80)) break; up += q.CommittedRayT() + 0.004; free = up; if (up > 0.34) break;
    }
#endif
    return p + n * free;
}
// For tests (check > 0): how far does a ray along the view go, compared with what the game drew?
[numthreads(8, 8, 1)]
void Compare(uint2 id : SV_DispatchThreadID)
{
    if (id.x >= width || id.y >= height) return;
    float gloss; float4 g = SurfaceAt(id, gloss);
    float3 view = WorldAt(id, 1) - eye.xyz;
    Hit h = Trace(eye.xyz, normalize(view), 0.1, 300);
    Out[id] = float4(h.dist < 0 ? -1 : h.dist / length(view), g.x, h.instance, g.x);
}
#ifdef NO_RAYS
// The mode Voxel: one bounce, the rest from the light cache. The game draws its own lamps, sun and reflections. A ray that meets nothing brings the light of the open water or the sky, so corners and caves get less of it; the game's even light is off for that (Illumination.Adjust).
[numthreads(8, 8, 1)]
void Gather(uint2 id : SV_DispatchThreadID, uint2 block : SV_GroupID, uint me : SV_GroupIndex)
{
    WeighSpots(block, me);
    if (id.x >= width || id.y >= height) return;
    float gloss; float4 g = SurfaceAt(id, gloss);
    if (g.x <= 0) { Work[kRaw][id] = 0; return; }
    uint s = id.x + id.y * width;
    s = Next(s) + frame;
    s = Next(s);
    float3 n = g.yzw, start = Lifted(WorldAt(id, g.x), n, g.x) + n * (0.01 + g.x * 0.002);
    float3 sum = 0;
    int count = max(1, (int)rays);
    for (int i = 0; i < count; i++)
    {
        float3 dir = Around(n, s);
        float3 from = start, around = Surroundings(start, dir, 1); float before; Hit h = TraceWet(from, dir, 1, reach.x, before);
        if (h.dist < 0) { sum += around; continue; }
        float3 at = from + dir * h.dist + h.normal * 0.01;
        float3 l = (h.glow * Boost(h) * (before > 0 ? 1 : ByChance(h)) + h.albedo * CachedLight(at, h.normal, s)) * h.clear;
        // A quarter of the pixels follow the light further and feed the cache.
        if (i == 0 && ((id.x & 1) + (id.y & 1) * 2) == (frame & 3)) Feed(at, h.normal, Instances[h.instance].indoors ? 0 : 1, s);
        sum += l * min(1, brightest / max(Bright(l), 1e-6)) + around * (1 - h.clear);
    }
    Work[kRaw][id] = float4(Sane(sum / count + AimedLight(start, n, s)), 0);
}
#endif

#include "soft.hlsli"
// ---- Path tracing ----
// Every surface gets its light from whole paths, lamps and the sun included, without the light memory and the game's own lighting.
// Every ray that a shader casts in another place of its text is another copy of the whole traversal and of all that follows a hit, and points that are at different places cannot work together. So the light at a point, the paths and the
// reflections go round one loop: a point whose path has ended starts its next one at once, instead of waiting for its neighbours.
float Most(float3 c) { return max(c.r, max(c.g, c.b)); }
struct Lit { float3 sun, sunFrom, sunTo; float wide; float3 lamp, lampFrom, lampTo; float lampFar; }; // what the sun and one lamp would give if nothing were in the way, and the rays that find out
Lit Wanted(float3 p, float3 n, float outside, inout uint s, bool sun, float3 thin)
{
    Lit l = (Lit)0; float through = Most(thin);
    if (sun && any(sunColor.rgb > 0))
    {
        float down = -dot(SunTo(p), n);
        if (down > 0)
        {
            float3 c = SunHas(p) * SunLeft(p) * down;
            if (Most(c) > 0.002) { l.sun = c; l.sunFrom = p; l.sunTo = SunWay(p, float2(Rand(s), Rand(s))); l.wide = 0.125; }
        }
        else if (down < 0 && through > 0)
        {
            float3 c = SunHas(p) * SunLeft(p) * thin * -down;
            if (Most(c) > 0.002) { l.sun = c; l.sunFrom = Behind(p, n); l.sunTo = SunWay(p, frac(p.xz * 37.7 + frame * float2(0.7548777, 0.5698403))); l.wide = 0.25; }
        }
    }
    float total = 0, picked = 0, far = 0; float3 best = 0, dir = 0;
    for (uint i = 0; i < (uint)sunDir.w; i++)
    {
        float3 at = Lamps[i].at; float range = Lamps[i].range, outer = Lamps[i].outer; Lamp f = (Lamp)0; f.range = range;
        if (outer <= -1.5) { float3 box = Lamps[i].dir; if (any(box > 0)) { float3 r; r.x = Rand(s); r.y = Rand(s); r.z = Rand(s); at += (r * 2 - 1) * box; } }
        float3 d = at - p; float dd = dot(d, d), a = LampFade(f, dd); if (a <= 0) continue;
        float dist = sqrt(dd); d /= max(dist, 1e-4); float facing = dot(d, n); a *= facing > 0 ? facing : -facing * through; if (a <= 0) continue;
        if (outer > -1.5) a *= smoothstep(outer, Lamps[i].inner, -dot(d, Lamps[i].dir));
        float3 c = Lamps[i].color * a; float w = Most(c); if (w <= 1e-5) continue;
        total += w; if (Rand(s) * total < w) { picked = w; best = c; dir = d; far = dist; }
    }
    if (picked > 0)
    {
        if (outside > 0) best *= Through(p, dir, far);
        bool back = dot(dir, n) < 0; if (back) best *= thin / max(through, 1e-6);
        l.lamp = best * (total / picked); l.lampFrom = back ? Behind(p, n) : p; l.lampTo = dir; l.lampFar = max(0.002, far - 0.3);
    }
    return l;
}
// The way to the sun in one or two parts, see SunBlocked.
static const float kSunFar = 200;
float SunUp(float3 p, float3 to) { return p.y < sunFade.w && to.y > 0.02 && any(abs(sunWet.xyz - sunDir.xyz) > 1e-4) ? (sunFade.w - p.y) / to.y : kSunFar; }
float3 LightAt(float3 p, float3 n, float outside, inout uint s, bool sun, float3 thin)
{
    Lit l = Wanted(p, n, outside, s, sun, thin); float3 sum = 0;
    float up = SunUp(l.sunFrom, l.sunTo); uint part = any(l.sun > 0) ? 0 : 2;
    [loop] for (int k = 0; k < 3; k++)
    {
        if (part == 2 && !any(l.lamp > 0)) break;
        bool open = Clear(part == 0 ? l.sunFrom : part == 1 ? l.sunFrom + l.sunTo * up : l.lampFrom, part == 0 ? l.sunTo : part == 1 ? -sunDir.xyz : l.lampTo, part == 0 ? min(up, kSunFar) : part == 1 ? kSunFar - up : l.lampFar);
        if (part == 2) { if (open) sum += l.lamp; break; }
        if (open && part == 0 && up < kSunFar) { part = 1; continue; }
        if (open) sum += l.sun * Ripple(p, ripple.z, l.wide);
        part = 2;
    }
    return sum;
}
// What a point adds by aiming at a glowing thing, if nothing is in the way: see AimedLight.
float3 Aimed(float3 p, float3 n, inout uint s, out float3 dir, out float far)
{
    dir = 0; far = 0; float total = 0; for (uint k = 0; k < 64; k++) total += spotSum[k];
    if (total <= 0) return 0;
    static const uint tries = 4; float all = 0; float3 best = 0;
    [loop] for (uint t = 0; t < tries; t++)
    {
        float u = Rand(s) * total; uint b = 0; while (b < 63 && u >= spotSum[b]) u -= spotSum[b++];
        uint i = b * 8; while (i < b * 8 + 7 && u >= spotWeight[i]) u -= spotWeight[i++];
        float chance = spotWeight[i] / total; if (chance <= 0) continue;
        Spot o = PointOf(i, Rand(s)); float3 d; float dist;
        float3 c = SpotLight(o, p, 0, d, dist) * (4 * saturate(dot(n, d)) * AimShare(dist));
        if (!(o.indoors & 1)) c *= Through(p, d, dist);
        float w = Most(c); if (w <= 0) continue;
        float3 unit = c / w; w /= chance; all += w;
        if (Rand(s) * all < w) { best = unit; dir = d; far = dist; }
    }
    float3 l = best * (all / tries); l *= min(1, brightest / max(Bright(l), 1e-6));
    return Bright(l) > 1e-5 ? l : 0;
}

static const int kUsual = 4; // bounces that High has
[numthreads(8, 8, 1)]
void Paths(uint2 id : SV_DispatchThreadID, uint2 block : SV_GroupID, uint me : SV_GroupIndex)
{
    WeighSpots(block, me);
    if (id.x >= width || id.y >= height) return;
    float gloss; float4 g = SurfaceAt(id, gloss);
    if (g.x <= 0) { Work[kRaw][id] = 0; Work[kShineRaw][id] = 0; Work[kStraightRaw][id] = 0; Work[kSun][id] = 0; return; }
    uint s = id.x + id.y * width; s = Next(s) + frame; s = Next(s);
    float3 n = g.yzw, there = WorldAt(id, g.x), start = Lifted(there, n, g.x) + n * (0.01 + g.x * 0.002), view = normalize(WorldAt(id, 1) - eye.xyz), straight = 0, sum = 0, shine = 0;
    float outside = eye.y < sunFade.w ? 1 : 0, far = 0; // lamps seen by surfaces under water lose light to it
    // Through leaves and skin comes light from the other side. One path does for both sides: it starts on either by chance, more often where more light is to be expected from.
    int count = max(1, (int)rays); Back back = BehindAt(there, start, n, view, s); bool soft = any(back.share > 0); float most = Most(back.share), chance = soft ? clamp(most / (1 + most), 0.25, 0.75) : 0;
    float power = Power(gloss); uint probe = flags >> 17 & 7; // TRIAL(T-162) only to measure, for wet:ground. 1: no mirror, 2: mirror to the first hit, 3: from the second hit on from the memory, 4: no highlights

    // The path being followed. first: how bright glowing things look at its first hit, see ShineBoost; 0 = it gathers light.
    int job = 0, k = 0; uint phase = 0; // 0 = light at the start, 1 = the same behind a leaf, 2 = a ray of a path
    float3 p = start, dir = 0, got = 0, carry = 1, weight = 1, around = 0, way = 1; float before = 0; bool known = false, mirror = false;
    // What a mirror shows is lit by small glowing things too, and rays that leave it by chance hardly ever find those. So it aims at them as well, as every point of the picture does.
    // The list is weighed for places around the picture's point, so this fades out for what is mirrored from further away.
    float aim = 0;
    // With fewer bounces than usual the last hit takes all of its light from the memory, with every further bounce in it. Where that knows nothing or would show its cells (mirrors, corners, leaves), the path goes on.
    bool recalls = false; int furthest = max(bounces, kUsual);
    [loop] while (true)
    {
        float3 at = start, facing = n, thin = 0; float out_ = outside; bool sun = false, ends = false;
        if (phase == 1) { at = back.p; facing = back.n; sun = true; }
        else if (phase == 2)
        {
            float reachNow = k == 0 ? reach.x : reach.y, up = -1;
            if (before > 0) reachNow = min(reachNow - before, 25); // the part after the sea's surface, see TraceWet
            else
            {
                up = dir.y > 0.02 ? (sunFade.w - p.y) / dir.y : -1;
                if (((uint)sunColor.w & 8192) || up <= 0 || up > min(reachNow, 80) || 1 - dir.y * dir.y < kAir * kAir) up = -1;
            }
            Hit h = Trace(p, dir, k == 0 ? (mirror ? 0.3 : 1) : 2, up > 0 ? up : reachNow);
            bool hit = h.dist >= 0;
            if (!known && (!hit || up > 0 || any(h.clear < 1))) { around = Surroundings(p, dir, mirror && k == 0 ? power : 1); known = true; }
            if (!hit && up > 0) { way = Through(p, dir, up); p += dir * up; p.y = sunFade.w - 0.001; dir.y = -dir.y; before = up; continue; }
            if (mirror && k == 0) { far = hit ? before + h.dist : 300; aim = smoothstep(10, 5, far); }
            if (!hit) { got += carry * around; ends = true; }
            else
            {
                float3 clear_ = h.clear * way; got += carry * around * (1 - clear_); carry *= clear_;
                p += dir * h.dist + h.normal * 0.01;
                got += carry * h.glow * (k > 0 ? Boost(h) * (mirror && k == 1 ? 1 - aim * (1 - ByChance(h)) : 1) : mirror ? ShineBoost(h, power) : Boost(h) * (before > 0 ? 1 : ByChance(h)));
                carry *= h.albedo; at = p; recalls = (furthest > bounces && k + 1 >= bounces || probe == 3 && mirror && k > 0) && !(mirror && k == 0) && !any(h.thin > 0) && h.dist > CellSize(p) && Known(p, h.normal); facing = h.normal; thin = h.thin; out_ = Instances[h.instance].indoors ? 0 : 1; sun = true;
            }
        }
        if (!ends)
        {
            if (phase == 2 && recalls) { got += carry * CachedLight(at, facing, s); ends = true; }
        }
        if (!ends)
        {
            float3 l = LightAt(at, facing, out_, s, sun, thin);
            if (phase == 0) { straight += l; if (soft) { phase = 1; continue; } }
            else if (phase == 1) straight += l * back.share;
            else
            {
                if (mirror && k == 0 && aim > 0) { float3 to; float away; float3 a = Aimed(at, facing, s, to, away); if (any(a > 0) && Clear(at, to, PointReach(away))) l += a * aim; }
                got += carry * l; if (probe == 2 && mirror) ends = true; float keep = min(0.95, Most(carry) * 2);
                if (k > 0) { if (Rand(s) >= keep) ends = true; else carry /= keep; }
                if (!ends) { dir = Around(facing, s); if (++k >= furthest) ends = true; before = 0; way = 1; known = false; }
            }
        }
        if (phase == 2)
        {
            if (!ends) continue;
            if (mirror) { shine = got; break; }
            got *= weight; sum += got * min(1, brightest / max(Bright(got), 1e-6)); job++;
        }
        // The next one: light gathered from all around, then what the surface mirrors.
        if (job >= count) { if (gloss <= 0 || probe == 1) break; mirror = true; dir = ReflectAround(view, n, power, s); p = start; }
        else
        {
            if (phase == 2) { phase = 0; continue; }
            bool other = soft && Rand(s) < chance; p = other ? back.p : start; dir = Around(other ? back.n : n, s); weight = other ? back.share / chance : soft ? 1 / (1 - chance) : 1;
        }
        phase = 2; k = 0; got = 0; carry = 1; before = 0; way = 1; known = false;
    }

    // Everything that only asks whether something is in the way of the point itself: its highlights, the glowing things it aims at, and the sun.
    float3 lightTo[4], light[4]; float lightFar[4]; // 0 = highlight of the sun, 1 = of a lamp, 2 and 3 = aimed at a glowing thing, from here and from behind a leaf
    light[0] = light[1] = light[3] = 0; lightTo[0] = lightTo[1] = lightTo[3] = 0; lightFar[0] = lightFar[1] = lightFar[3] = 0;
    if (gloss > 0 && probe != 4)
    {
        float down = -dot(SunTo(start), n);
        if (down > 0 && any(sunColor.rgb > 0))
        {
            float3 c = SunHas(start) * Weight(sunColor.rgb) * SunLeft(start) * down * pow(saturate(dot(n, normalize(-SunTo(start) - view))), power);
            if (Most(c) > 0.002) { light[0] = c; lightTo[0] = SunWay(start, float2(Rand(s), Rand(s))); }
        }
        float total = 0, picked = 0, away = 0; float3 best = 0, to = 0;
        for (uint i = 0; i < (uint)sunDir.w; i++)
        {
            Lamp l = Lamps[i]; float3 d = LampAt(l, s) - start; float dd = dot(d, d);
            float a = LampFade(l, dd); if (a <= 0) continue;
            float dist = sqrt(dd); d /= max(dist, 1e-4); a *= saturate(dot(d, n)) * pow(saturate(dot(n, normalize(d - view))), power);
            if (l.outer > -1.5) a *= smoothstep(l.outer, l.inner, -dot(d, l.dir));
            float3 c = l.color * a * Weight(l.color); float w = Most(c); if (w <= 1e-5) continue;
            total += w; if (Rand(s) * total < w) { picked = w; best = c; to = d; away = dist; }
        }
        if (picked > 0) { light[1] = best * (outside > 0 ? Through(start, to, away) : 1) * (total / picked); lightTo[1] = to; lightFar[1] = max(0.002, away - 0.3); }
    }
    light[2] = Aimed(start, n, s, lightTo[2], lightFar[2]); lightFar[2] = PointReach(lightFar[2]);
    if (soft) { light[3] = Aimed(back.p, back.n, s, lightTo[3], lightFar[3]); lightFar[3] = PointReach(lightFar[3]); }
    // The sun itself: its light as if nothing were in the way, and apart from that how far away something is that is. The places on the sun are spread evenly over time, from another start in every point.
    float sunDown = -dot(SunTo(start), n), sunWay; float3 sunHere = sunDown > 0 ? SunHas(start) * SunLeft(start) * sunDown : 0, sunTo = 0; uint px = id.x * 1973 + id.y * 9277; Next(px); float2 r0 = float2(Rand(px), Rand(px)); bool sunny = Most(sunHere) > 0.002;
    // A side that faces away does not know whether the sun gets here. Counted as "nothing in the way", it lit the bumps beside it in closed caves (KI-83).
    sunWay = sunny ? kOpen : -1;
    if (sunny) sunTo = SunWay(start, frac(r0 + (frame & 1023) * float2(0.7548777, 0.5698403)));
    uint which = 0; float upHere = 0; float3 glints = 0; bool second = false;
    [loop] while (which < 5)
    {
        float3 o = which == 3 ? back.p : start, d; float len;
        if (which == 0 || which == 4)
        {
            if (which == 0 ? !any(light[0] > 0) : !sunny) { which++; continue; }
            d = which == 0 ? lightTo[0] : sunTo; upHere = SunUp(start, d); len = min(upHere, kSunFar); if (second) { o += d * upHere; d = -sunDir.xyz; len = kSunFar - upHere; }
        }
        else { if (!any(light[which] > 0)) { which++; continue; } d = lightTo[which]; len = lightFar[which]; }
        float b = Blocked(o, d, len); bool open = b < 0;
        if (which == 0 || which == 4) { if (open && !second && upHere < kSunFar) { second = true; continue; } if (!open && which == 4) sunWay = second ? b + upHere : b; second = false; if (which == 4) break; }
        if (open) { if (which == 0) glints += light[0] * Ripple(start, ripple.z, 0.125); else if (which == 1) glints += light[1]; else sum += light[which] * (which == 3 ? back.share : 1) * count; }
        which++;
    }
    if (sunny) sunHere *= Ripple(start, ripple.z, g.x * 0.002); else sunHere = 0;
    if (gloss > 0) { shine += glints * (power + 4) / (32 * 3.14159265); shine *= min(1, brightest / max(Bright(shine), 1e-6)); }
    Work[kRaw][id] = float4(Sane(sum / count), 0);
    Work[kStraightRaw][id] = float4(Sane(straight / count), 1); // the sun from behind is in here and not with the sun below: whether this is a leaf is only known after some frames
    Work[kSun][id] = float4(Sane(sunHere), sunWay);
    Work[kShineRaw][id] = float4(Sane(shine), far);
}

// Finds a point of the world in the last frame's picture and blends what was there, leaving out other surfaces.
struct Then { float4 light, shine, spread, straight, vis; float sum, off; };
Then LookBack(float3 p, float z, float3 n, float alike)
{
    Then t = (Then)0;
    float depth = dot(p, prevZ.xyz);
    if (depth <= 0 || prevEye.w <= 0) return t;
    float2 at = float2(dot(p, prevX.xyz) / depth + prevX.w, dot(p, prevY.xyz) / depth + prevY.w) * float2(width, height) - waves.z;
    int2 c = floor(at); float2 f = at - c;
    float asked = 0; for (int k = 0; k < 4; k++)
    {
        int2 o = int2(k & 1, k >> 1), q = c + o;
        if (any(q < 0) || q.x >= (int)width || q.y >= (int)height) continue;
        float4 h = SHAPE(kThen)[q];
        if (h.x <= 0 || abs(h.x - z) > 0.03 * z + 0.02 || dot(h.yzw, n) < alike) continue;
        float w = (o.x ? f.x : 1 - f.x) * (o.y ? f.y : 1 - f.y);
#ifdef NO_RAYS
        t.light += LIGHT(kThen)[q] * w; t.spread += SPREAD(kThen)[q] * w; t.sum += w; t.off += abs(h.x - z) * w;
#else
        t.light += LIGHT(kThen)[q] * w; t.shine += SHINE(kThen)[q] * w; t.spread += SPREAD(kThen)[q] * w; t.straight += STRAIGHT(kThen)[q] * w; float4 seen = VIS(kThen)[q]; if (seen.y > 0) { t.vis += seen * w; asked += w; } t.sum += w; t.off += abs(h.x - z) * w;
#endif
    }
    if (t.sum > 0.01) { t.light /= t.sum; t.shine /= t.sum; t.spread /= t.sum; t.straight /= t.sum; t.vis /= max(asked, 1e-6); t.off /= t.sum; }
    return t;
}

[numthreads(8, 8, 1)]
void Temporal(uint2 id : SV_DispatchThreadID)
{
    if (id.x >= width || id.y >= height) return;
    float gloss; float4 g = SurfaceAt(id, gloss);
    SHAPE(kNow)[id] = g;
    if (g.x <= 0) { LIGHT(kNow)[id] = 0; STRAIGHT(kNow)[id] = 0; VIS(kNow)[id] = 0; SHINE(kNow)[id] = 0; SPREAD(kNow)[id] = 0; Work[kSmooth][id] = 0; Work[kShineSmooth][id] = 0; return; }
    float3 light = Work[kRaw][id].rgb, world = WorldAt(id, g.x), p = world - prevEye.xyz;
    float z = dot(p, prevZ.xyz);
    Then t = LookBack(p, z, g.yzw, 0.8);
    // Things that move along with the camera, like the inside of a vehicle, are where they were on screen.
    // Whichever place fits the distance clearly better wins; the world standing still is the usual case.
    bool along = false;
    if (prevEye.w > 0)
    {
        float4 h = SHAPE(kThen)[id];
        if (h.x > 0 && abs(h.x - g.x) < 0.03 * g.x + 0.02 && dot(h.yzw, g.yzw) > 0.8 && (t.sum <= 0.01 || abs(h.x - g.x) * 2 + 0.0005 * g.x < t.off))
        { t.light = LIGHT(kThen)[id]; t.shine = SHINE(kThen)[id]; t.spread = SPREAD(kThen)[id]; t.straight = STRAIGHT(kThen)[id]; t.vis = VIS(kThen)[id]; t.sum = 1; along = true; }
    }
    float4 spread; float frames = 1;
    float b = Bright(light);
    spread.xy = float2(b, b * b);
    if (t.sum > 0.01)
    {
        frames = min(t.light.a + 1, memory.x);
        light = lerp(t.light.rgb, light, 1 / frames);
        spread.xy = lerp(t.spread.xy, spread.xy, 1 / frames);
    }
    if (Broken(float4(light, 0)) || Broken(float4(spread.xy, 0, 0))) { light = 0; spread.xy = 0; frames = 1; }
    // For ray reconstruction the light keeps its grain, but not the points that are far brighter than what is usual here: the network takes those for real things when the picture moves.
    float3 give = light;
    if (waves.w > 0)
    {
        if (frames < 6)
        {
            // Just came into view: nothing to remember, so ask the neighbours.
            float4 near = float4(light, 1) * 0.04; float bb = spread.y * 0.04;
            for (int y3 = -3; y3 <= 3; y3++) for (int x3 = -3; x3 <= 3; x3++)
            {
                int2 q = int2(id) + int2(x3, y3) * 2; if (any(q < 0) || q.x >= (int)width || q.y >= (int)height) continue; float4 h = SurfaceAt(q); if (h.x <= 0) continue;
                float w = pow(saturate(dot(g.yzw, h.yzw)), 16) * exp(-abs(dot(WorldAt(q, h.x) - world, g.yzw)) / (0.01 * g.x + 0.01)); float3 c = Work[kRaw][q].rgb; near += float4(c, 1) * w; float e = Bright(c); bb += e * e * w;
            }
            light = lerp(near.rgb / near.a, light, frames / 6); spread.xy = lerp(float2(Bright(near.rgb / near.a), bb / near.a), spread.xy, frames / 6);
        }
        float3 fresh = Work[kRaw][id].rgb; float cap = spread.x + 2 * sqrt(max(0, spread.y - spread.x * spread.x)) + 1e-4; give = fresh * min(1, cap / max(Bright(fresh), 1e-6));
    }
    LIGHT(kNow)[id] = float4(light, frames);
#ifndef NO_RAYS
    float4 straight = Work[kStraightRaw][id];
    if (straight.a > 0)
    {
        // What was here before only counts as far as the neighbours still see it, or a passing headlight leaves its light behind.
        float3 mean = 0, sq = 0; float cnt = 0;
        for (int y = -2; y <= 2; y++) for (int x = -2; x <= 2; x++)
        {
            int2 q = clamp(int2(id) + int2(x, y), 0, int2(width, height) - 1);
            if (Surface[q].x <= 0) continue;
            float3 c = Work[kStraightRaw][q].rgb; mean += c; sq += c * c; cnt++;
        }
        mean /= max(cnt, 1); float3 dev = sqrt(max(0, sq / max(cnt, 1) - mean * mean)) * 1.5 + mean * 0.05;
        if (t.sum > 0.01 && t.straight.a > 0)
        {
            straight.a = min(t.straight.a + 1, memory.y);
            straight.rgb = lerp(clamp(t.straight.rgb, mean - dev, mean + dev), straight.rgb, 1 / straight.a);
        }
    }
    straight = Sane(straight); STRAIGHT(kNow)[id] = straight;
    // The sun's shadow. Its soft edge and new things fading in are made by chance, so it is gathered over time; where all neighbours agree, it follows at once.
    if (straight.a > 0 && Work[kSun][id].a >= 0)
    {
        float block = Work[kSun][id].a; float4 vis = float4(block >= kOpen * 0.99 ? 1 : 0, 1, block >= kOpen * 0.99 ? 0 : block, 0);
        if (t.sum > 0.01 && t.vis.y > 0 && (reach.z > 0 || reach.w > 0) && !(flags & 4))
        {
            float mean = 0, cnt = 0; for (int y = -3; y <= 3; y++) for (int x = -3; x <= 3; x++) { int2 q = int2(id) + int2(x, y) * 2; if (any(q < 0) || q.x >= (int)width || q.y >= (int)height || Surface[q].x <= 0 || Work[kSun][q].a < 0) continue; mean += Work[kSun][q].a >= kOpen * 0.99 ? 1 : 0; cnt++; }
            mean /= max(cnt, 1); float dev = sqrt(max(0, mean - mean * mean)) * 1.5 + 0.12;
            float old = t.vis.y >= 1 ? t.vis.x : vis.x; vis.y = min(t.vis.y + 1, 16); vis.z = vis.x > 0 ? t.vis.z : t.vis.z > 0 ? lerp(t.vis.z, vis.z, 0.2) : vis.z;
            vis.x = lerp(clamp(old, mean - dev, mean + dev), vis.x, 1 / vis.y);
        }
        VIS(kNow)[id] = Sane(vis);
    }
    else VIS(kNow)[id] = 0;
#endif
    // How grainy is it still? Unknown for new pixels, so assume very.
    float grain = max(0, spread.y - spread.x * spread.x) / frames;
    if (frames < 4) grain = max(grain, spread.y + 1e-4);
    Work[kSmooth][id] = float4(give, grain);

    spread.zw = 0;
#ifdef NO_RAYS
    SPREAD(kNow)[id] = spread;
#else
    float4 shine = 0; float shineGrain = 0; float3 giveShine = 0;
    if (gloss > 0)
    {
        shine = Work[kShineRaw][id];
        // A mirror image moves as if the thing behind the glass were real, so look for it there. Blurry reflections stay with the surface.
        if (gloss > 0.4 && !along)
        {
            float3 v = world - eye.xyz; float d = length(v);
            Then m = LookBack(p + v / d * shine.a, z, g.yzw, 0.9);
            if (m.sum > 0.01) { t.shine = m.shine; t.spread.zw = m.spread.zw; t.sum = 1; }
        }
        // History may not stray far from what the neighbours see now, or passing things leave trails.
        float3 mean = 0, sq = 0; float cnt = 0, beside = 0; bool calm = (flags & 1024) && (!(flags & 4) || waves.w > 0);
        for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++) if (x || y) beside = max(beside, Bright(Work[kShineRaw][clamp(int2(id) + int2(x, y), 0, int2(width, height) - 1)].rgb));
        // A point that is far brighter than all around it is a sparkle on a bump, not something mirrored.
        if (calm) { shine.rgb *= min(1, (beside * 2 + 0.02) / max(Bright(shine.rgb), 1e-5)); }
        for (int y2 = -1; y2 <= 1; y2++) for (int x2 = -1; x2 <= 1; x2++)
        {
            int2 q = clamp(int2(id) + int2(x2, y2), 0, int2(width, height) - 1);
            float3 c = x2 || y2 ? Work[kShineRaw][q].rgb : shine.rgb; mean += c; sq += c * c; cnt++;
        }
        mean /= cnt; float3 dev = sqrt(max(0, sq / cnt - mean * mean)) * 3 + mean * 0.1;
        float sb = Bright(shine.rgb), sframes = 1; giveShine = shine.rgb;
        spread.zw = float2(sb, sb * sb);
        if (t.sum > 0.01 && t.shine.a > 0)
        {
            sframes = min(t.shine.a + 1, memory.z);
            shine.rgb = lerp(clamp(t.shine.rgb, mean - dev, mean + dev), shine.rgb, 1 / sframes);
            spread.zw = lerp(t.spread.zw, spread.zw, 1 / sframes);
        }
        shine.a = sframes;
        shineGrain = max(0, spread.w - spread.z * spread.z) / sframes;
        if (sframes < 4) shineGrain = max(shineGrain, spread.w + 1e-4);
        if (waves.w > 0) { float cap = spread.z + 2 * sqrt(max(0, spread.w - spread.z * spread.z)) + 1e-4; giveShine *= min(1, cap / max(sb, 1e-6)); }
    }
    shine = Sane(shine); if (Broken(spread)) spread = 0;
    SHINE(kNow)[id] = shine;
    SPREAD(kNow)[id] = spread;
    Work[kShineSmooth][id] = float4(waves.w > 0 && gloss > 0 ? Sane(float4(giveShine, 0)).rgb : shine.rgb, shineGrain);
#endif
}

// Share of the sun at a pixel, blended with its neighbours over as much ground as the shadow's edge is wide there. Hard edges stay hard.
float SunSeen(uint2 id, float4 g)
{
    float4 v = VIS(kNow)[id]; if (g.x <= 0 || reach.z <= 0 && reach.w <= 0 || (flags & 4)) return v.x;
    float3 p = WorldAt(id, g.x); float block = 0, n = 0;
    for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++) { int2 q = clamp(int2(id) + int2(x, y) * 3, 0, int2(width, height) - 1); float b = VIS(kNow)[q].z; if (b > 0 && abs(Surface[q].x - g.x) < 0.1 * g.x) { block += b; n++; } }
    if (n <= 0) return v.x;
    float pixel = length(right.xyz) / width * g.x, wide = clamp(SunWide(p) * (block / n) * 0.6 / max(pixel, 1e-5), 0, 8); if (wide < 0.5) return v.x;
    float stride = max(wide * 0.5, 1), sum = 0, all = 0, flat = 1 / (0.005 * g.x + 0.01 + wide * pixel * 0.05); uint px = id.x * 7919 + id.y * 104729 + frame * 31; Next(px); float a = Rand(px) * 6.2831853; float2 c = float2(cos(a), sin(a));
    for (int j = -2; j <= 2; j++) for (int i = -2; i <= 2; i++)
    {
        float2 o = float2(i * c.x - j * c.y, i * c.y + j * c.x) * stride; int2 q = int2(round(float2(id) + o)); if (any(q < 0) || q.x >= (int)width || q.y >= (int)height) continue;
        float4 h = SurfaceAt(q); if (h.x <= 0) continue; float4 u = VIS(kNow)[q]; if (u.y <= 0) continue;
        float w = exp(-dot(o, o) / (wide * wide + 0.5)) * pow(saturate(dot(g.yzw, h.yzw)), 8) * exp(-abs(dot(WorldAt(q, h.x) - p, g.yzw)) * flat); sum += u.x * w; all += w;
    }
    return all > 1e-4 ? sum / all : v.x;
}

[numthreads(8, 8, 1)]
void Smooth(uint2 id : SV_DispatchThreadID)
{
    if (id.x >= width || id.y >= height) return;
    float gloss; float4 g = SurfaceAt(id, gloss), here = Work[readFrom][id];
#ifdef NO_RAYS
    float4 shineHere = 0;
#else
    float4 shineHere = Work[SHINEOF(readFrom)][id];
#endif
    float4 result = 0, shine = 0;
    if (flags & 4) { result = here; shine = shineHere; }
    else if (g.x > 0)
    {
        // Grain measured from a few pixels, because a single one is unreliable.
        float2 grain = 0; float gw = 0;
        for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++)
        {
            int2 q = clamp(int2(id) + int2(x, y), 0, int2(width, height) - 1);
            float w = (2 - abs(x)) * (2 - abs(y));
            grain += float2(Work[readFrom][q].a, gloss > 0 ? Work[SHINEOF(readFrom)][q].a : 0) * w; gw += w;
        }
        grain = max(grain / gw, 0);
        float b = Bright(here.rgb), sb = Bright(shineHere.rgb), power = lerp(32, 400, saturate(gloss));
        float3 p = WorldAt(id, g.x);
        float flat = 1 / (0.005 * g.x * stepSize + 0.01);
        float3 sum = 0, shineSum = 0; float2 sumGrain = 0, all = 0;
        static const float kernel[3] = { 0.375, 0.25, 0.0625 };
        for (int j = -2; j <= 2; j++) for (int i = -2; i <= 2; i++)
        {
            int2 q = int2(id) + int2(i, j) * int(stepSize);
            if (any(q < 0) || q.x >= (int)width || q.y >= (int)height) continue;
            float hisGloss; float4 h = SurfaceAt(q, hisGloss);
            if (h.x <= 0) continue;
            float same = saturate(dot(g.yzw, h.yzw)), base = kernel[abs(i)] * kernel[abs(j)], apart = abs(dot(WorldAt(q, h.x) - p, g.yzw)) * flat;
            float4 c = Work[readFrom][q];
            // The grain of both pixels counts. With only this one's, calm dark pixels turn away grainy bright ones, and light gets lost.
            float w = base * pow(same, 32) * exp(-apart - abs(Bright(c.rgb) - b) / (4 * sqrt(grain.x + max(c.a, 0)) + 1e-5));
            sum += c.rgb * w; sumGrain.x += c.a * w * w; all.x += w;
            if (gloss <= 0 || hisGloss <= 0) continue;
            c = Work[SHINEOF(readFrom)][q];
            w = base * pow(same, power) * exp(-apart - abs(hisGloss - gloss) * 8 - abs(Bright(c.rgb) - sb) / (3 * sqrt(grain.y + max(c.a, 0)) + 1e-5));
            shineSum += c.rgb * w; sumGrain.y += c.a * w * w; all.y += w;
        }
        result = all.x > 1e-6 ? float4(sum / all.x, sumGrain.x / (all.x * all.x)) : here;
        shine = all.y > 1e-6 ? float4(shineSum / all.y, sumGrain.y / (all.y * all.y)) : shineHere;
    }
#ifdef NO_RAYS
    if (stepSize == 1) LIGHT(kNow)[id].rgb = result.rgb; // next frame builds on the slightly smoothed light
    if (last) { result.rgb *= strength.x; if (g.x > 0) result.rgb += Hint(WorldAt(id, g.x), Bright(result.rgb)); Out[id] = float4(result.rgb, g.x); ShineOut[id] = 0; }
    else Work[writeTo][id] = result;
#else
    if (stepSize == 1 && waves.w <= 0) { LIGHT(kNow)[id].rgb = result.rgb; if (gloss < 0.5) SHINE(kNow)[id].rgb = shine.rgb; } // next frame builds on the slightly smoothed light
    if (last)
    {
        float4 straight = STRAIGHT(kNow)[id];
        if (g.x > 0 && straight.a > 0 && !(flags & 4))
        {
            // Only the grain between direct neighbours.
            float3 p = WorldAt(id, g.x), sum = 0; float all = 0;
            for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++)
            {
                int2 q = clamp(int2(id) + int2(x, y), 0, int2(width, height) - 1);
                float4 h = SurfaceAt(q); if (h.x <= 0) continue;
                float w = (2 - abs(x)) * (2 - abs(y)) * pow(saturate(dot(g.yzw, h.yzw)), 32) * exp(-abs(dot(WorldAt(q, h.x) - p, g.yzw)) / (0.005 * g.x + 0.01));
                sum += STRAIGHT(kNow)[q].rgb * w; all += w;
            }
            if (all > 0) straight.rgb = sum / all;
        }
        result.rgb = result.rgb * strength.x + (straight.rgb + Work[kSun][id].rgb * SunSeen(id, g)) * strength.y; if (g.x > 0) result.rgb += Hint(WorldAt(id, g.x), Bright(result.rgb));
        shine.rgb *= strength.z;
    }
    if (last) { Out[id] = float4(result.rgb, waves.w > 0 ? Work[kShineRaw][id].a : g.x); ShineOut[id] = float4(shine.rgb, gloss); }
    else { Work[writeTo][id] = result; Work[SHINEOF(writeTo)][id] = shine; }
#endif
}

// The slow, nearly correct answer to compare the light with: whole light paths, no cache, no limits, no smoothing, added up while the camera stands still.
// bounces = pictures added so far; 0 starts again. Work[4] holds the sum. With check = 1 it reports which material each ray found glowing instead.
[numthreads(8, 8, 1)]
void Reference(uint2 id : SV_DispatchThreadID)
{
    if (id.x >= width || id.y >= height) return;
    float gloss; float4 g = SurfaceAt(id, gloss);
    if (g.x <= 0) { Out[id] = 0; ShineOut[id] = 0; return; }
    uint s = id.x + id.y * width;
    s = Next(s) + (uint)bounces * 9781 + 77;
    s = Next(s);
    float3 n0 = g.yzw, start = WorldAt(id, g.x) + n0 * (0.01 + g.x * 0.002), sum = 0;
    int count = max(1, (int)rays);
    for (int i = 0; i < count; i++)
    {
        float3 p = start, n = n0, carry = 1;
        for (int k = 0; k < 16; k++)
        {
            float3 dir = Around(n, s);
            Hit h = Trace(p, dir, k == 0 ? 1 : 2, 300);
            if (check > 0) { Out[id] = h.dist < 0 ? float4(0, -1, 0, g.x) : float4(Bright(h.glow * Boost(h) * h.clear), h.material, h.dist, g.x); return; }
            if (h.dist < 0) break;
            p += dir * h.dist + h.normal * 0.01; n = h.normal;
            carry *= h.clear;
            sum += carry * h.glow * Boost(h);
            carry *= h.albedo;
            sum += carry * DirectLight(p, n, Instances[h.instance].indoors ? 0 : 1, s);
            float keep = min(0.95, max(carry.r, max(carry.g, carry.b)) * 2);
            if (k > 1) { if (Rand(s) >= keep) break; carry /= keep; }
        }
    }
    float4 all = (bounces > 0 ? Work[4][id] : 0) + float4(sum, count);
    Work[4][id] = all;
    Out[id] = float4(all.rgb / all.a, g.x);

    float4 shine = 0;
    if (gloss > 0)
    {
        float power = Power(gloss);
        float3 dir = ReflectAround(normalize(WorldAt(id, 1) - eye.xyz), n0, power, s), around = Surroundings(start, dir, power), p = start, carry = 1;
        for (int k = 0; k < 16; k++)
        {
            Hit h = Trace(p, dir, k == 0 ? 0.3 : 2, 300);
            if (h.dist < 0) { shine.rgb += carry * around; break; }
            shine.rgb += carry * around * (1 - h.clear);
            carry *= h.clear; p += dir * h.dist + h.normal * 0.01;
            shine.rgb += carry * h.glow * (k == 0 ? ShineBoost(h, power) : Boost(h));
            carry *= h.albedo;
            shine.rgb += carry * DirectLight(p, h.normal, Instances[h.instance].indoors ? 0 : 1, s);
            float keep = min(0.95, max(carry.r, max(carry.g, carry.b)) * 2);
            if (k > 1) { if (Rand(s) >= keep) break; carry /= keep; }
            dir = Around(h.normal, s); around = 0;
        }
        shine.a = 1;
    }
    shine += bounces > 0 ? Work[8][id] : 0;
    Work[8][id] = shine;
    ShineOut[id] = float4(shine.rgb / max(shine.a, 1), gloss);
}
