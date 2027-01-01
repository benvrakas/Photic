// Light and fog in open water. Four steps, in this order:
// 1. LightGrid: light that bounced off things and light of glowing things further away, at points in the water around the camera.
// 2. LightFog:  what the lamps, the sun, glowing things nearby and that light do at every point of a grid shaped like the camera's view.
// 3. AddUp:     adds the fog up from front to back, with the game's own formula and the water of every point.
// 4. Fit:       the same fog as a table of directions, for the game's own see-through shaders.
#include "scene.hlsli"
#include "cache.hlsli"
#include "glowlist.hlsli"

cbuffer Volume : register(b2)
{
    uint4 vGrid;       // cells of the fog across, down, deep; frame number
    float4 vDepth;     // nearest and farthest distance; how many times wider than the picture; 1 = there is a last frame
    float4 vFog;       // strength of lamps; of the traced light; the game's phase g; the game's density scale (goes up above water)
    float4 vAmbient;   // the game's even light
    float4 vSun;       // colour and strength of the sun in the fog
    float4 vAir;       // clear metres behind the water line when looking down from above; density (1 = as the game); the game's sun fading; switches: 1 = shadows, 2 = lamps, 4 = traced light
    float4 vWater[3];  // corner of each level in the world, w = size of a cell
    float4 vLight[3];
    int4 vMoved[3];    // cells the light grid moved since last frame; w = 1 when the level is new
    float4 vFit;       // cells along a side, distance at which the table is exact, number of glowing spots, number of dust clouds
    float4 vTune;      // updates remembered by the fog and by the light grid; how bright the water scatters; strength of the water's own light
    float4 vCloud[384]; // clouds of dust, smoke or gas, three each: middle, size; share of light they take per metre in the middle, two numbers of their own for the shape, age in seconds; colour
    int4 vSilt;        // silt.hlsl: lowest cell of the box; w: 0 = none, 1 = there is one, + 2 = no silt anywhere near: only the ground is kept up to date, + 4 = tests: it rises as it once did, + 8 = first step after a rest
    int4 vSiltWas;     // the same one step ago
    float4 vSiltStep;  // seconds; how much moving water lifts; seconds the dust stays up in caves and in the open
    float4 vSiltMore;  // strength of the whirls; time; strength of the large, slow eddies; how strong wisps and banks are, below 0; above 0: 1 + that, and the ground never runs out (only to measure what that saves)
    float4 vMovers[48]; // what stirs up the water, three each: place, size; speed, how loose the ground is; dust thrown in; the first one's third also has, each 0 to 1 or more: y how much silt takes on the colour of the ground, z billows, w fine detail; y, z, w of the thirds from the second mover on: bursts, see Burst()
    float4 vAsk[64]  ; // places whose light is asked for; w = 1 when used
    float4 vSiltLook;  // the most light silt may take per metre; behind the lamps in their list: how many that changed since the last frame, and how many as those were; how thick silt is, below 0 = the light does not forget
    int4 vSediment;    // lowest metre of the map of loose sediment; w = 1 when there is one
    int4 vFar, vFarWas; float4 vOther; // y of the last: how much the way down through the water colours sunlight in it, 1 = as in the game, 0 = only as much as the fog is thick; z, w: haze that thickens towards the edge of the loaded world, see Haze(); x: how much of the water of other regions one sees from here, 1 = all of it as it is, 0 = the water at the eye everywhere, as the original has it; vFar: lowest cell of the coarse silt around the box, now and one step ago; w = 1 when it holds something
    float4 vHull[3];     // from the world to the base or ship the eye is in
    float4 vRooms;       // how many boxes of air it has, 0 = the eye is in none; share of light the air in them takes per metre; z: in the lava zones, how much of the light of lava, plants and lamps without a beam does not show in the water, 0 to 1; w: how many flooded boxes follow those of air, + share of light their murk takes per metre
    float4 vRoom[128];   // two each: lowest and highest corner, in the hull's own space (Rooms.cs)
    uint4 vBare;         // x, y: one bit for each lamp, 1 = a light without a lamp (RayLamps.HasLamp); z: how strong the beams of those are, a float
    float4 vClear;       // clearer water around the eye: metres to where its edge begins, how wide the edge is, how thick the water in it is against the usual
    float4 vPuffs[24 * 5]; // clouds that are worked out anew for every picture, five each (Puffs.cs): see PuffAt()
};
static const uint kCube = 32;                 // cells along each side of a level. The three levels are stacked along z.

Texture3D<float4> WaterLoss : register(t0, space2);     // loss per metre, metres that are clear in the original
Texture3D<float4> WaterScatter : register(t1, space2);  // scatter per metre, share of the sun
Texture3D<float4> WaterGlow : register(t2, space2);     // the water's own light per metre
Texture3D<float4> GridLightOld : register(t3, space2);  // light from all around; share of rays that ended indoors
Texture3D<float4> GridTowardOld : register(t4, space2); // where most of it comes from; share of the sky that is open
Texture3D<float4> GridLight : register(t5, space2);
Texture3D<float4> GridToward : register(t6, space2);
Texture3D<float4> LitOld : register(t7, space2);
Texture3D<float4> SeenOld : register(t8, space2);
Texture3D<float4> SumLightIn : register(t9, space2);
Texture3D<float4> SumThroughIn : register(t10, space2);
Texture3D<float4> StainOld : register(t11, space2);
RWTexture3D<float4> OutLight : register(u0, space2);
RWTexture3D<float4> OutToward : register(u1, space2);
RWTexture3D<float4> Lit : register(u2, space2);         // light of lamps and glow turned towards the eye, number of updates
RWTexture3D<float4> Seen : register(u3, space2);        // share of the sun, share of the sky
RWTexture3D<float4> SumLight : register(u4, space2);    // twice as deep: behind the totals, what the sun adds in each slice, for the beams (VolumeFog.shader)
RWTexture3D<float4> SumThrough : register(u5, space2);
RWTexture2D<float4> FitLoss : register(u6, space2);
RWTexture2D<float4> FitGlow : register(u7, space2);
RWTexture3D<float4> LightHere : register(u8, space2);  // for dust and bubbles: light at this place turned towards the eye; 0 = inside a base
Texture3D<float4> Silt : register(t13, space2);       // how the water in the box flows, and the dust in it
Texture3D<float2> SiltFar : register(t14, space2);    // silt further away, in cells of 2.5 m: light taken per metre; how much of it is under a roof
Texture3D<uint> Sediment : register(t15, space2);     // how much loose sediment lies in a metre of the world, four metres above each other in one number
Texture3D<float4> SiltTint : register(t16, space2);   // the colour of the silt in the cells of SiltFar; w = 1 where it is known, 0 (and black) elsewhere.
Texture3D<float4> SiltGround : register(t17, space2); // the colour of dust from the ground, in cells of 4 m of the box of Sediment; w as above
RWTexture3D<float4> Stain : register(u9, space2);      // clouds in the water: colour times light they take per metre; that light
SamplerState Edge : register(s1);                       // smooth, clamped

float Bright(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }
float SliceDepth(float k) { return vDepth.x * pow(vDepth.y / vDepth.x, k / vGrid.z); }
float DepthSlice(float d) { return log(max(d, vDepth.x) / vDepth.x) / log(vDepth.y / vDepth.x) * vGrid.z; }
// The grid is wider than the picture, because it is one frame old when it is used and the camera may have turned.
float3 ViewRay(float2 uv) { uv = (uv - 0.5) * vDepth.z + 0.5; return corner.xyz + right.xyz * uv.x + down.xyz * uv.y; }
float3 CellAt(float3 f) { return eye.xyz + ViewRay(f.xy / vGrid.xy) * SliceDepth(f.z); }

