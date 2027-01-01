// The scene kept by plugin.cpp, and how to trace it. Shared by trace.hlsl and gi.hlsl.
// Needs shader model 6.5 (ray queries inside a compute shader).
struct Instance { uint firstGeometry, firstMaterial; float glow; uint indoors, born, still; }; // born: picture in which it appeared, while its shadow is still fading in; otherwise ~0. still: large scenery that never moves, such as trunks, wrecks and ruins
struct Geometry { uint page, indexAt, indexSize, baseVertex, posAt, posStride, posFormat, uvAt, uvStride, uvFormat, posPage, pad1; };
// ground: 0 = not terrain, 1 = one texture from three sides, 2 = with another on top; + 4 for a layer painted over the ground;
// 256 = something solid that the game bends while drawing it, see Lifted in gi.hlsl; 16 = a leaf that sways: thin, light gets through it; 64 = the same, but it does not sway; 32 = skin or flesh: soft inside, light wanders through it (soft.hlsli);
// 8 = not terrain, but the glow is in the middle channel only and has the colour of the surface. Terrain uses st for: size of
// the texture, size of the one on top, and how a layer fades out at its edge (range, offset). cap: how top and sides meet (range, offset, angle), glow of the top; capTint.w: glow of the sides.
// Not terrain: capAlbedo, sharpCap, capTint = picture and strength of the shine; 1024 = three colours of paint.
struct Material { int albedo, glowMap; float cutoff, strength; float4 tint, glow, st; int glowTexture, ground, capAlbedo, capGlow; float4 cap, capTint; int sharp, sharpGlow, sharpCap; float nearby; }; // sharp: where in SharpMaps, see SharpLevel; below 0 = none

