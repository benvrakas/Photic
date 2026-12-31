// Light arriving at surfaces all around the camera, remembered in small cells. It gives every further bounce of light, also from things out of view.
// A hash table: a cell is a cube in the world plus the side the surface faces, so the two sides of a thin wall never mix.
// Half as many places with 8 to try leave no room for 2 to 44 % of the new cells, mostly 16 to 26 %, in a base and in the shallows. These: less than 0.4 %, in the same time.
static const uint kCells = 1u << 20, kTries = 16; // a cell that finds all its places taken is never remembered, and what looks it up gets one random ray instead: dark blocks full of sparks
static const float kFixed = 256, kMost = 256; // sums are whole numbers; the rounding is random, so faint light is not lost

float CellSize(float3 p) { return 0.25 * exp2(clamp(floor(log2(max(distance(p, eye.xyz), 0.01) / 8)), 0, 5)); }
uint Mix(uint a) { a ^= a >> 16; a *= 0x7feb352du; a ^= a >> 15; a *= 0x846ca68bu; return a ^ (a >> 16); }

uint2 CellKey(float3 p, float3 n)
{
    float size = CellSize(p);
    int3 c = floor((p + n * size * 0.1) / size);
    float3 a = abs(n);
    uint side = a.x > a.y && a.x > a.z ? (n.x > 0 ? 0 : 1) : a.y > a.z ? (n.y > 0 ? 2 : 3) : (n.z > 0 ? 4 : 5);
    side = side * 8 + (uint)round(log2(size * 4));
    uint h = Mix(c.x + Mix(c.y + Mix(c.z + Mix(side))));
    uint k = Mix(c.x * 73856093 ^ c.y * 19349663 ^ c.z * 83492791 ^ side * 2654435761u) | 1;
    return uint2(h & (kCells - 1), k);
}
int FindCell(uint2 key)
{
    for (uint i = 0; i < kTries; i++) { uint at = (key.x + i) & (kCells - 1); if (CacheKeys.Load(at * 4) == key.y) return at; }
    return -1;
}
int MakeCell(uint2 key)
{
    int found = FindCell(key);
    if (found >= 0) return found;
    for (uint i = 0; i < kTries; i++)
    {
        uint at = (key.x + i) & (kCells - 1), was;
        CacheKeys.InterlockedCompareExchange(at * 4, 0, key.y, was);
        if (was == 0 || was == key.y) return at;
    }
    return -1;
}
// Read with a random nudge along the surface, so the cells do not show.
// Whether anything is remembered there.
bool Known(float3 p, float3 n) { return FindCell(CellKey(p, n)) >= 0; }
float3 CachedLight(float3 p, float3 n, inout uint s)
{
    float3 j = float3(Rand(s), Rand(s), Rand(s)) - 0.5;
    int at = FindCell(CellKey(p + (j - n * dot(j, n)) * CellSize(p), n));
    if (at < 0) at = FindCell(CellKey(p, n)); // the nudge went past an edge, to a spot nobody has looked at
    if (at < 0) return 0;
    uint2 v = CacheLight.Load2(at * 8);
    return float3(f16tof32(v.x & 0xffff), f16tof32(v.x >> 16), f16tof32(v.y & 0xffff));
}
void Remember(float3 p, float3 n, float3 light, inout uint s)
{
    if (Broken(float4(light, 0))) return;
    int at = MakeCell(CellKey(p, n));
    if (at < 0) return;
    uint3 v = min(light, kMost) * kFixed + Rand(s);
    CacheSums.InterlockedAdd(at * 16, v.x); CacheSums.InterlockedAdd(at * 16 + 4, v.y); CacheSums.InterlockedAdd(at * 16 + 8, v.z);
    CacheSums.InterlockedAdd(at * 16 + 12, 1);
}

// Share of the sun that gets down to a point, the way the game works it out: along the slanted path through the water, and less coloured close to the eye.
float3 SunLeft(float3 p)
{
    if (p.y >= sunFade.w || sunDir.y >= -0.001) return p.y >= sunFade.w ? 1 : 0;
    float way = (sunFade.w - p.y) / -sunWet.y, least = min(sunFade.r, min(sunFade.g, sunFade.b));
    return exp(-way * lerp(sunFade.rgb, least, exp(-distance(p, eye.xyz) * water.w - way * eye.w)));
}