// Each level blends into the next near its edge, so no line shows.
float LevelWeight(float3 p, float4 level) { float3 u = abs((p - level.xyz) / (level.w * kCube) - 0.5) * 2; return saturate((1 - max(u.x, max(u.y, u.z))) * 5); }
float3 InLevel(float3 p, float4 level, uint i)
{
    float3 u = clamp((p - level.xyz) / level.w, 0.5, kCube - 0.5);
    return float3(u.xy, u.z + i * kCube) / float3(kCube, kCube, kCube * 3);
}
struct Water { float4 loss, scatter; float3 glow, down; float thick; }; // down: loss per metre for sunlight on its way down to here; thick: how thick it is compared with the game's
static const float Grains = 0.002; // what beams light up in a metre of clear water, on top of the game's own scatter: that is 0 in the Lost River, and a headlight had no beam there
// Light lost, as in exp(-this), on the first d metres from the eye to the haze that hides where the loaded world ends: none up to vOther.z, then faster and faster. WaterGrid.hlsl goes on with it behind the grid.
float Haze(float d) { d = max(d - vOther.z, 0); return vOther.w * d * d * d; }
// How many metres of the usual water the first d metres from the eye are worth. Around the eye it may be clearer: a share of the usual, then a rise without a corner anywhere (its sum is what counts here), then all of it.
float Foggy(float d) { float x = (d - vClear.x) / vClear.y, t = saturate(x); return vClear.z * d + (1 - vClear.z) * vClear.y * (t * t * t * t * (t * t - 3 * t + 2.5) + max(x - 1, 0)); }
float HazeUp(float y) { return 1 - smoothstep(0.25, 0.5, y); } // y: how steeply the view goes up. None from 30 degrees on: there one looks out through the surface, and that ends nowhere
// Rooms with air. Where a view passes through them, in metres from the eye: boxes that touch count as one, or the walls between them would hold water.
static float2 dryWays[6]; static uint dryCount = 0;
void FindDry(float3 dir)
{
    dryCount = 0; float3 o, d; for (uint a = 0; a < 3; a++) { o[a] = dot(vHull[a], float4(eye.xyz, 1)); d[a] = dot(vHull[a].xyz, dir); }
    d = select(abs(d) < 1e-6, 1e-6, d);
    for (uint i = 0; i < (uint)vRooms.x; i++)
    {
        float3 a = (vRoom[i * 2].xyz - o) / d, b = (vRoom[i * 2 + 1].xyz - o) / d, lo = min(a, b), hi = max(a, b); float2 way = float2(max(max(lo.x, lo.y), max(lo.z, 0)), min(hi.x, min(hi.y, hi.z))); if (way.y <= way.x) continue;
        for (uint k = 0; k < dryCount;) { if (dryWays[k].x < way.y + 0.3 && way.x < dryWays[k].y + 0.3) { way = float2(min(way.x, dryWays[k].x), max(way.y, dryWays[k].y)); dryCount--; dryWays[k] = dryWays[dryCount]; k = 0; } else k++; }
        if (dryCount < 6) { dryWays[dryCount] = way; dryCount++; }
    }
}
float DryIn(float from, float to) { float sum = 0; for (uint k = 0; k < dryCount; k++) sum += max(min(to, dryWays[k].y) - max(from, dryWays[k].x), 0); return min(sum, to - from); }
bool InRoom(float3 p) { float3 q; for (uint a = 0; a < 3; a++) q[a] = dot(vHull[a], float4(p, 1)); for (uint i = 0; i < (uint)vRooms.x; i++) if (all(q > vRoom[i * 2].xyz) && all(q < vRoom[i * 2 + 1].xyz)) return true; return false; }
bool InMurk(float3 p) { float3 q; for (uint a = 0; a < 3; a++) q[a] = dot(vHull[a], float4(p, 1)); uint first = (uint)vRooms.x; for (uint i = first; i < first + (uint)vRooms.w; i++) if (all(q > vRoom[i * 2].xyz) && all(q < vRoom[i * 2 + 1].xyz)) return true; return false; }
// Light that a white grain would show at a place in a room, in units of surfaces.
float3 RoomLight(float3 p, float4 lit, float sun) { return SunHas(p) * SunLeft(p) * sun * 0.35 + lit.rgb * 0.16; }
Water WaterAt(float3 p)
{
    Water w = (Water)0; float left = 1, level = 0;
    for (uint i = 0; i < 3 && left > 0.001; i++)
    {
        float k = i == 2 ? left : left * LevelWeight(p, vWater[i]);
        if (k <= 0) continue;
        float3 u = InLevel(p, vWater[i], i);
        w.loss += k * WaterLoss.SampleLevel(Edge, u, 0); w.scatter += k * WaterScatter.SampleLevel(Edge, u, 0); float4 own = WaterGlow.SampleLevel(Edge, u, 0); w.glow += k * own.rgb; level += k * own.a;
        left -= k;
    }
    float dense = vFog.w * vAir.y; w.thick = vAir.y * level;
    w.down = w.loss.rgb * lerp(dense, vFog.w / max(level, 0.05), vOther.y); // level: how thick the water of this region was made (RegionFog.cs)
    w.loss.rgb *= dense; w.scatter.rgb *= dense * vTune.z; w.glow *= vAir.y * vTune.w;
    return w;
}
// Points inside a base see a bright room. They must not light the water on the other side of the wall, so they are left out.
void LightAt(float3 p, out float3 light, out float3 toward, out float sky, out float outside)
{
    float3 l = 0, t = 0; float o = 0, u = 0, all = 0, left = 1;
    for (uint i = 0; i < 3 && left > 0.001; i++)
    {
        float k = i == 2 ? left : left * LevelWeight(p, vLight[i]);
        if (k <= 0) continue;
        left -= k;
        float3 f = clamp((p - vLight[i].xyz) / vLight[i].w, 0.5, kCube - 0.5) - 0.5; int3 c = floor(f); f -= c;
        for (uint n = 0; n < 8; n++)
        {
            int3 q = int3(n & 1, n >> 1 & 1, n >> 2); int4 at = int4(min(c + q, (int)kCube - 1), 0); at.z += i * kCube;
            float3 b = select(q != 0, f, 1 - f); float4 a = GridLight.Load(at), d = GridToward.Load(at);
            float w = k * b.x * b.y * b.z * (saturate(3 - a.a * 5) + 0.0005);
            u += k * b.x * b.y * b.z * a.a;
            l += a.rgb * w; t += d.xyz * w; o += d.w * w; all += w;
        }
    }
    all = max(all, 1e-6); light = l / all; toward = t / all; sky = o / all; outside = saturate(3 - u * 5);
}