cbuffer Frame : register(b0)
{
    float4 eye, corner, right, down;           // right.w = metres of water that take no light away; down.w = how much night it is, 0 to 1
    uint width, height; int bounces; uint frame;
    float4 prevEye, prevX, prevY, prevZ;       // turns a world position into last frame's picture position
    float rays, glowBoost, brightest, check;   // rays per pixel; strength of glowing textures; limit per ray; 1 = test output
    float4 water;                              // light lost per metre of water; water.w and eye.w: how the water's colour grows with distance and with the sun's way down
    float4 sunDir, sunColor, sunFade;          // towards the ground, w = number of lamps; colour; loss per metre of the sun's way through water, w = height of the water
    float4 sky;                                // strength of the two images of the surroundings, seen where a ray ends in open water; number of glowing spots; w = 1 when reflections are on
    float4 memory;                             // frames remembered: bounced light, direct light, reflections; samples per cell of the light cache
    float4 strength;                           // bounced light, direct light, reflections; the faint light of Hint
    float4 reach;                              // metres a ray looks for something: rays from the picture, further bounces; z = how wide the sun is under the waves (half its width at 1 m), w = pictures in which the shadow of something new fades in
    float4 ripple;                             // the light under the waves: middle of its map, strength on surfaces and in the water (both 0 = none)
    float4 waves;                              // x = height of the wave at the camera above the still sea; y = how much light gets through leaves; z = where in its square a traced point lies: 0.25 when it stands for 2x2 pixels, 0.5 for one; w = 1: hand over how far reflected things are
    float4 air;                                // x = strength of our own sky, 0 = the game's images of the surroundings everywhere; yzw = light that comes out of the sea, seen from above
    float4 netX, netY;                         // the game's own picture of the light under the waves: place in the world to place in the picture. Used while ripple.z is below 0; above it, netX is the map of the soft light far down instead: its middle, strength
    float4 sunWet;                             // the sun's light under water: where it goes, bent at the sea's surface, and w = how strong it is across its way, so that flat ground gets as much as before
    float4 optics;                             // x = 1 / how much denser the sea seems to whoever looks into it from above; y is free; z = how much light gets through skin, 0 = none; w = how deep, in metres
    float4 panes;                              // the same for glass, whose bend the player can weaken: 1 / how much denser it seems outside a vehicle, outside a base, in a tank; w = how much denser the water seems when one looks at the sea from below
    float4 craftX, craftY, craftZ, craftMore;  // the vehicle around the eye: from a place counted from the eye now to the same part of it in the last picture, counted from the eye then. craftMore.x = up to how many metres away a mirrored thing is taken to be part of it
    float4 rippleFar;                          // the second, coarser map of the light under the waves: its middle, metres across (0 = none); w = how far down caustics keep, 1 = usual
};
float3 SunTo(float3 p) { return p.y < sunFade.w ? sunWet.xyz : sunDir.xyz; }                  // where the sun's light goes at a point
float3 SunHas(float3 p) { return sunColor.rgb * (p.y < sunFade.w ? sunWet.w : 1); }           // and how strong it is, before the water takes from it
// The game's glow only had to look right on screen, so it is far too weak to light a room. The boost builds up with the (squared) distance:
// a third of it at 1 m, two thirds at 2 m. Otherwise a small bright plant burns a white spot into the sand beside it, and a dashboard outshines the screens that light it.
// nearby: the squared distance at which half of it is there. Larger for very big creatures: through a Ghost Leviathan's skin one sees its insides, and at full strength the skin lit them until it looked solid.
float GlowBoost(float dd, float nearby) { return lerp(min(1, glowBoost), glowBoost, dd / (dd + max(nearby, 2))); }
cbuffer Step : register(b1) { uint stepSize, readFrom, writeTo, last; float4 place; };
// One value that is not a number is enough to turn the picture black: the filters hand it to their neighbours, and the memory of earlier frames never lets go of it. Kept out of everything that is remembered.
// Looks at the bits, because the compiler may take isnan() for never true. 16 in the switches turns this off, for the test "invalid-light".
bool Broken(float4 c) { return ((uint)sunColor.w & 16) == 0 && any((asuint(c) & 0x7f800000) == 0x7f800000); }
float3 Sane(float3 c) { return Broken(float4(c, 0)) ? 0 : c; }
float4 Sane(float4 c) { return Broken(c) ? 0 : c; }
#ifdef NO_RAYS // see docs/no-ray-tracing.md
#include "voxels.hlsli"
#else
RaytracingAccelerationStructure Scene : register(t0);
#endif
StructuredBuffer<Instance> Instances : register(t1);
StructuredBuffer<Geometry> Geometries : register(t2);
StructuredBuffer<uint> MaterialOf : register(t3);
StructuredBuffer<Material> Materials : register(t4);
Texture2DArray AlbedoMaps : register(t5);
Texture2DArray GlowMaps : register(t6);
ByteAddressBuffer Pages[16] : register(t0, space1);
Texture2D<float4> Surface : register(t7);      // what the game drew: distance along the view (0 = nothing), normal * (1 + gloss)
RWTexture2D<float4> Out : register(u0);
RWTexture2D<float4> Work[19] : register(u1);     // 15 belongs to sea.hlsl
RWTexture2D<float4> ShineOut : register(u20);  // reflected light, before the surface's own shine colour
TextureCube SkyCube : register(t9);            // the game's blurry image of the surroundings, blurrier with every level. Every biome has its own;
TextureCube SkyCube2 : register(t10);          // at a border one fades into the other
Texture2D SkyMap : register(t16);              // our own sky with its clouds, without the sun, as a round picture: straight up in the middle
SamplerState SkyClamp : register(s1);
SamplerState Linear : register(s0);
Texture2DArray SharpMaps : register(t17);      // finer copies of the same textures, as the game has them, for things seen directly in glass and water. The second set has smooth transparency
Texture2DArray SharpMaps2 : register(t18);
static float seenIn = 0;                       // how wide one pixel is at 1 m, for rays whose result is looked at; 0 = the ray only gathers light, and the small copies do
static float footprint = 0;                    // how wide a pixel is at the point just hit
// at: the layer; bit 16 = in the second set; from bits 17 and 20 on: a long texture lies in there 1 << that many times side by side, along x and y.
float4 SharpLevel(int at, float2 uv, float lod)
{
    int2 times = int2(at >> 17 & 7, at >> 20 & 7); uv /= float2(1 << times.x, 1 << times.y); lod = min(lod, 7 - max(times.x, times.y)); float3 where = float3(uv, at & 65535);
    return at & 65536 ? SharpMaps2.SampleLevel(Linear, where, lod) : SharpMaps.SampleLevel(Linear, where, lod);
}
float4 SharpAt(int at, float2 uv, float perMetre) { return SharpLevel(at, uv, max(log2(max(512 * perMetre * footprint, 1e-3)), 0)); } // perMetre: how often the texture fits into a metre there
bool Sharp(int at) { return at >= 0 && footprint > 0; }

struct Lamp { float3 at; float range; float3 color; float outer; float3 dir; float inner; }; // cosines of the cone, outer = -2 for lamps that shine all around; inner = -3 for those that don't light the water, see RayLamps.Fill
StructuredBuffer<Lamp> Lamps : register(t8);
RWByteAddressBuffer CacheKeys : register(u0, space1);
RWByteAddressBuffer CacheSums : register(u1, space1);
RWByteAddressBuffer CacheLight : register(u2, space1);