// How waves gather and spread the sun's light at a point under water, 1 on average. Made by Ripples.compute. wide: metres over which it is blended.
// Two maps: layers 0 to 3 are 64 m wide and fine, 4 to 7 wider and coarser. Where the fine one ends, the coarse one takes over bit by bit. Layer 8, 256 m wide, is the soft light of the long waves far down.
Texture2DArray<float> Ripples : register(t13);
// How much each map counts at a place, and where that is on them; z = points per metre of the coarse one. steep: how suddenly a map ends, 8 = over the last quarter of the way from its middle.
float3 NetShare(float2 at, float steep, out float2 near, out float2 far)
{
    near = (at - ripple.xy) / 64; far = (at - rippleFar.xy) / max(rippleFar.z, 1); float2 a = saturate(steep * (0.5 - abs(near))), b = saturate(steep * (0.5 - abs(far))); near += 0.5; far += 0.5;
    return float3(a.x * a.y, rippleFar.z > 0 ? (1 - a.x * a.y) * b.x * b.y : 0, 512 / max(rippleFar.z, 1));
}
float Net(float2 uv, float k, float first, float mip) { return lerp(Ripples.SampleLevel(Linear, float3(uv, first + floor(k)), mip), Ripples.SampleLevel(Linear, float3(uv, first + min(floor(k) + 1, 3)), mip), frac(k)); }
float Knots(float a) { return a > 1 ? 1 + (a - 1) / (1 + (a - 1) / 2.5) : a; } // the brightest knots of the net would only show as white
// amount below 0: the game's own picture instead, which lies in the first three layers (red, green, blue), repeats, and is the same at every depth.
float3 Ripple(float3 p, float amount, float wide)
{
    float deep = sunFade.w - p.y;
    if (amount < 0 && deep > 0)
    {
        float2 at = float2(dot(netX.xyz, p) + netX.w, dot(netY.xyz, p) + netY.w); float m = log2(max(wide * 512 * length(netX.xyz), 1));
        return float3(Ripples.SampleLevel(Linear, float3(at, 0), m), Ripples.SampleLevel(Linear, float3(at, 1), m), Ripples.SampleLevel(Linear, float3(at, 2), m));
    }
    if (amount <= 0 || deep <= 0 || sunDir.y > -0.05) return 1;
    float2 at = p.xz + sunWet.xz * (deep / sunWet.y), near, far; float3 share = NetShare(at, 8, near, far);
    float k = clamp(log(max(deep, 1e-3)) + 0.6, 0, 3), sum = 0;
    if (share.x > 0) sum += share.x * (Knots(Net(near, k, 0, log2(max(wide, 0.125) * 8))) - 1);
    if (share.y > 0) sum += share.y * (Knots(Net(far, k, 4, log2(max(wide * share.z, 1)))) - 1);
    sum *= amount * min(deep, 1) * exp(-max(deep - 20, 0) / (25 * rippleFar.w));
    if (netX.z > 0 && deep > 25) // where the net fades, the light of the long waves comes in
    {
        float2 low = (at - netX.xy) / 256, c = saturate(8 * (0.5 - abs(low))); if (c.x * c.y > 0) sum += (Ripples.SampleLevel(Linear, float3(low + 0.5, 8), log2(max(wide * 2, 1))) - 1) * c.x * c.y * netX.z * smoothstep(25, 50, deep) * exp(-max(deep - 50, 0) / (90 * rippleFar.w));
    }
    return max(0, 1 + sum);
}