// Light the hit gives, and feeding the cache from there. With path tracing nobody else feeds it.
void Feed(float3 p, float3 n, float outside, inout uint s)
{
    for (int k = 0; k < 2; k++)
    {
        float3 light = DirectLight(p, n, outside, s, false), dir = Around(n, s);
        Hit h = Trace(p, dir, 2, reach.y);
        float3 next = p + dir * h.dist + h.normal * 0.01;
        if (h.dist >= 0) light += (h.glow * GlowBoost(h.dist * h.dist, h.nearby) * h.strength + h.albedo * CachedLight(next, h.normal, s)) * h.clear;
        Remember(p, n, light, s);
        if (h.dist < 0) return;
        p = next; n = h.normal; outside = Instances[h.instance].indoors ? 0 : 1;
    }
}
static const uint kGridRays = 4;
// Whether a ball reaches into the round cone that holds the picture, and 10 degrees more on all sides for quick turns.
bool InView(float3 at, float wide)
{
    float3 d = at - eye.xyz, middle = normalize(corner.xyz + (right.xyz + down.xyz) * 0.5); float far = length(d), edge = cos(min(acos(dot(normalize(corner.xyz), middle)) + 0.175, 1.57));
    return far < wide * 2 || dot(d, middle) > far * edge - wide;
}
[numthreads(4, 4, 4)]
void LightGrid(uint3 id : SV_DispatchThreadID, uint3 block : SV_GroupID)
{
    uint level = id.z / kCube; uint3 c = uint3(id.xy, id.z % kCube);
    int3 was = int3(c) + vMoved[level].xyz;
    bool known = vMoved[level].w == 0 && all(was >= 0) && all(was < (int)kCube);
    int4 at = int4(was.xy, was.z + level * kCube, 0);
    float4 a = known ? GridLightOld.Load(at) : 0, b = known ? GridTowardOld.Load(at) : 0;
    // A quarter of the points take their turn each frame, new ones always. While the light is steady, blocks the picture does not show take one turn in four: only the fog in view reads them.
    bool rests = ((uint)vAir.w & 8) && (block.x + block.y + block.z + (vGrid.w >> 2)) % 4 != 0 && !InView(vLight[level].xyz + ((block * 4 - uint3(0, 0, level * kCube)) + 2.0) * vLight[level].w, vLight[level].w * 3.5);
    rests = rests || ((uint)vAir.w & 32) && (block.x + block.y + block.z + (vGrid.w >> 2)) % 2 != 0; // at half the rate every second block, in turns
    if (known && (rests || ((id.x & 1) + (id.y & 1) * 2 + id.z + vGrid.w) % 4 != 0)) { OutLight[id] = a; OutToward[id] = b; return; }
    uint s = Mix(id.x + Mix(id.y + Mix(id.z + Mix(vGrid.w))));
    float3 p = vLight[level].xyz + (c + 0.5) * vLight[level].w;
    uint count = known ? kGridRays : kGridRays * 4;
    float3 light = 0, toward = 0; float inside = 0, sky = 0, up = 0;
    for (uint r = 0; r < count; r++)
    {
        float z = 1 - 2 * (r + Rand(s)) / count, t = Rand(s) * 6.2831853, q = sqrt(max(0, 1 - z * z)); // one ray per band, so no side is missed
        float3 dir = float3(q * cos(t), z, q * sin(t));
        Hit h = Trace(p, dir, 0.5, reach.x);
        if (dir.y > 0) { up += dir.y; if (h.dist < 0 || p.y + dir.y * h.dist > sunFade.w) sky += dir.y; }
        if (h.dist < 0) continue;
        float3 hit = p + dir * h.dist + h.normal * 0.01; bool indoors = Instances[h.instance].indoors;
        if (r == (vGrid.w >> 2) % count) Feed(hit, h.normal, indoors ? 0 : 1, s);
        // h.clear is not applied to things indoors, but the water is there when seen from outside.
        float3 l = h.albedo * CachedLight(hit, h.normal, s) * (indoors ? Through(p, dir, h.dist) : h.clear);
        l *= min(1, brightest / max(Bright(l), 1e-6));
        light += l; toward += dir * Bright(l); inside += indoors ? 1 : 0;
    }
    // Glowing things: each one's light is worked out, and rays towards a few of them, the brighter the likelier, tell how much is in view.
    const uint tries = known ? 2 : 6; float range = NearRange(p), total = 0; float3 pick[6]; float strength[6]; uint chosen[6], t; // pick: how much of a spot's light counts, over how likely it was to be chosen
    for (t = 0; t < tries; t++) { pick[t] = 0; strength[t] = 1; chosen[t] = 0; }
    for (uint i = 0; i < (uint)vFit.z; i++)
    {
        float3 d; float dist; float3 c = SpotLight(Spots[i], p, 0, d, dist);
        float share = 1 - NearShare(dist, range), all = max(c.r, max(c.g, c.b));
        if (all * share <= 1e-6) continue;
        float3 k = Through(p, d, dist) * share; c *= k; float w = max(c.r, max(c.g, c.b)); total += w;
        for (t = 0; t < tries; t++) if (Rand(s) * total < w) { pick[t] = k * all / max(w, 1e-9); strength[t] = all; chosen[t] = i; }
    }
    if (total > 1e-6) for (t = 0; t < tries; t++)
    {
        float3 d; float dist; float3 c = PointLight(chosen[t], p, 0, strength[t], s, d, dist);
        if (!any(c > 0) || !Clear(p, d, PointReach(dist))) continue;
        float3 l = c * pick[t] * total * count / tries; // the sums below are shared out over the rays
        light += l; toward += d * Bright(l);
    }
    if (Broken(float4(light, 0)) || Broken(float4(toward, 0))) { light = 0; toward = 0; }
    light /= count; inside /= count; sky = up > 0 ? sky / up : 1; toward /= max(count * Bright(light), 1e-5);
    float keep = known ? 1 - 1 / vTune.y : 0;
    // The direction counts by how bright its light was, or the average of many weak rays would drown the lamp.
    float now = Bright(light) * (1 - keep), before = Bright(a.rgb) * keep;
    OutLight[id] = lerp(float4(light, inside), a, keep);
    OutToward[id] = float4((toward * now + b.xyz * before) / max(now + before, 1e-6), lerp(sky, b.w, keep));
}

// The game's own curve. g is negative there, so water glows most when looking towards the light.
float Phase(float cosToLight) { float g = vFog.z; return (1 - g * g) / 12.5663706 * pow(max(1 + g * g + 2 * g * cosToLight, 1e-3), -1.5); }