// What a ray sees that hits nothing: open water, or the sky. Power = how sharp, as for reflections: 1 for a ray in any direction, 256 for a mirror.
float3 SkyAt(float3 d, float power)
{
    float2 q = d.xz / (1 + max(d.y, 0)); float r = length(q); q *= min(1, 0.995 / max(r, 1e-4));
    return SkyMap.SampleLevel(SkyClamp, q * 0.454546 + 0.5, clamp(7 - 0.5 * log2(power), 0, 5)).rgb;
}
float3 Biome(float3 d, float lod) { return (sky.x > 0 ? SkyCube.SampleLevel(Linear, d, lod).rgb * sky.x : 0) + (sky.y > 0 ? SkyCube2.SampleLevel(Linear, d, lod).rgb * sky.y : 0); } // the game's image of the surroundings
float3 Surroundings(float3 from, float3 d, float power)
{
    if (air.x > 0 && from.y > sunFade.w)
    {
        if (d.y >= 0) return SkyAt(d, power) * air.x;
        // Rounding can make a direction a hair longer than 1, about once in a billion. Below 0, pow gives something that is not a number.
        float f = 0.02 + 0.98 * pow(saturate(1 + d.y), 5); return (SkyAt(float3(d.x, -d.y, d.z), power) * f + air.yzw * (1 - f)) * air.x; // the sea outside the traced scene
    }
    float lod = clamp(9 - log2(power), 0, 8); if (from.y <= sunFade.w) lod = max(lod, 5.5); // under water only its colours count: sharp, it is a photo of a reef that never moves
    return Biome(d, lod);
}
// The faint light that leaves a hint of the rock where nothing else shines, as in closed caves: without a colour, and gone where there is three times as much light, which is less than open water has at night. Not in dry rooms, where the sea is far below (sunFade.w).
float Hint(float3 p, float light) { float dark = saturate(1 - light / max(3 * strength.w, 1e-6)); return p.y < sunFade.w ? strength.w * dark * dark : 0; }
struct Hit { float3 albedo, normal, glow, clear; float dist; uint instance, material; float strength, nearby; float3 thin; }; // thin = share of the light from behind that comes through; 0 = solid
 // // clear = share of the light that gets through the water on the way

uint3 Triangle(Geometry g, uint tri)
{
    ByteAddressBuffer b = Pages[NonUniformResourceIndex(g.page)];
    if (g.indexSize == 4) return b.Load3(g.indexAt + tri * 12) + g.baseVertex;
    uint at = g.indexAt + tri * 6;
    uint2 w = b.Load2(at & ~3u);
    uint3 i = (at & 2) ? uint3(w.x >> 16, w.y & 0xffff, w.y >> 16) : uint3(w.x & 0xffff, w.x >> 16, w.y & 0xffff);
    return i + g.baseVertex;
}

float SNorm16(uint v) { return max(float(int(v << 16) >> 16) / 32767.0, -1.0); }

// Formats use Unity's VertexAttributeFormat numbers: 0 float, 1 half, 4 unorm16, 5 snorm16.
float2 Pair(uint w, uint format)
{
    if (format == 1) return float2(f16tof32(w & 0xffff), f16tof32(w >> 16));
    if (format == 4) return float2(w & 0xffff, w >> 16) / 65535.0;
    return float2(SNorm16(w & 0xffff), SNorm16(w >> 16));
}
float2 UV(Geometry g, uint v)
{
    if (g.uvFormat == 255) return 0;
    ByteAddressBuffer b = Pages[NonUniformResourceIndex(g.page)];
    uint at = g.uvAt + v * g.uvStride;
    return g.uvFormat == 0 ? asfloat(b.Load2(at)) : Pair(b.Load(at), g.uvFormat);
}
float3 Position(Geometry g, uint v)
{
    ByteAddressBuffer b = Pages[NonUniformResourceIndex(g.posPage)];
    uint at = g.posAt + v * g.posStride;
    if (g.posFormat == 0) return asfloat(b.Load3(at));
    uint2 w = b.Load2(at);
    return float3(Pair(w.x, g.posFormat), Pair(w.y, g.posFormat).x);
}

Material Lookup(uint instance, uint geometry, out Geometry g)
{
    Instance i = Instances[instance];
    g = Geometries[i.firstGeometry + geometry];
    return Materials[MaterialOf[i.firstMaterial + geometry]];
}
float2 HitUV(Geometry g, Material m, uint3 t, float2 b)
{
    return (UV(g, t.x) * (1 - b.x - b.y) + UV(g, t.y) * b.x + UV(g, t.z) * b.y) * m.st.xy + m.st.zw;
}