// The same for beams in the water. Seen from the side, countless weak beams would blend into nothing. So every beam keeps the shape it has where the light is gathered best,
// from the surface down, and the strong ones count for more.
// Still 1 on average, also far away where the net is blended (mip: how much, 0 = points of 12.5 cm). The curve ends at 13: one spot where much light meets would stand in the water like a searchlight.
float Shafts(float b, float mip) { b *= b / (1 + 0.19 * exp2(-mip)); return b * (13 / (12 + b)); }
float Beams(float3 p, float amount, float wide)
{
    float deep = sunFade.w - p.y; if (amount <= 0 || deep <= 0 || sunDir.y > -0.05) return 1;
    float2 near, far; float3 share = NetShare(p.xz + sunWet.xz * (deep / sunWet.y), 4, near, far); float mip = log2(max(wide, 0.125) * 8), sum = 0;
    if (share.x > 0) sum += share.x * (Shafts(Ripples.SampleLevel(Linear, float3(near, 3), mip), mip) - 1);
    if (share.y > 0) { mip = log2(max(wide * share.z, 1)); sum += share.y * (Shafts(Ripples.SampleLevel(Linear, float3(far, 7), mip), mip + 3 - log2(share.z)) - 1); }
    return max(0, 1 + sum * amount * min(deep, 1) * exp(-max(deep - 25, 0) / 30));
}

// Fire has no surface that rays could hit. Its lamp shines from anywhere in the flames, not from one point in their middle.
float3 LampAt(Lamp l, inout uint s) { if (l.outer > -1.5 || !any(l.dir > 0)) return l.at; float3 r; r.x = Rand(s); r.y = Rand(s); r.z = Rand(s); return l.at + (r * 2 - 1) * l.dir; }

// How much of a lamp's light is left at a distance; 0 = out of reach. The game's own lamps end abruptly at their range, which shows as a hard circle on dark walls. With path
// tracing (range below 0) it runs out smoothly instead, over one and a half times the range, and is the same close by.
float LampFade(Lamp l, float dd)
{
    float x = dd / (l.range * l.range), y = x / 2.25;
    if (l.range < 0) return y >= 1 ? 0 : (1 - y * y) * (1 - y * y) / (1 + 25 * x);
    return saturate((1 - x) * 5) / (1 + 25 * x);
}

// Direct light from the sun and one lamp, picked by how much it would add here.
// The other side of a leaf, where the light that comes through it starts.
float3 Behind(float3 p, float3 n) { return p - n * (0.03 + 0.005 * distance(p, eye.xyz)); }
// net: with the net of light the waves throw. What goes into the light memory comes without it: whoever shows a place puts it on top there, sharp. With it in the memory too it counted twice, and a place that only a ray sees was too bright in the net's lines and too dark between them.
float3 DirectLight(float3 p, float3 n, float outside, inout uint s, bool net = true)
{
    float3 sum = 0;
    float down = -dot(SunTo(p), n);
    if (down > 0 && any(sunColor.rgb > 0))
    {
        float3 c = SunHas(p) * SunLeft(p) * down;
        if (max(c.r, max(c.g, c.b)) > 0.002 && SunClear(p, SunWay(p, float2(Rand(s), Rand(s))))) sum += net ? c * Ripple(p, ripple.z, 0.125) : c;
    }
    float total = 0, picked = 0, far = 0; float3 best = 0, dir = 0;
    for (uint i = 0; i < (uint)sunDir.w; i++)
    {
        Lamp l = Lamps[i];
        float3 d = LampAt(l, s) - p; float dd = dot(d, d);
        float a = LampFade(l, dd); if (a <= 0) continue;
        float dist = sqrt(dd); d /= max(dist, 1e-4); a *= saturate(dot(d, n)); if (a <= 0) continue;
        if (l.outer > -1.5) a *= smoothstep(l.outer, l.inner, -dot(d, l.dir));
        float3 c = l.color * a; float w = max(c.r, max(c.g, c.b));
        if (w <= 1e-5) continue;
        total += w;
        if (Rand(s) * total < w) { picked = w; best = c * (outside > 0 ? Through(p, d, dist) : 1); dir = d; far = dist; }
    }
    // Stops short of the lamp, because many sit inside their own housing.
    if (picked > 0)
    {
        if (Clear(p, dir, max(0.002, far - 0.3))) sum += best * (total / picked);
    }
    return sum;
}