// Dust that something kicked up. Each cloud is a ball with ragged edges, whose shape swirls slowly.
float Grain3(int3 c) { uint h = (uint)c.x * 1664525u + (uint)c.y * 22695477u + (uint)c.z * 2654435769u; h = (h ^ (h >> 16)) * 2246822519u; h ^= h >> 13; return (h & 0xffff) / 65535.0; }
float Smoke(float3 p)
{
    int3 c = floor(p); float3 f = p - c; f = f * f * (3 - 2 * f);
    float4 a = float4(Grain3(c), Grain3(c + int3(1, 0, 0)), Grain3(c + int3(0, 1, 0)), Grain3(c + int3(1, 1, 0))), b = float4(Grain3(c + int3(0, 0, 1)), Grain3(c + int3(1, 0, 1)), Grain3(c + int3(0, 1, 1)), Grain3(c + 1));
    a = lerp(a, b, f.z); a.xy = lerp(a.xy, a.zw, f.y); return lerp(a.x, a.y, f.x);
}
float CloudAt(uint i, float3 p)
{
    float4 a = vCloud[i * 3], b = vCloud[i * 3 + 1]; float3 u = (p - a.xyz) / a.w; float r = dot(u, u); if (r >= 1) return 0;
    if (b.y >= 2) // the trail of an animal: flat, and pulled out of the round by the water, or it would be a ball
    {
        float3 o = float3(u.x, u.y * 1.5, u.z) * 1.5 + b.yzy * 37; o.y -= b.w * 0.06; float3 bent = float3(Smoke(o), Smoke(o + 19.7), Smoke(o + 41.3)) - 0.5, v = float3(u.x, u.y * 1.6, u.z) * 1.25 + bent * 1.5; float k = Smoke(o * 1.9 + 5) * 0.6 + Smoke(o * 4.3 + 11) * 0.4;
        return b.x * saturate((1 - r) * 3) * smoothstep(0, 0.8, (1 - dot(v, v)) * (0.35 + 1.3 * k) - 0.1);
    }
    float3 q = u * 2.2 + b.yzy * 37 + float3(0, -b.w * 0.05, b.w * 0.03); float s = Smoke(q) * 0.6 + Smoke(q * 2.7 + 11) * 0.4; // the finer part gives the ragged edge
    return b.x * smoothstep(0, 0.75, (1 - r) * (0.35 + 1.3 * s) - 0.2);
}
static const int3 kSilt = int3(80, 80, 80); static const float kSiltCell = 0.5; static const float3 kSand = float3(0.62, 0.54, 0.42); // the colour is also in Sediment.cs
// Dust in the moving water of silt.hlsl, fading out towards the sides of its box. The cells are half a metre; the wisps in them are made here.
static const int3 kFar = int3(128, 64, 128); static const int kFarStep = 5; static const float kFarCell = kSiltCell * kFarStep;
// Silt that was left behind: the box forgets it, this does not.
float FarSilt(float3 p)
{
    if (vFar.w == 0) return 0; float3 size = kFar * kFarCell, u = p - vFar.xyz * kFarCell, side = min(u, size - u); float edge = saturate(min(side.x, min(side.y, side.z)) * 0.1 - 0.3); return edge <= 0 ? 0 : SiltFar.SampleLevel(Linear, p / size, 0).x * edge;
}
// Dust has the colour of the ground it came from (SiltKeep in silt.hlsl), and that of sand where nobody knows.
float3 SiltColor(float3 p)
{
    if (vMovers[2].y <= 0 || vFar.w == 0) return kSand; float4 t = SiltTint.SampleLevel(Linear, p / (kFar * kFarCell), 0); return lerp(kSand, t.rgb / max(t.w, 1e-3), saturate(t.w * 4) * vMovers[2].y);
}
bool NoSilt() { return (vSilt.w & 3) != 1; }
float Wisps() { return vSiltMore.w > 0 ? vSiltMore.w - 1 : -vSiltMore.w; }
// Banks some metres across that drift by, 0 to 1.
float Bank(float3 p) { float t = vSiltMore.y; return smoothstep(0.15, 0.85, Smoke(p * 0.45 + float3(t * 0.035, t * -0.012, t * 0.028) + 3)); }
// How the water flows there, and the silt in it.
float4 SiltFlow(float3 p)
{
    if (NoSilt()) return 0; float3 size = kSilt * kSiltCell, u = p - vSilt.xyz * kSiltCell, side = min(u, size - u); float edge = saturate(min(side.x, min(side.y, side.z)) * 0.5 - 0.3);
    float4 s = edge > 0 ? Silt.SampleLevel(Linear, p / size, 0) * edge : 0; if (edge < 1) s.w += FarSilt(p) * (1 - edge); s.w *= abs(vSiltLook.w); return s;
}
float PlainSilt(float3 p) { return SiltFlow(p).w; }
float Wisped(float3 p, float d)
{
    if (d < 0.002) return 0; float t = vSiltMore.y; float3 q = p * 1.5 + float3(t * 0.05, t * -0.03, t * 0.04);
    d = vSiltLook.x * (1 - exp(-d / vSiltLook.x)); // however much there is, some metres of sight remain
    // Fine wisps, and banks some metres across that drift by. They come after that limit, or a full cloud would be one even grey.
    float s = Smoke(q) * 0.6 + Smoke(q * 2.6 + 11 - t * 0.06) * 0.4, much = Wisps();
    return d * lerp(1, saturate(s * 2.4 - 0.45) * 1.35, min(0.75 * much, 1)) * max(0, 1 + (Bank(p) * 1.2 - 0.6) * much);
}
float SiltAt(float3 p) { return Wisped(p, PlainSilt(p)); }
// Round lumps, large and small.
float Lumps(float3 p) { return (1 - abs(2 * Smoke(p * 0.75) - 1)) * 0.55 + (1 - abs(2 * Smoke(p * 1.9 + 7) - 1)) * 0.3 + (1 - abs(2 * Smoke(p * 4.7 + 3) - 1)) * 0.15; }
// A cloud thrown up all at once: sand where an animal strikes the ground, or a burst of gas. Its shape grows with it: folds large and small push its edge out and in, so that it is ragged from the first moment and rolls outward,
// crisp at first and soft as it thins out. Five numbers of four: foot of the cloud on the ground, or the middle of gas, and how wide it is; how high against that, light taken per metre, how soft its edge is, its own number;
// the thing that left the ground there, how much sand runs off it; colour, how much light it gives off; age, width of what runs off, how much of the silt in the moving water it stands in for, 1 = on the ground.
float Folds(float3 p) { return abs(2 * Smoke(p) - 1); }
// TRIAL(T-165): folds finer than about three cells of the fog give way to their mean, and no edge is narrower than that, or the cells stand there as blocks. cells: how many of them go into a length of 1.
float Folds(float3 p, float cells) { float much = saturate(cells / 3 - 1); return much > 0 ? lerp(0.4, Folds(p), much) : 0.4; }
// How much light it takes there per metre. cell: metres that one cell of the fog is wide there; finer things than that would only flicker.
float PuffAt(uint i, float3 p, float cell, bool fine)
{
    float4 a = vPuffs[i * 5], b = vPuffs[i * 5 + 1], top = vPuffs[i * 5 + 2], more = vPuffs[i * 5 + 4]; float3 d = p - a.xyz; float r = dot(d, d) / (a.w * a.w), dense = 0, bold = min(vMovers[2].z, 1.3), soft = max(b.z + 0.6 * cell / a.w, 3.5 * cell / a.w), cells = 1 / max(cell, 1e-3);
    if (r < 3)
    {
        float3 u = d / (a.w * float3(1, b.x, 1)), q = u * 1.25 + b.w * float3(3.1, 1.7, 5.3); q.y -= more.x * 0.12; float3 bent = float3(Smoke(q), Smoke(q + 19.7), Smoke(q + 41.3)) - 0.5, v = u + bent * 0.75; if (more.w > 0 && v.y < 0) v.y *= 0.6;
        float n = Folds(u * 2.1 + bent * 0.6 + b.w * 7, cells * a.w / 2.1) * 0.55 + Folds(u * 4.6 + bent * 0.8 + b.w * 11, cells * a.w / 4.6) * 0.3 + (fine ? Folds(u * 9.5 + b.w * 13, cells * a.w / 9.5) * 0.15 : 0.06);
        dense = b.y * smoothstep(0, soft, (1 - length(v)) * 1.3 + (n - 0.42) * 1.1 * bold) * saturate(3 - r);
    }
    if (top.w > 0)
    {
        float3 way = top.xyz - a.xyz; float k = saturate(dot(d, way) / max(dot(way, way), 1e-4)); float3 off = d - way * k, bent = (Smoke(p * 0.55 + b.w * 5) - 0.5) * float3(1.2, 0.3, 1.2); float x = 1 - length(off - bent) / ((1.25 - 0.7 * k) * more.y);
        if (x > -0.4) dense = max(dense, top.w * (1 - 0.45 * k) * smoothstep(0, soft + 0.1, x * 1.2 + (Folds(p * 0.9 + b.w * 3 - float3(0, 0.5 * more.x, 0), cells / 0.9) * 0.6 + Folds(p * 2.2 + b.w * 9, cells / 2.2) * 0.4 - 0.45) * 1.1 * bold));
    }
    return dense;
}
// The clouds that a view from the eye may meet, one bit each.
uint PuffsOn(float3 dir)
{
    uint hits = 0; [loop] for (uint i = 0; i < 24; i++)
    {
        float4 a = vPuffs[i * 5], top = vPuffs[i * 5 + 2]; if (a.w <= 0) break; float reach = 1.75 * a.w; float3 at = a.xyz - eye.xyz; if (top.w > 0) { float3 way = top.xyz - a.xyz; at += way * 0.5; reach = max(reach, 2.5) + length(way) * 0.5; }
        float along = max(dot(at, dir), 0); at -= dir * along; if (dot(at, at) < reach * reach) hits |= 1u << i;
    }
    return hits;
}
// Silt as it is shown. While the water still shoots along, a cloud has a sharp, lumpy edge that is carried along by the flow; as it calms down, it turns into the soft one. Close to the eye, finer grain than the wisps.
float SiltShown(float3 p, float dist)
{
    float4 s = SiltFlow(p); if (s.w < 0.002) return 0; float d = Wisped(p, s.w), t = vSiltMore.y, strong = vMovers[2].z, fresh = smoothstep(0.25, 1.5, length(s.xyz) * max(strong, 1)) * saturate(strong), near = saturate((9 - dist) / 6) * vMovers[2].w;
    if (fresh > 0)
    {
        // Two sets of lumps in turns: each rides along for 0.8 s and is swapped while the other one shows, so that none is ever drawn out into streaks.
        float a = t / 0.8, b = a + 0.5, thick = abs(vSiltLook.w) / 1.2, full = vSiltLook.x * (1 - exp(-s.w / vSiltLook.x)), w = abs(2 * frac(a) - 1);
        float n = lerp(Lumps(p - s.xyz * ((frac(a) - 0.5) * 0.8) + (int)floor(a) % 32 * 7), Lumps(p - s.xyz * ((frac(b) - 0.5) * 0.8) + (int)floor(b) % 32 * 7 + 3), w);
        d = lerp(d, min(full * 0.55 + 0.3 * thick, vSiltLook.x) * smoothstep(0, 0.14, saturate(log2(full / thick) / 5.2 + 1) * 1.45 - 0.55 - (n * 1.05 - 0.55) * max(strong, 1)), fresh); // above 1: deeper folds, and they stay for longer
    }
    if (near > 0 && d > 0) d *= max(0, 1 + near * (clamp((Smoke(p * 5 + t * 0.1) * 0.55 + Smoke(p * 11 - t * 0.1) * 0.45) * 3.2 - 1, 0, 1.6) * 1.55 - 1));
    return d;
}
// How much of the sun gets through the silt itself to a place in it, above 1 at its lit side. On the whole a cloud stays about as bright as without.
float SiltSun(float3 p, float3 to, float dist) { return vMovers[2].z <= 0 ? 1 : lerp(1, 0.52 + exp(-0.72 * SiltShown(p + to * 0.45, max(dist, 9)) - 1.17 * PlainSilt(p + to * 1.2)), min(vMovers[2].z, 2)); }
// What a cloud leaves of a beam on its way to a place inside it. Most of the light a grain throws goes on forward, so a beam reaches further than sight.
float SiltBetween(float3 p, float3 dir, float dist, inout uint s)
{
    if (NoSilt()) return 1; float step = min(dist, 24) / 6, sum = 0, at = Rand(s); for (uint i = 0; i < 6; i++) sum += min(PlainSilt(p + dir * (i + at) * step), vSiltLook.x);
    return exp(-sum * step * 0.55);
}
// What a lamp gives at a place, without its shadow.
float LampHere(Lamp l, float3 p, float3 view)
{
    if (l.inner < -2.5) return 0; float3 d = l.at - p; float dd = dot(d, d), k = LampFade(l, dd); if (k <= 0) return 0; d /= max(sqrt(dd), 1e-4); if (l.outer > -1.5) k *= smoothstep(l.outer, l.inner, -dot(d, l.dir)); return k > 0 ? Bright(l.color) * k * Phase(dot(view, d)) : 0;
}
// Only a quarter of the fog's cells has work in a picture. The card runs them in teams of 32 that wait for their slowest member, so a team with a few busy ones takes as long as a full one.
// Each block of 256 therefore lists what has work first, and then its first members do it all. Every place keeps its own random numbers, so the result is the same as when each does its own.
groupshared uint todo[256], waiting;
uint3 Placed(uint3 block, uint k) { return block * uint3(8, 8, 4) + uint3(k & 7, k >> 3 & 7, k >> 6); }
// The block of 8 x 8 x 4 cells has four parts of 4 x 4 x 4, and each has these lists of its own.
groupshared uint nearCloud[4 * 4];
// One bit for every glowing spot that reaches this part.
groupshared uint near[4 * kSpots / 32];
groupshared float mostOf[256];
uint PartOf(uint3 id) { return (id.x >> 2 & 1) + (id.y >> 2 & 1) * 2; }
// What a cell remembers of the last frame, and how much of that still counts. changed: a lamp moved here.
void FogBefore(uint3 id, float3 centre, uint on, out float4 old, out float4 seenOld, out float4 stainOld, out float most, out bool changed)
{
    old = seenOld = stainOld = 0;
    if (vDepth.w > 0)
    {
        float3 r = centre - prevEye.xyz; float z = dot(r, prevZ.xyz);
        float2 uv = float2(dot(r, prevX.xyz), dot(r, prevY.xyz)) / max(z, 1e-3) + float2(prevX.w, prevY.w);
        uv = (uv - 0.5) / vDepth.z + 0.5;
        if (z > 0 && all(uv > 0) && all(uv < 1)) { float3 at = float3(uv, DepthSlice(z) / vGrid.z); old = LitOld.SampleLevel(Edge, at, 0); seenOld = SeenOld.SampleLevel(Edge, at, 0); stainOld = StainOld.SampleLevel(Edge, at, 0); }
    }
    // Light that moves must not leave a trail: the more it changed here since the last frame, the less of the old light counts.
    most = vTune.x; changed = false;
    if ((on & 2) && old.w >= 1 && vSiltLook.y + vSiltLook.z > 0)
    {
        uint from = (uint)sunDir.w, half1 = (uint)vSiltLook.y, all = half1 + (uint)vSiltLook.z; float sum = 0; float3 to = normalize(centre - eye.xyz); for (uint i = 0; i < all; i++) sum += LampHere(Lamps[from + i], centre, to) * (i < half1 ? 1 : -1);
        float share = abs(sum) * vFog.x / max(Bright(old.rgb), 1e-6); most = clamp(0.08 / max(share, 1e-6), 1, vTune.x); changed = share > 0.03;
    }
}
[numthreads(8, 8, 4)]
void LightFog(uint3 id : SV_DispatchThreadID, uint3 block : SV_GroupID, uint me : SV_GroupIndex)
{
    uint on = (uint)vAir.w, part = me & 3; // every fourth member works on the lists of one part
    if (me < 4 * kSpots / 32) near[me] = 0;
    if (me < 16) nearCloud[me] = 0;
    if (me == 0) waiting = 0;
    GroupMemoryBarrierWithGroupSync();
    float3 lo = 1e9, hi = -1e9; uint3 first = block * uint3(8, 8, 4) + uint3((part & 1) * 4, (part >> 1) * 4, 0);
    for (uint c = 0; c < 8; c++) { float3 q = CellAt(first + uint3(c & 1, c >> 1 & 1, c >> 2) * 4); lo = min(lo, q); hi = max(hi, q); }
    for (uint k = me; k < 4 * (uint)vFit.w; k += 256) { uint n = k >> 2; float4 o = vCloud[n * 3]; float3 q = o.xyz - clamp(o.xyz, lo, hi); if (dot(q, q) < o.w * o.w) InterlockedOr(nearCloud[part * 4 + n / 32], 1u << (n & 31)); }
    if (on & 4)
    {
        for (uint i = me; i < 4 * (uint)vFit.z; i += 256) { uint n = i >> 2; float3 q = Spots[n].at; q -= clamp(q, lo, hi); float most = min(Spots[n].range, NearRange(hi) + distance(lo, hi) * 0.08); if (dot(q, q) < most * most) InterlockedOr(near[part * (kSpots / 32) + n / 32], 1u << (n & 31)); }
    }
    GroupMemoryBarrierWithGroupSync();
    float3 centre = CellAt(id + 0.5); float4 old, seenOld, stainOld; float most; bool changed; part = PartOf(id);
    if (all(id < vGrid.xyz))
    {
        if (min(centre.y, CellAt(id + float3(0.5, 0.5, 0)).y) > sunFade.w && !InRoom(centre)) { Lit[id] = 0; Seen[id] = float4(1, 1, 0, 0); Stain[id] = 0; } // in the air
        else
        {
            FogBefore(id, centre, on, old, seenOld, stainOld, most, changed);
            bool mine = ((id.x & 1) + (id.y & 1) * 2 + id.z + vGrid.w) % 4 == 0; // a quarter of the cells is lit anew each frame
            if (changed || old.w < 1 || mine) { uint n; InterlockedAdd(waiting, 1, n); todo[n] = me; mostOf[me] = most; } else { Lit[id] = old; Seen[id] = seenOld; Stain[id] = stainOld; }
        }
    }
    GroupMemoryBarrierWithGroupSync();
    if (me >= waiting) return;
    id = Placed(block, todo[me]); part = PartOf(id); FogBefore(id, CellAt(id + 0.5), 0, old, seenOld, stainOld, most, changed); most = mostOf[todo[me]];

    uint s = Mix(id.x + Mix(id.y + Mix(id.z + Mix(vGrid.w * 7919))));
    float3 p = CellAt(id + float3(Rand(s), Rand(s), Rand(s))), view = normalize(p - eye.xyz), light = 0;
    float deep = max(0, sunFade.w - p.y); float4 seen = float4(1, 1, 0, 0), stain = 0; float silty = 0;
    for (uint w = 0; w < 4; w++) for (uint left = nearCloud[part * 4 + w]; left; left &= left - 1) { uint i = w * 32 + firstbitlow(left); float c = CloudAt(i, p); stain += float4(vCloud[i * 3 + 2].rgb, 1) * c; silty += vCloud[i * 3 + 2].w * c; } silty = stain.a > 1e-4 ? saturate(silty / stain.a) : seenOld.w; // silty: how much of these clouds is silt, not smoke or blood
    float silt = SiltAt(p), dim = 1 / (1 + 2 * silt);
    if ((on & 1) && any(vSun.rgb > 0)) seen.x = Clear(p, -SunTo(p), p.y > sunFade.w ? 200 : min(200, deep / max(-SunTo(p).y, 0.05) + 1)) ? 1 : 0; // above the water: in a room

    bool cone = false; // only beams light the grains of clear water (see AddUp): with the many plants and vents that shine all around, they filled the Lost River with haze
    if (on & 2)
    {
        float total = 0, picked = 0, far = 0; float3 best = 0, dir = 0;
        for (uint i = 0; i < (uint)sunDir.w; i++)
        {
            Lamp l = Lamps[i]; if (l.inner < -2.5) continue; // see RayLamps.Fill
            float3 d = LampAt(l, s) - p; float dd = dot(d, d);
            float k = LampFade(l, dd); if (k <= 0) continue;
            float dist = sqrt(dd); d /= max(dist, 1e-4);
            // Light that comes from nowhere must not show where it begins: no tip, no sharp edge, as if it fell from the ceiling.
            bool bare = i < 64 && (vBare[i >> 5] >> (i & 31) & 1); if (bare) k *= asfloat(vBare.z) * smoothstep(0, 0.35 * abs(l.range), dist);
            if (l.outer > -1.5) k *= smoothstep(l.outer, bare ? 1 : l.inner, -dot(d, l.dir));
            float3 c = l.color * k * Phase(dot(view, d)); float w = max(c.r, max(c.g, c.b));
            if (w <= 1e-7) continue;
            total += w;
            if (Rand(s) * total < w) { picked = w; best = c * Through(p, d, dist); dir = d; far = dist; cone = l.outer > -1.5; }
        }
        if (picked > 0 && Clear(p, dir, max(0.002, far - 0.3))) light += best * (total / picked) * vFog.x * SiltBetween(p, dir, far, s) * (silt > 0.02 ? max(0, 1 + (0.45 - 0.9 * Bank(p)) * Wisps() * saturate(silt * 2)) : 1); // in a full cloud density hardly shows, as it throws back and swallows alike: thick banks are darker
    }
    float beam = cone ? min(Bright(Sane(light)), 64) : 0; // the lamps' part, see AddUp
    if (on & 4)
    {
        float3 around, toward; float sky, outside;
        LightAt(p, around, toward, sky, outside);
        light += around * (1 + dot(toward, view) * -vFog.z * 1.5) * vFog.y * dim; // the thicker the silt around a place, the less light gets there
        if (on & 1) seen.y = sky;
        // Glowing things nearby: all of them are worked out, and one ray goes to one of them, the brighter here the likelier.
        float3 best = 0; float total = 0, strength = 0; uint chosen = 0; float soft = distance(p, eye.xyz) * 0.03, range = NearRange(p);
        for (uint n = 0; n < kSpots / 32; n++)
            for (uint bits = near[part * (kSpots / 32) + n]; bits; bits &= bits - 1)
            {
                uint i = n * 32 + firstbitlow(bits); Spot o = Spots[i];
                float3 d; float dist; float3 c = SpotLight(o, p, soft, d, dist);
                if (!any(c > 0) || dist >= range) continue;
                float all = max(c.r, max(c.g, c.b)); float3 k = NearShare(dist, range) * Through(p, d, dist);
                c *= k * Phase(dot(view, d)) * 12.5663706;
                float w = max(c.r, max(c.g, c.b)); total += w;
                if (Rand(s) * total < w) { best = k * all / max(w, 1e-9); strength = all; chosen = i; }
            }
        if (total * outside > 1e-6)
        {
            float3 d; float dist; float3 c = PointLight(chosen, p, soft, strength, s, d, dist) * Phase(dot(view, d)) * 12.5663706;
            if (any(c > 0) && Clear(p, d, PointReach(dist))) light += best * c * total * vFog.y * outside * SiltBetween(p, d, dist, s);
        }
    }
    // Short memory: headlights move. One update takes four frames.
    light = Sane(light); stain = Sane(stain); float n = min(old.w + 1, most), k = 1 / n;
    light *= min(1, 64 / max(Bright(light), 1e-6));
    Lit[id] = float4(lerp(old.rgb, light, k), n);
    Seen[id] = float4(lerp(seenOld.xyz, float3(seen.xy, beam), k), lerp(seenOld.w, silty, max(k, 0.3))); Stain[id] = lerp(stainOld, stain, max(k, 0.3));
}