// Share of light left after a straight path, counting only the part below the water's surface.
// The game's water is clear for the first stretch, right.w metres, and only takes light away after that. Every biome has its own distance.
float3 Through(float3 from, float3 dir, float dist)
{
    float a = sunFade.w - from.y, b = a - dir.y * dist; // depth at both ends
    float wet = a > 0 && b > 0 ? 1 : a <= 0 && b <= 0 ? 0 : max(a, b) / max(abs(a - b), 1e-4);
    return exp(-water.rgb * max(0, dist * wet - right.w));
}

// Terrain has no texture coordinates: its textures are projected from the sides and from above, and up to a few layers lie on top of each other in
// exactly the same place, each with its own strength at every corner. This follows the game's terrain shaders. A ray looks from one side only.
// The ground's textures lie in patches, each shifted by another random amount, so that they show no repeats. The same as in Varied.hlsl, but without blending where two patches meet.
static const float kPatch = 1; // size of a patch, in repeats of the texture. Larger than 1, the same thing shows twice within one patch
uint Mixed(uint h) { h = h * 747796405u + 2891336453u; h = ((h >> ((h >> 28) + 4)) ^ h) * 277803737u; return (h >> 22) ^ h; }
float2 Shift(int2 corner) { uint x = Mixed((uint)corner.x + Mixed((uint)corner.y)); return float2(x & 0xffff, x >> 16) / 65536.0; }
// Which corners of a net of equal triangles are near, and how near (they add up to 1). The net is bent a little, so no straight edges show.
void Corners(float2 uv, out float3 w, out int2 a, out int2 b, out int2 c)
{
    float2 q = uv / kPatch; q += 0.06 * sin(q.yx * float2(5.1, 4.7) + float2(1, 2)) + 0.036 * sin(q.yx * float2(11.3, 10.1) + q * float2(3.1, -2.9));
    q = float2(q.x - q.y * 0.57735027, q.y * 1.15470054); int2 i = (int2)floor(q); float2 f = q - floor(q); bool far = f.x + f.y > 1;
    w = far ? float3(f.x + f.y - 1, 1 - f.y, 1 - f.x) : float3(1 - f.x - f.y, f.x, f.y); a = far ? i + 1 : i; b = i + int2(1, 0); c = i + int2(0, 1);
}
float2 Shifted(float2 uv)
{
    if (!((uint)sunColor.w & 32768)) return uv; float3 w; int2 a, b, c; Corners(uv, w, a, b, c); return uv + Shift(w.x > w.y && w.x > w.z ? a : w.y > w.z ? b : c);
}
void Ground(Material m, float3 at, float3 n, float weight, float lod, out float3 albedo, out float3 glow, out float alpha)
{
    float3 w = abs(n); float2 side = Shifted((w.x > w.y && w.x > w.z ? at.yz : w.y > w.z ? at.xz : at.yx) * m.st.x);
    float4 c = (Sharp(m.sharp) ? SharpAt(m.sharp, side, m.st.x) : m.albedo >= 0 ? AlbedoMaps.SampleLevel(Linear, float3(side, m.albedo), lod) : 0.5) * m.tint;
    // The glow sits in the middle channel of a compressed texture, which is never quite black.
    #define GLOWS(uv, map, times) (map >= 0 ? saturate(GlowMaps.SampleLevel(Linear, float3(uv, map), lod).g - 0.04) * times : 0)
    float g = GLOWS(side, m.glowMap, m.capTint.w);
    if ((m.ground & 3) == 2)
    {
        float2 top = Shifted(at.xz * m.st.y); float4 t = Sharp(m.sharpCap) ? SharpAt(m.sharpCap, top, m.st.y) : m.capAlbedo >= 0 ? AlbedoMaps.SampleLevel(Linear, float3(top, m.capAlbedo), lod) : 0.5;
        float s = saturate((clamp(1 - (n.y + m.cap.y) * m.cap.z - t.a, -1, 1) + m.cap.x) / max(2 * m.cap.x, 1e-4));
        t.rgb *= m.capTint.rgb; c = lerp(t, c, s); g = lerp(GLOWS(top, m.capGlow, m.cap.w), g, s);
    }
    float r = max(m.st.z, 1e-3), o = m.st.w;
    alpha = m.ground & 4 ? saturate((c.a - ((1 + r) / (1.01 - o) * (1 - weight - o) - r)) / r) : 1;
    albedo = saturate(c.rgb); glow = albedo * g;
    if (m.ground & 512) // Flowing lava, one mean glow for all of it, see RayMaterials.LavaGlow
    #ifdef NO_RAYS
        glow = 0; // the scene of cubes does not know which rock lies over the lava, and would light up rock that hides it
    #else
        glow = m.capTint.rgb;
    #endif
}
// TRIAL(T-129) Vehicles and some base parts have three colours of paint: the picture capGlow says where, cap.xy hold the second and third, see RayMaterials.Paint.
float3 Unpacked(float c) { uint u = (uint)c; return pow(float3(u >> 16, u >> 8 & 255, u & 255) / 255.0, 2.2); }
float3 Paint(Material m, float2 uv, float lod)
{
    if (!(m.ground & 1024)) return m.tint.rgb;
    float3 at = AlbedoMaps.SampleLevel(Linear, float3(uv, m.capGlow), lod).rgb; return lerp(lerp(m.tint.rgb, Unpacked(m.cap.x), at.g), Unpacked(m.cap.y), at.b);
}
// TRIAL(T-128) Adds what the surface throws back by its shine (RayMaterials.ShineOf) to its colour. No surface gives back more than it gets.
// Light that comes through a leaf (thin) gets multiplied by this colour later, but has nothing to do with shine.
void WithShine(Material m, float2 uv, float lod, float perMetre, inout Hit h)
{
    if (!any(m.capTint.rgb > 0) || m.capAlbedo < 0) return;
    float3 c = (Sharp(m.sharpCap) ? SharpAt(m.sharpCap, uv, perMetre) : AlbedoMaps.SampleLevel(Linear, float3(uv, m.capAlbedo), lod)).rgb * m.capTint.rgb, all = h.albedo + min(c, 1 - h.albedo);
    h.thin *= h.albedo / max(all, 1e-4); h.albedo = all;
}
static const float kAir = 1 / 1.333; // how much thinner air is than water, for light (Settings.Dense)
static const uint kSolid = 1, kLayers = 2, kOutside = 8; // which things a ray looks for: everything solid, or only the layers painted over the ground, or everything solid but the vehicle around the eye

static bool pastPlants = false; // the ray goes through whatever sways
#ifdef NO_RAYS
// Which part of the thing the triangle belongs to, and where on it the point lies. pad1 = number of the part's first triangle; the top bit marks the last part.
Material VoxelLook(VoxelSeen v, float3 at, out Geometry g, out float2 uv, out uint instance, out uint part)
{
    Place t = Places[v.thing]; instance = t.instance; uint first = Instances[instance].firstGeometry; part = 0; [loop] while (!(Geometries[first + part].pad1 >> 31) && v.triangle_ >= (Geometries[first + part + 1].pad1 & 0x7fffffff)) part++;
    Material m = Lookup(instance, part, g); uint3 c = Triangle(g, v.triangle_ - (g.pad1 & 0x7fffffff)); float3 p[3]; for (uint k = 0; k < 3; k++) { float4 q = float4(Position(g, c[k]), 1); p[k] = float3(dot(t.x, q), dot(t.y, q), dot(t.z, q)); }
    float3 a = p[1] - p[0], b = p[2] - p[0], d = at - p[0]; float aa = dot(a, a), ab = dot(a, b), bb = dot(b, b), da = dot(d, a), db = dot(d, b), whole = aa * bb - ab * ab; float2 w = whole > 1e-20 ? saturate(float2(bb * da - ab * db, aa * db - ab * da) / whole) : 0; w /= max(w.x + w.y, 1);
    uv = HitUV(g, m, c, w); return m;
}
// Whether a ray meets the triangle from its front, whichever way round its thing is mirrored.
bool VoxelFront(VoxelSeen v, Geometry g, float3 dir)
{
    Place t = Places[v.thing]; uint3 c = Triangle(g, v.triangle_ - (g.pad1 & 0x7fffffff)); float3 p = Position(g, c.x), a = Position(g, c.y) - p, b = Position(g, c.z) - p; float3x3 m = float3x3(t.x.xyz, t.y.xyz, t.z.xyz);
    return dot(cross(mul(m, a), mul(m, b)), dir) * determinant(m) < 0;
}
bool VoxelHole(VoxelSeen v, float3 at) // cut-out leaves and grates
{
    if (Places[v.thing].instance == ~0u) return true; Geometry g; float2 uv; uint i, k; Material m = VoxelLook(v, at, g, uv, i, k); return m.albedo >= 0 && m.cutoff > 0 && AlbedoMaps.SampleLevel(Linear, float3(uv, m.albedo), 1).a < m.cutoff;
}
Hit Trace(float3 from, float3 dir, float spread, float far, uint which = kSolid)
{
    Hit h = (Hit)0; h.dist = -1; if (!(far > 0.001) || which == 4 || which == kLayers) return h; VoxelRay r; r.from = from; r.dir = dir; r.at = 0; r.far = far; r.level = 0; VoxelSeen v; bool holes, found = false;
    [loop] for (uint k = 0; k < 24 && VoxelNext(r, v, holes); k++) if (!(holes || Places[v.thing].instance == ~0u) || !VoxelHole(v, from + dir * v.dist)) { found = true; break; }
    if (!found) return h;
    Geometry g; float2 uv; uint part; float3 at = from + dir * v.dist; Material m = VoxelLook(v, at, g, uv, h.instance, part); Instance i = Instances[h.instance]; float lod = clamp(log2(v.dist * spread + 1), 0, 6), alpha;
    h.dist = v.dist; h.normal = v.normal; h.material = MaterialOf[i.firstMaterial + part]; h.strength = m.strength; h.nearby = m.nearby; h.clear = i.indoors ? 1 : Through(from, dir, h.dist);
    if (m.ground & 3) { Ground(m, at, h.normal, 1, lod, h.albedo, h.glow, alpha); h.glow *= i.glow; return h; }
    h.albedo = saturate((m.albedo >= 0 ? AlbedoMaps.SampleLevel(Linear, float3(uv, m.albedo), lod).rgb : 1) * Paint(m, uv, lod)); float4 shine = m.glowMap < 0 ? 0 : GlowMaps.SampleLevel(Linear, float3(uv, m.glowMap), lod);
    if (m.ground & 128) shine.rgb = shine.rgb * m.cap.rgb + h.albedo * (shine.a * m.cap.w);
    h.glow = m.glowMap >= 0 ? shine.rgb * m.glow.rgb * i.glow * (i.indoors ? 1 : lerp(1, m.glow.w, down.w)) : 0; if (m.ground & 8) h.glow = h.albedo * saturate(h.glow.g - 0.04 * m.glow.g);
    if ((m.ground & 80) && !(m.ground & 32)) { float most = max(h.albedo.r, max(h.albedo.g, h.albedo.b)); h.thin = h.albedo / max(most, 0.02) * min(0.25 * waves.y / max(most, 0.04), 8); }
    WithShine(m, uv, lod, 0, h); return h;
}
#else
Hit Trace(float3 from, float3 dir, float spread, float far, uint which = kSolid)
{
    if (!(far > 0.001)) { Hit none = (Hit)0; none.dist = -1; return none; } // a ray that ends before it starts is not allowed, and the card may do anything with it
    RayDesc r; r.Origin = from; r.Direction = dir; r.TMin = 0.001; r.TMax = far;
    RayQuery<RAY_FLAG_NONE> q;
    q.TraceRayInline(Scene, RAY_FLAG_NONE, which, r);
    while (q.Proceed())
    {
        // Only reached for leaves and other cut-out materials.
        Geometry g;
        Material m = Lookup(q.CandidateInstanceID(), q.CandidateGeometryIndex(), g); if (pastPlants && (m.ground & 16)) continue;
        if (m.albedo < 0 || m.cutoff <= 0) { q.CommitNonOpaqueTriangleHit(); continue; }
        float2 uv = HitUV(g, m, Triangle(g, q.CandidatePrimitiveIndex()), q.CandidateTriangleBarycentrics());
        float a = seenIn > 0 && m.sharp >= 0 ? SharpLevel(m.sharp, uv, 1).a : AlbedoMaps.SampleLevel(Linear, float3(uv, m.albedo), 0).a;
        if (a >= m.cutoff) q.CommitNonOpaqueTriangleHit();
    }
    Hit h = (Hit)0;
    h.dist = -1;
    if (q.CommittedStatus() != COMMITTED_TRIANGLE_HIT) return h;

    Geometry g;
    Material m = Lookup(q.CommittedInstanceID(), q.CommittedGeometryIndex(), g);
    uint3 t = Triangle(g, q.CommittedPrimitiveIndex());
    float2 uv = HitUV(g, m, t, q.CommittedTriangleBarycentrics());
    float3 p0 = Position(g, t.x);
    float3 n = cross(Position(g, t.y) - p0, Position(g, t.z) - p0);
    n = mul(n, (float3x3)q.CommittedWorldToObject3x4()); { float most = max(abs(n.x), max(abs(n.y), abs(n.z))); n = most > 0 ? normalize(n / most) : -dir; } // tiny triangles: their squares would be too small to count
    h.dist = q.CommittedRayT();
    h.instance = q.CommittedInstanceID();
    h.material = MaterialOf[Instances[h.instance].firstMaterial + q.CommittedGeometryIndex()]; h.strength = m.strength; h.nearby = m.nearby;
    h.normal = dot(n, dir) > 0 ? -n : n;
    h.clear = Instances[h.instance].indoors ? 1 : Through(from, dir, h.dist);
    float lod = clamp(log2(h.dist * spread + 1), 0, 6); footprint = seenIn > 0 ? seenIn * h.dist / sqrt(max(abs(dot(h.normal, dir)), 0.1)) : 0;
    if (m.ground & 3)
    {
        float3 at = from + dir * h.dist; float alpha, best = 0.5; Ground(m, at, h.normal, 1, lod, h.albedo, h.glow, alpha); h.glow *= Instances[h.instance].glow;
        // Is something painted over it here? The strongest layer wins.
        RayDesc near = r; float back = 0.02 + 0.0005 * h.dist; near.Origin = from + dir * (h.dist - back); near.TMin = 0; near.TMax = back * 2;
        RayQuery<RAY_FLAG_NONE> l; l.TraceRayInline(Scene, RAY_FLAG_NONE, kLayers, near);
        while (l.Proceed())
        {
            Geometry lg; Material lm = Lookup(l.CandidateInstanceID(), l.CandidateGeometryIndex(), lg); if (!(lm.ground & 3)) continue;
            uint3 c = Triangle(lg, l.CandidatePrimitiveIndex()); float2 b = l.CandidateTriangleBarycentrics();
            float weight = UV(lg, c.x).x * (1 - b.x - b.y) + UV(lg, c.y).x * b.x + UV(lg, c.z).x * b.y; if (weight <= 0) continue;
            float3 albedo, glow; Ground(lm, at, h.normal, weight, lod, albedo, glow, alpha); if (alpha < best) continue;
            best = alpha; h.albedo = albedo; h.instance = l.CandidateInstanceID(); h.glow = glow * Instances[h.instance].glow; h.strength = lm.strength; h.nearby = lm.nearby; h.material = MaterialOf[Instances[h.instance].firstMaterial + l.CandidateGeometryIndex()];
        }
        return h;
    }
    float perMetre = 0;
    if (footprint > 0 && max(m.sharp, max(m.sharpGlow, m.sharpCap)) >= 0)
    {
        float2 u0 = UV(g, t.x), a = (UV(g, t.y) - u0) * m.st.xy, b = (UV(g, t.z) - u0) * m.st.xy; float3x3 turn = (float3x3)q.CommittedObjectToWorld3x4();
        perMetre = sqrt(abs(a.x * b.y - a.y * b.x) / max(length(cross(mul(turn, Position(g, t.y) - p0), mul(turn, Position(g, t.z) - p0))), 1e-9));
    }
    h.albedo = saturate((Sharp(m.sharp) ? SharpAt(m.sharp, uv, perMetre).rgb : m.albedo >= 0 ? AlbedoMaps.SampleLevel(Linear, float3(uv, m.albedo), lod).rgb : 1) * Paint(m, uv, lod));
    float4 shine = m.glowMap < 0 ? 0 : Sharp(m.sharpGlow) ? SharpAt(m.sharpGlow, uv, perMetre) : GlowMaps.SampleLevel(Linear, float3(uv, m.glowMap), lod);
    if (m.ground & 128) shine.rgb = shine.rgb * m.cap.rgb + h.albedo * (shine.a * m.cap.w); // creatures and plants that also glow in their own colour, where the glow picture's alpha says so
    h.glow = m.glowMap >= 0 ? shine.rgb * m.glow.rgb * Instances[h.instance].glow * (Instances[h.instance].indoors ? 1 : lerp(1, m.glow.w, down.w)) : 0; // outside, many things glow differently at night
    if (m.ground & 8) h.glow = h.albedo * saturate(h.glow.g - 0.04 * m.glow.g) ;
    // A quarter of the light comes through a leaf, however dark it looks from the front: kelp is nearly black there and glows green against the sun. On its way it passes the leaf's colour once more, so it comes out more colourful than what bounces off.
    // What the surface shows gets multiplied by its own colour later on, so that is taken out here.
    if ((m.ground & 80) && !(m.ground & 32)) { float most = max(h.albedo.r, max(h.albedo.g, h.albedo.b)); h.thin = h.albedo / max(most, 0.02) * min(0.25 * waves.y / max(most, 0.04), 8); }
    WithShine(m, uv, lod, perMetre, h); return h;
}
#endif