// The totals stand for the FAR side of a cell, so a pixel at depth d reads slice DepthSlice(d) - 0.5.
// Seen from above the sea, the totals count from the water line instead of from the eye, or far water would lie outside the grid. VolumeFog.shader does the same.
[numthreads(8, 8, 1)]
void AddUp(uint2 id : SV_DispatchThreadID)
{
    float dusty = 0, lamps = 0; float3 through = 1, sum = 0, ray = ViewRay((id + 0.5) / vGrid.xy); Water home = (Water)0; if (vOther.x < 1) home = WaterAt(float3(eye.x, min(eye.y, sunFade.w - 1), eye.z));
    float3 sumLate = 0, throughLate = 1; float metre = length(ray), from = 0, aired = 0; ray /= metre; float3 straight_ = ray; // aired: metres of air in rooms up to here
    float high = eye.y - sunFade.w, start = -1, skip = 0, cosSun = -dot(ray, sunWet.xyz), phase = Phase(cosSun);
    if (high > 0)
    {
        ray = normalize(float3(ray.x, min(ray.y, -0.002), ray.z));             // just above the horizon: as just below it, so that nothing blends into nothing there
        from = skip = high / -ray.y; start = skip + vAir.x;                      // looking down from above: the fog starts behind the water line
    }
    FindDry(ray); uint puffs = PuffsOn(ray); float wide = length(right.xyz) * vDepth.z / (vGrid.x * metre); // wide: how wide a cell is, for each metre away from the eye
    for (uint z = 0; z < vGrid.z; z++)
    {
        if ((uint)vAir.w & 16) { uint3 q = uint3(id, z); LightHere[q + uint3(0, 0, vGrid.z)] = float4(Lit[q].rgb * 0.16 * sqrt(1 - vRooms.z), Seen[q].x); } // for splashes and smoke (Effects.shader): light of lamps and glow in units of surfaces, share of the sun
        uint3 at = uint3(id, z); float4 here = 0; float3 part = 0;
        float to = skip + SliceDepth(z + 1) * metre, middle = (from + to) * 0.5, air = dryCount > 0 ? DryIn(from, to) : 0, wet = to - from - air; // wet: metres of water in this slice
        float3 p = eye.xyz + ray * middle; float deep = sunFade.w - p.y;
        if (deep > 0 && (middle < 40 || max(through.r, max(through.g, through.b)) > 1e-4)) // behind that nothing is left to see, less than the sums can hold
        {
            Water w = WaterAt(p); if (vOther.x < 1) { w.loss = lerp(home.loss, w.loss, vOther.x); w.scatter = lerp(home.scatter, w.scatter, vOther.x); w.glow = lerp(home.glow, w.glow, vOther.x); w.down = lerp(home.down, w.down, vOther.x); w.thick = lerp(home.thick, w.thick, vOther.x); } float4 lit = Lit[at], seen = Seen[at], stain = Stain[at];
            if (skip > 0) { float k = DepthSlice(middle / metre); at.z = min((uint)k, vGrid.z - 1); lit = k < vGrid.z ? Lit[at] : 0; seen = Seen[at]; stain = k < vGrid.z ? Stain[at] : 0; at.z = z; }
            // Silt is worked out anew for every picture. Remembered like the rest, what shoots along at some metres a second was a blur.
            float shown = wet > 0 ? SiltShown(p, middle) : 0; float4 thrown = 0; float3 sunny = 0, glows = 0; // thrown: colour times density, density, of the clouds of PuffAt(); sunny: the colour times how much of the sun reaches it; glows: light of their own per metre
            if (wet > 0 && puffs) for (uint left = puffs; left; left &= left - 1)
            {
                uint i = firstbitlow(left); float4 foot = vPuffs[i * 5], tone = vPuffs[i * 5 + 3]; float3 q = ray * ((to - from) * 0.25), to_ = -SunTo(p) * foot.w; float cell = wide * middle, d = to - from > foot.w * 0.3 ? (PuffAt(i, p - q, cell, true) + PuffAt(i, p + q, cell, true)) * 0.5 : PuffAt(i, p, cell, true);
                float3 off = p - foot.xyz; shown *= 1 - vPuffs[i * 5 + 4].z * saturate(3 - 1.9 * length(off) / foot.w); if (d <= 0) continue;
                // TRIAL(T-155): gas that glows. Its thick folds glow more for each metre, and right around the eye it is pushed aside: from the inside it was one even yellow in which nothing could be seen, at night above all.
                float glow = tone.w; if (glow > 0) { d *= lerp(0.3, 1, smoothstep(0.5, 4, middle)); glow *= 0.3 + 0.9 * saturate(d / vPuffs[i * 5 + 1].y); }
                float lit1 = 0.42 + 0.95 * exp(-foot.w * (0.22 * PuffAt(i, p + to_ * 0.18, cell, false) + 0.4 * PuffAt(i, p + to_ * 0.5, cell, false))); thrown += float4(tone.rgb, 1) * d; sunny += tone.rgb * (d * lit1); glows += tone.rgb * (d * glow);
            }
            float silty = seen.w * stain.a + shown + thrown.a; if (shown > 0) stain += float4(SiltColor(p), 1) * shown;
            float foggy = Foggy(max(from - aired + wet, start)) - Foggy(max(from - aired, start)); // the clearer water begins at the pane too
            // Dust weighs in from the eye on, also where the water itself is still clear. taken: how much light goes in all; each: how that turns light per metre into light that arrives.
            float self = shown > 0 ? lerp(1, SiltSun(p, -SunTo(p), middle), shown / stain.a) : 1; if (thrown.a > 0) { self = (self * stain.a + Bright(sunny) / max(Bright(thrown.rgb), 1e-6) * thrown.a) / (stain.a + thrown.a); stain += thrown; } // self: how much of the sun gets through the cloud itself
            float3 tone = stain.rgb / max(stain.a, 1e-5); float dust = stain.a * wet;
            float room = air * vRooms.y, murk = vRooms.w >= 1 && wet > 0 && middle < 60 && InMurk(p) ? wet * frac(vRooms.w) : 0; float3 k = max(w.loss.rgb, 1e-6), taken = k * foggy + dust * float3(0.93, 1, 1.12) + room + murk, own = w.scatter.rgb / k + 1e-4; own /= max(own.r, max(own.g, own.b)); // own: the colour of this water. What floats in a flooded room has it too
            float3 left = exp(-taken), each = select(taken > 1e-4, (1 - left) / max(taken, 1e-4), 1 - taken * 0.5);
            // The sun without the waves' beams: a cell is 16 pixels wide, so beams made here looked like blocks. They are added per pixel.
            // The game's fog starts far from the eye, so a view upwards shows light from higher, brighter water than fog that starts at the eye. Each place gets the light of the depth where the game's water has thrown as much
            // light at the eye as ours has up to there: water without an end then has the game's colour in every direction, however thick it is.
            float seenAt = start >= 0 ? deep : lerp(deep, max(sunFade.w - eye.y - ray.y * (w.loss.w + w.thick * Foggy(max(middle - aired, 0))), 0), saturate(vOther.y));
            float3 fall = max(w.down, 1e-6) * vAir.z / max(-sunWet.y, 0.0001), dim = w.scatter.w * phase * exp(-fall * seenAt), straight = vSun.rgb * (vSun.w * sunWet.w) * seen.x * dim, sun = straight + vAmbient.rgb * seen.y * dim;
            // The game's strengths for light in water are many times those for light on things (its sun counts 70 times), because clean water scatters so little. Dust is ground that floats: at most about half as bright as the sand below.
            float3 grit = dust > 0 ? SunHas(p) * SunLeft(p) * seen.x * (0.35 * self) + lit.rgb * 0.16 : 0;
            // Silt also gets the even light of the open water around it, as the ground does. By the sun alone, white sand gave brown clouds in deep water.
            if (dust > 0 && silty > 1e-4 && deep > 0) grit += Biome(float3(0, 1, 0), 8) * (seen.y * 0.5 * min(self, 1.3) * silty / stain.a);
            part = through * w.scatter.rgb * straight * foggy * each;
            sum += through * ((w.scatter.rgb * sun + w.glow) * foggy + tone * dust * grit + glows * wet + (room + murk > 0 ? RoomLight(p, lit, seen.x) * (room + murk * own) : 0)) * each;
            if (middle < 40)
            {
                sun = (vSun.rgb * (vSun.w * sunWet.w) * seen.x * Beams(p, ripple.w, 0.25) + vAmbient.rgb * seen.y) * w.scatter.w * phase * exp(-fall * deep); // for things at this place: the light of their own depth
                float3 u = (p - vLight[0].xyz) / vLight[0].w; bool known = all(u > 0.5) && all(u < kCube - 0.5);
                float inside = known ? GridLight.SampleLevel(Edge, float3(u.xy, u.z) / float3(kCube, kCube, kCube * 3), 0).a : 0;
                here = float4(lit.rgb + sun, saturate(3 - inside * 5));
            }
            // Lamps light up the clear water near the eye too, or a headlight would have no beam.
            // That light pays for all of the water, also where it is clearer: in thick water it piled up in front of the eye and washed out the picture.
            float wetTo = max(middle - aired, 0); float3 near = start < 0 ? exp(-k * (wetTo - Foggy(wetTo))) : 1;
            // The water of some places scatters next to nothing, such as the Lost River's, so lamps also meet fine grains that are the same everywhere.
            float cones = saturate(seen.z / max(Bright(lit.rgb), 1e-6)); float3 more = through * (w.scatter.rgb + Grains * cones) * lit.rgb * (start >= 0 ? foggy : wet) * each * near; more *= 1 - vRooms.z * (1 - cones); sum += more; lamps += Bright(more) * cones;
            through *= left; dusty += dust;
        }
        from = to; aired += air;
        if (skip == 0) LightHere[at] = here;
        SumLight[at] = float4(sum, lamps); /* the last: how bright the part from beams of lamps is */ SumThrough[at] = float4(through, dusty); // the last: what dust alone took, as in "taken"
        SumLight[at + uint3(0, 0, vGrid.z)] = float4(part, 1);
        if (z + 5 == vGrid.z) { sumLate = sum; throughLate = through; }
    }
    // The haze at the end of the loaded world. What stands there fades into what the same view shows where nothing stands: all the light of the water, also of that behind, which goes on as in At() of WaterGrid.hlsl.
    // It must not be lit like the water at its own place: the shadow of an animal out there would hang in it as a dark pillar, and other water behind a border would show as a bright band.
    if (skip == 0 && vOther.w > 0 && HazeUp(ray.y) > 0)
    {
        float4 open = float4(sum + (max(sum - sumLate, 0) + 0.01 * sum) / (max(throughLate - through, 0) + 0.01 * (1 - through) + 0.005) * through, lamps); float out_ = ray.y > 0 ? -high / ray.y : 1e6; // up to where the view leaves the water
        for (uint z = (uint)clamp(DepthSlice(vOther.z / metre) - 1, 0, vGrid.z); z < vGrid.z; z++)
        {
            uint3 at = uint3(id, z); float seen = exp(-Haze(min(SliceDepth(z + 1) * metre, out_)) * HazeUp(ray.y));
            SumLight[at] = lerp(open, SumLight[at], seen); SumThrough[at] *= float4(seen.xxx, 1); at.z += vGrid.z; SumLight[at] *= float4(seen.xxx, 1);
        }
    }
    if (skip > 0) for (uint z = 0; z < vGrid.z; z++)                            // dust stays where it is in the grid
    {
        uint3 at = uint3(id, z); float4 here = 0; float middle = SliceDepth(z + 0.5) * metre; float3 p = eye.xyz + ray * middle; float deep = sunFade.w - p.y;
        if (deep > 0 && middle < 40)
        {
            Water w = WaterAt(p); float2 seen = Seen[at];
            here = float4(Lit[at].rgb + (vSun.rgb * (vSun.w * sunWet.w) * seen.x * Beams(p, ripple.w, 0.25) + vAmbient.rgb * seen.y) * w.scatter.w * phase * exp(-max(w.down, 1e-6) * vAir.z * deep / max(-sunWet.y, 0.0001)), 1);
        }
        // Rooms above the water: VolumeFog.shader makes their haze from this. The 0 keeps dust out of them.
        else if (vRooms.y > 0 && middle < 40) { p = eye.xyz + straight_ * middle; if (p.y > sunFade.w && InRoom(p)) here = float4(RoomLight(p, Lit[at], Seen[at].x), 0); }
        LightHere[at] = here;
    }
}