// Light that comes to the sea's surface from below at a flat angle does not get out: all of it is thrown back down (total reflection). So a ray that looks for light goes on from there, down again.
// That part ends after 25 m: the water has swallowed most of the light by then, and a longer one costs as much as the ray itself.
// from and dir are then those of its last part, and before = how long the first one was. 8192 in the switches: it leaves the water like any other.
Hit TraceWet(inout float3 from, inout float3 dir, float spread, float far, out float before)
{
    before = 0; float up = dir.y > 0.02 ? (sunFade.w - from.y) / dir.y : -1;
    if (((uint)sunColor.w & 8192) || up <= 0 || up > min(far, 80) || 1 - dir.y * dir.y < kAir * kAir) return Trace(from, dir, spread, far);
    Hit h = Trace(from, dir, spread, up); if (h.dist >= 0) return h;
    float3 way = Through(from, dir, up); from += dir * up; from.y = sunFade.w - 0.001; dir.y = -dir.y; h = Trace(from, dir, spread, min(far - up, 25)); h.clear *= way; before = up; return h;
}
uint Next(inout uint s) { s = s * 747796405u + 2891336453u; uint w = ((s >> ((s >> 28) + 4)) ^ s) * 277803737u; return (w >> 22) ^ w; }
float Rand(inout uint s) { return (Next(s) >> 8) * 5.9604645e-8; }

// True if nothing solid is in the way.
// Something new, a rock the game has just loaded, fades into the shadows like it fades into the picture: each ray sees it by chance, more often every time.
bool TooNew(uint instance, float3 from)
{
    uint born = Instances[instance].born; if (born == ~0u || reach.w <= 0) return false;
    float there = saturate((((frame & 0xffffff) - born) & 0xffffff) / reach.w); uint s = asuint(from.x) ^ asuint(from.z) * 31 ^ frame * 7919 ^ instance; Next(s); return Rand(s) >= there;
}
// How far away something is that lies in the way, not always the nearest. Below 0: nothing.
#ifdef NO_RAYS
float Blocked(float3 from, float3 dir, float dist)
{
    if (!(dist > 0.001)) return -1; VoxelRay r; r.from = from; r.dir = dir; r.at = 0; r.far = dist; r.level = 0; VoxelSeen v; bool holes;
    [loop] for (uint k = 0; k < 24 && VoxelNext(r, v, holes); k++) if (!(holes || Places[v.thing].instance == ~0u) || !VoxelHole(v, from + dir * v.dist)) return v.dist;
    return -1;
}
#else
float Blocked(float3 from, float3 dir, float dist)
{
    if (!(dist > 0.001)) return -1;
    RayDesc r; r.Origin = from; r.Direction = dir; r.TMin = 0.001; r.TMax = dist;
    RayQuery<RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH> q;
    q.TraceRayInline(Scene, RAY_FLAG_NONE, kSolid, r);
    while (q.Proceed())
    {
        Geometry g;
        if (TooNew(q.CandidateInstanceID(), from)) continue;
        Material m = Lookup(q.CandidateInstanceID(), q.CandidateGeometryIndex(), g);
        if (m.albedo < 0 || m.cutoff <= 0) { q.CommitNonOpaqueTriangleHit(); continue; }
        float2 uv = HitUV(g, m, Triangle(g, q.CandidatePrimitiveIndex()), q.CandidateTriangleBarycentrics());
        if (AlbedoMaps.SampleLevel(Linear, float3(uv, m.albedo), 1).a >= m.cutoff) q.CommitNonOpaqueTriangleHit();
    }
    return q.CommittedStatus() == COMMITTED_NOTHING ? -1 : max(q.CommittedRayT(), 0);
}
#endif
bool Clear(float3 from, float3 dir, float dist) { return Blocked(from, dir, dist) < 0; }
// The way to the sun. Waves throw its light about, so under water it comes from a patch of the sea and not from one point: shadows get softer the farther away the thing is that casts them.
// In the air it is almost a point. r: two numbers from 0 to 1.
float SunWide(float3 p) { return reach.z * lerp(0.12, 1, saturate((sunFade.w - p.y) * 0.25)); }
float3 SunWay(float3 p, float2 r)
{
    float3 to = -SunTo(p); float wide = SunWide(p); if (wide <= 0) return to;
    float3 x = normalize(cross(to, abs(to.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0))), y = cross(to, x); float a = r.x * 6.2831853, q = sqrt(r.y) * wide;
    return normalize(to + (x * cos(a) + y * sin(a)) * q);
}
// The same as Blocked for a ray to the sun. Where the light bends at the sea's surface, the ray does too.
float SunBlocked(float3 p, float3 to)
{
    static const float most = 200; bool bends = p.y < sunFade.w && to.y > 0.02 && any(abs(sunWet.xyz - sunDir.xyz) > 1e-4); float up = bends ? (sunFade.w - p.y) / to.y : most;
    float b = Blocked(p, to, min(up, most)); if (b >= 0 || up >= most) return b;
    b = Blocked(p + to * up, -sunDir.xyz, most - up); return b < 0 ? b : b + up;
}
bool SunClear(float3 p, float3 to) { return SunBlocked(p, to) < 0; }
float3 Around(float3 n, inout uint s)
{
    float z = Rand(s) * 2 - 1, a = Rand(s) * 6.2831853, q = sqrt(max(0, 1 - z * z));
    return normalize(n * 1.0001 + float3(q * cos(a), q * sin(a), z));
}