// The game's see-through shaders look the water up once, at a place given by a matrix and the direction of view. That lookup gets pointed at this
// table, which holds for each direction in the world one plain fog that equals ours at vFit.y metres, or upwards at the water's surface. Layout as the game's: heights stacked along the picture's y, with the world's z inside each.
[numthreads(8, 8, 1)]
void Fit(uint2 id : SV_DispatchThreadID)
{
    uint n = (uint)vFit.x;
    float3 dir = normalize((float3(id.x, id.y / n, id.y % n) + 0.5) / n - 0.5 + 1e-5), middle = corner.xyz + right.xyz * 0.5 + down.xyz * 0.5, ahead = normalize(cross(down.xyz, right.xyz));
    if (dot(ahead, middle) < 0) ahead = -ahead;
    float forward = max(dot(dir, ahead), 0.15);
    float3 flat = dir / forward - corner.xyz / dot(corner.xyz, ahead);
    float2 uv = float2(dot(flat, right.xyz) / dot(right.xyz, right.xyz), dot(flat, down.xyz) / dot(down.xyz, down.xyz));
    uv = clamp((uv - 0.5) / vDepth.z + 0.5, 0.5 / vGrid.xy, 1 - 0.5 / vGrid.xy);
    float most = vDepth.y * 0.93; if (vOther.w > 0) most = min(most, vOther.z + pow(2 / vOther.w, 1 / 3.0)); // where the haze is thick enough to matter, but not opaque
    float exact = dir.y > 0 ? clamp((sunFade.w - eye.y) / max(dir.y, 1e-3), 20, most) : lerp(most, vFit.y, saturate(dir.y * -5));
    // One plain fog cannot follow a cloud close by. Where there is silt, the table is right just behind it: that is where plants on the ground stand. Without this they shone through it.
    FindDry(dir); float dry = 0; for (uint r = 0; r < dryCount; r++) if (dryWays[r].x < 0.3) dry = dryWays[r].y; // from a room, water begins at the pane
    float open = min(exact - Foggy(max(exact - dry, 0)), exact * 0.7);
    if (!NoSilt())
    {
        float dust = 0, first = 0, last = 0, d = 0; [loop] for (uint i = 0; i < 20; i++) { float wide = 0.4 + i * 0.12, here = min(PlainSilt(eye.xyz + dir * (d + wide * 0.5)), vSiltLook.x) * wide; d += wide; if (here > 0.02) { if (last == 0) first = d - wide; last = d; } dust += here; }
        float much = saturate(dust * 1.5); if (much > 0) { exact = exp(lerp(log(exact), log(clamp(last, 2, exact)), much)); open = min(lerp(open, first, much), exact * 0.7); }
    }
    float metres = exact - open;
    float3 at = float3(uv, (DepthSlice(exact * forward) - 0.5) / vGrid.z);
    float3 t = clamp(SumThroughIn.SampleLevel(Edge, at, 0).rgb, 1e-4, 0.9999), k = -log(t) / metres; float4 l = SumLightIn.SampleLevel(Edge, float3(at.xy, min(at.z, 1 - 0.5 / vGrid.z) * 0.5), 0);
    FitLoss[id] = float4(k, open);
    FitGlow[id] = float4(l.rgb * k / (1 - t), 1 - saturate(l.a / max(Bright(l.rgb), 1e-6))); // a: the share that does not come from beams of lamps
}
