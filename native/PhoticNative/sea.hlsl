// What the sea's surface mirrors, and what stands above it seen from below. Sea.shader draws where the surface is (SeaPlace); every pixel of it
// sends one ray, and Sea.shader mixes in the result a frame later. Works in both traced modes, with light from the cache, so it is nearly free of grain.
#include "scene.hlsli"
#include "cache.hlsli"
#ifdef GLASS
#include "glowlist.hlsli"
#endif
// Built a second time with GLASS defined: for windows and pool water (Glass.shader), where the normal can face either way and whatever lies beyond the rays is added here.
#ifdef GLASS
// The finished, smoothed light on a place that is also in the picture (Out, at the size of the frame). The cache is coarse, and seen directly its cells show as blotches. a = how surely it is that place.
float4 PictureLight(float3 p, float3 n)
{
    if ((uint)sunColor.w & 4) return 0; // not smoothed
    float3 v = p - eye.xyz, f = cross(right.xyz, down.xyz); float d = dot(v, f) / dot(corner.xyz, f); if (d < 0.05) return 0;
    v = v / d - corner.xyz; float2 uv = float2(dot(v, right.xyz) / dot(right.xyz, right.xyz), dot(v, down.xyz) / dot(down.xyz, down.xyz)), edge = min(uv, 1 - uv); if (any(edge <= 0)) return 0;
    float2 at = uv * float2(width, height) - 0.5, c = floor(at), k = at - c; float4 sum = 0;
    for (int y = 0; y < 2; y++) for (int x = 0; x < 2; x++)
    {
        int2 q = clamp(int2(c) + int2(x, y), 0, int2(width, height) - 1); float4 h = Surface[q]; if (h.x <= 0) continue;
        float w = (x ? k.x : 1 - k.x) * (y ? k.y : 1 - k.y) * saturate(2 - abs(h.x - d) / (0.012 * d + 0.03)) * saturate(dot(normalize(h.yzw), n) * 4 - 2.4); sum += float4(Out[q].rgb, 1) * w;
    }
    return sum.a > 0.02 ? float4(sum.rgb / sum.a, saturate(sum.a * 4) * saturate(min(edge.x, edge.y) * 25)) : 0;
}
// Light on a place in a room that is seen through glass and that the picture does not show. Rooms are lit by small glowing strips, which few random rays meet: from the light memory alone the walls were full of grey and white blotches.
// So one ray goes to one of the strips, as for what the picture shows, and every such light is remembered: hundreds fall into each cell in every picture, which makes the memory there even, without grain. Up to 64 of the things in the list are weighed; of a longer list another part every time.
float3 RoomLight(float3 p, float3 n, inout uint s)
{
    float3 light = DirectLight(p, n, 0, s), dir = Around(n, s); Hit h = Trace(p, dir, 2, reach.y);
    if (h.dist >= 0) light += (h.glow * GlowBoost(h.dist * h.dist, h.nearby) * h.strength * ByChance(h) + h.albedo * CachedLight(p + dir * h.dist + h.normal * 0.01, h.normal, s)) * h.clear; else light += Surroundings(p, dir, 8);
    light *= min(1, brightest / max(dot(light, float3(0.2126, 0.7152, 0.0722)), 1e-6));
    uint count = (uint)sky.z, step = (count + 63) / 64, pick = 0; if (count == 0) return light; float all = 0, chosen = 0; uint first = min((uint)(Rand(s) * step), step - 1);
    [loop] for (uint i = first; i < count; i += step)
    {
        Spot o = Spots[i]; float3 d = o.at - p; float dd = dot(d, d), x = dd / (o.range * o.range); if (x >= 1) continue; d /= max(sqrt(dd), 1e-4);
        float w = max(o.light.r, max(o.light.g, o.light.b)) * max(dot(n, d) + 0.2, 0) * (max(-dot(o.normal, d), 0) + (1 - length(o.normal)) * 0.25 + 0.1) * (1 - x) * (1 - x) / (dd + o.size * o.size + 0.1); if (w <= 0) continue;
        all += w; if (Rand(s) * all < w) { chosen = w; pick = i; }
    }
    if (chosen <= 0) return light; Spot o = PointOf(pick, Rand(s)); float3 to; float far; float3 c = SpotLight(o, p, 0, to, far) * (4 * saturate(dot(n, to)) * AimShare(far)) * (all / chosen * step); if (!(o.indoors & 1)) c *= Through(p, to, far);
    c *= min(1, brightest / max(dot(c, float3(0.2126, 0.7152, 0.0722)), 1e-6)); return any(c > 1e-5) && Clear(p, to, PointReach(far)) ? light + c : light;
}
float3 SoftLight(float3 p, float3 n, inout uint s) { float3 sum = 0; for (int k = 0; k < 4; k++) sum += CachedLight(p, n, s); sum /= 4; return sum + Hint(p, dot(sum, float3(0.2126, 0.7152, 0.0722))); }
#define SeaPlace GlassPlace
#define SeaOld GlassOld
#define SeaOut GlassOut
#define SeaRays GlassRays
Texture2D<float4> SeaPlace : register(t14);     // distance along the view (0 = no pane), the normal folded flat, and packed in a: kind (see SeaRays), and the slope of the sea where the bent way meets it (0 = there is none)
float3 Unfold(float2 o) { float3 n = float3(o, 1 - abs(o.x) - abs(o.y)); if (n.z < 0) n.xy = (1 - abs(n.yx)) * float2(n.x < 0 ? -1 : 1, n.y < 0 ? -1 : 1); return normalize(n); }
float3 Tight(float c) { return Unfold(float2(floor(c / 4096), fmod(c, 4096)) / 4095 * 2 - 1); }   // two numbers of 12 bits: tanks have two normals to tell
// Two marks travel along with the normal: fewer rays for this pane (one in four points a picture, though the glass has the full size), and nothing mirrored.
bool Few(float4 g) { return g.w > 16700000 ? g.y < 0 : g.z > 2 && g.z < 6; }
bool Mixed(float4 g) { return g.w < 16700000 && g.z > 6; } // the picture shows most of what is behind this pane, and the rays go the same way as it does: see Within
bool Rides(float4 g) { return g.w < 16700000 && g.y > 6; } // glass of the vehicle around the eye, which moved along with it
bool Dull(float4 g) { return g.w > 16700000 ? g.z < 0 : g.y > (Rides(g) ? 10 : 2); }
float3 Facing(float4 g) { if (g.w > 16700000) return Tight(g.y < 0 ? -g.y - 1 : g.y); if (g.y > 6) g.y -= 8; if (g.y > 2) g.y -= 4; if (g.z > 6) g.z -= 8; if (g.z > 2) g.z -= 4; float3 n = float3(g.yz, 1 - abs(g.y) - abs(g.z)); if (n.z < 0) n.xy = (1 - abs(n.yx)) * float2(n.x < 0 ? -1 : 1, n.y < 0 ? -1 : 1); return normalize(n); }
Texture2D<float4> SeaOld : register(t15);
RWTexture2D<float4> SeaOut : register(u22);  // twice as high as the picture: what is mirrored, and below that what is seen through a pane that bends the light
#else
Texture2D<float4> SeaPlace : register(t11);  // distance along the view (0 = no water here), normal upwards
Texture2D<float4> SeaOld : register(t12);    // the last result
RWTexture2D<float4> SeaOut : register(u21);  // twice as high as the picture. Upper half: what is mirrored, a = share that comes from beyond what the rays know: the sky, or open water.
                                             // Lower half: what is seen through the surface. From below the same; from above without what the water takes away, a = metres to it
#endif
#define LinearClamp SkyClamp
#ifdef GLASS
// The glass has a size of its own: half that of the picture, or all of it. Then the bent view gets a ray for every pixel, and what is mirrored one for every fourth, taking turns.
RWTexture2D<float4> GlassWork[2] : register(u23);
#define Held GlassWork
#define kRay 0
#define kThrough 1
#define width stepSize
#define height readFrom
#define kFine (writeTo != 0)
#else
#define Held Work
#define kRay 15
#define kThrough 7                           // this one gets its own contents later in the frame
#endif
#define kDeepest 80.0
#define kSways 600.0   // added to the distance of plants that sway: the game moves them while it draws them, ours stand still. Glass.shader rather takes those from the picture
#define flags ((uint)sunColor.w)

float3 Way(uint2 id) { float2 uv = (id + 0.5) / float2(width, height); return corner.xyz + right.xyz * uv.x + down.xyz * uv.y; }
float Bright(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }

// What a ray from the surface meets. clear: with what the water on the way takes away.
float4 Meets(float3 p, float3 dir, float reach_, bool feed, inout uint s)
{
    // Starts on the still sea's level at least: waves lift the surface over rocks that stick out of it.
    bool through = reach_ < 1000; seenIn = length(right.xyz) / width; Hit h = Trace(p + dir * 0.03, dir, through ? 0.05 : 0.3, reach_); seenIn = 0; if (h.dist < 0) return float4(0, 0, 0, through ? reach_ : 1);
    float3 at = p + dir * h.dist + h.normal * 0.01;
    float3 fresh = 0; bool known = Known(at, h.normal); // a thing that moves fast leaves the places behind that know its light
    if (feed || !known)
    {
        // Feeds the cache for the place it hit, as Gather does.
        float3 q = at, m = h.normal; float outside = Instances[h.instance].indoors ? 0 : 1;
        float3 light = DirectLight(q, m, outside, s, false), away = Around(m, s); Hit f = Trace(q, away, 2, reach.y);
        if (f.dist >= 0) light += (f.glow * GlowBoost(f.dist * f.dist, f.nearby) * f.strength + f.albedo * CachedLight(q + away * f.dist + f.normal * 0.01, f.normal, s)) * f.clear;
        else light += Surroundings(q, away, 8);
        Remember(q, m, light, s); fresh = light;
    }
    float3 got = known ? CachedLight(at, h.normal, s) : fresh; float facing = -dot(SunTo(at), h.normal);
    if (through && facing > 0 && ripple.z != 0)
    {
        // The cache only knows the sun's light on average. The net of light the waves throw is put on top.
        float3 sun = SunHas(at) * SunLeft(at) * facing; if (max(sun.r, max(sun.g, sun.b)) > 0.002 && SunClear(at, -SunTo(at))) got = max(got * 0.2, got + sun * (Ripple(at, ripple.z, 0.125) - 1));
    }
    float3 c = Sane(h.glow * max(1, h.strength) + h.albedo * got); c *= min(1, brightest / max(Bright(c), 1e-6));
    return through ? float4(c, h.dist) : float4(c * h.clear * strength.z, 1 - dot(h.clear, 1.0 / 3));
}
#ifdef GLASS
// What a ray from a pane meets; a = how far away it is.
// bare: seen through the pane. Without what the water on the way does to it, Glass.shader adds that; a = -2 - distance: there is only air on the way.
Hit Seen(float3 p, float3 dir, float most = 1000, uint which = kSolid, float from = 0.03) { seenIn = length(right.xyz) / width; Hit h = Trace(p + dir * from, dir, 0.3, most, which); seenIn = 0; return h; }
// Plants sway in the picture and stand still for the rays. Seeing both, one beside the other, looks like two plants. So where the picture shows what is at a place, rays go through plants there, and Glass.shader takes the plants from the picture.
// Only what lies outside the picture, or behind the frame (nearer than the pane), still comes from the rays.
bool InPicture(float3 p, float pane)
{
    float3 v = p - eye.xyz, f = cross(right.xyz, down.xyz); float d = dot(v, f) / dot(corner.xyz, f); if (d < 0.05) return false; v = v / d - corner.xyz;
    float2 uv = float2(dot(v, right.xyz) / dot(right.xyz, right.xyz), dot(v, down.xyz) / dot(down.xyz, down.xyz)); if (any(min(uv, 1 - uv) < 0.015)) return false; uint w, h; Surface.GetDimensions(w, h); float z = Surface[uint2(uv * float2(w, h))].x; return z <= 0 || z > pane;
}
Hit SeenPast(float3 p, float3 dir, float pane, uint which)
{
    if (flags & 2048) return Seen(p, dir, 1000, which); pane += 0.12 + pane * 0.03; if (which == kOutside) pane = max(pane, 3.5); // its own arms and hull hide what is behind them, too
    pastPlants = InPicture(p + dir * 3, pane) && InPicture(p + dir * 8, pane) && InPicture(p + dir * 24, pane); Hit h = Seen(p, dir, 1000, which);
    if (!pastPlants && h.dist >= 0 && (Materials[h.material].ground & 16) && InPicture(p + dir * h.dist, pane)) { pastPlants = true; h = Seen(p, dir, 1000, which); }
    pastPlants = false; return h;
}
// Whether the water leaves anything of a thing that far away. What nobody can see needs no shadow rays.
bool Shows(float3 p, float3 dir, float dist) { return dot(Through(p, dir, dist), 1) > 0.03; }
// kAcross: metres. Whatever stands closer behind a pane is there with only air before it, also what belongs to the outer wall, such as the window's frame. What is further away and not part of a room stands in the water beyond another pane. The bent way goes on as it is there: bent a second time, it met things twice that stand between the two, such as the ribs of a dome.
#define kAcross 3.0
float4 Beyond(float3 p, float3 dir, Hit h, bool feed, inout uint s, bool bare = false, bool intoAir = false)
{
    bool shows = h.dist < 0 || Shows(p, dir, h.dist);
    // The sky, or the open sea.
    bool up = p.y + dir.y * 150 > sunFade.w && p.y > sunFade.w - 1; float3 around = bare && !up ? 0 : Surroundings(p, dir, 512); if (h.dist < 0) return float4(around * strength.z, bare && up ? -302 : 300);
    bool dry = bare && (intoAir && (Instances[h.instance].indoors || h.dist <= kAcross) || p.y > sunFade.w && p.y + dir.y * h.dist > sunFade.w); if (bare) h.clear = 1;
    float3 at = p + dir * h.dist + h.normal * 0.01;
    float3 fresh = 0; bool known = Known(at, h.normal); // a thing that moves fast leaves the places behind that know its light
    if (feed || !known)
    {
        // Feeds the cache for the place it hit, as Gather does.
        float3 q = at, m = h.normal; float outside = Instances[h.instance].indoors ? 0 : 1;
        float3 light = DirectLight(q, m, outside, s, false), away = Around(m, s); Hit f = Trace(q, away, 2, reach.y);
        if (f.dist >= 0) light += (f.glow * GlowBoost(f.dist * f.dist, f.nearby) * f.strength + f.albedo * CachedLight(q + away * f.dist + f.normal * 0.01, f.normal, s)) * f.clear;
        else light += Surroundings(q, away, 8);
        Remember(q, m, light, s); fresh = light;
    }
    float4 lit = shows ? PictureLight(at, h.normal) : 0; bool room = lit.a < 1 && bare && shows && Instances[h.instance].indoors; if (room) { fresh = RoomLight(at, h.normal, s); Remember(at, h.normal, fresh, s); }
    float3 got = lit.a >= 1 ? 0 : known ? SoftLight(at, h.normal, s) : fresh; float facing = -dot(SunTo(at), h.normal);
    if (lit.a < 1 && bare && shows && !Instances[h.instance].indoors && facing > 0 && ripple.z != 0 && at.y < sunFade.w)
    {
        // Seen directly, so with the net of light the waves throw. The cache only knows the average.
        float3 sun = SunHas(at) * SunLeft(at) * facing; if (!(flags & 4096) && max(sun.r, max(sun.g, sun.b)) > 0.002 && SunClear(at, -SunTo(at))) got = max(got * 0.2, got + sun * (Ripple(at, ripple.z, 0.125) - 1));
    }
    got = lerp(got, lit.rgb, lit.a); float3 c = Sane(h.glow * max(1, h.strength) + h.albedo * got);
    c *= min(1, brightest / max(Bright(c), 1e-6));
    return float4((c * h.clear + around * (1 - h.clear)) * strength.z, dry ? -2 - h.dist : bare && !intoAir && h.dist < 290 && (Materials[h.material].ground & 16) ? kSways + h.dist : min(h.dist, 299)); // how far the thing is, for GlassCalm. Never as much as kSways: the wreck of the Aurora, 700 m away, was taken for a plant at 100 m and stood dark in the water
}
// Where the bent way comes to the sea's surface from below and most of the light is thrown back, the ray goes on down again, as those of the sea itself do. a = 2100 + 1000 * the share that is open water.
bool Thrown(float3 p, float3 dir, float2 slope, Hit h, bool feed, inout uint s, out float4 got)
{
    got = 0; if (dir.y < 0.01 || p.y > sunFade.w) return false;
    float3 n = normalize(float3(slope.x, -1, slope.y)); float nv = -dot(n, dir); if (nv < 0.02) { n = normalize(n - dir * (0.02 - nv)); nv = 0.02; }
    float sin2 = panes.w * panes.w * (1 - nv * nv), cosT = sqrt(max(1 - sin2, 0)), rs = (panes.w * nv - cosT) / (panes.w * nv + cosT), rp = (nv - panes.w * cosT) / (nv + panes.w * cosT); if (sin2 < 1 && rs * rs + rp * rp < 1) return false;
    float up = (sunFade.w - p.y) / dir.y; if (up > 1000 || h.dist >= 0 && h.dist < up) return false;
    float3 back = reflect(dir, n); back.y = -abs(back.y) - 0.001; got = Meets(p + dir * up, normalize(back), 1000, feed, s); got.a = 2100 + 1000 * saturate(got.a); return true;
}
#endif
#ifdef GLASS
// Seen from the water at such a flat angle that nothing gets out: the pane is a mirror, and needs no ray for what is behind it. The one for the mirror gets that share.
float IntoWater(uint sort) { return sort >= 64 ? panes.z : sort >= 40 ? panes.x : panes.y; } // how much thinner the air is, as it seems, for the pane a ray goes through
bool AllMirror(float4 g, float3 view, float3 n) { uint packed = (uint)(g.w + 0.5); return packed >> 18 == 1 && !any(refract(view, n, 1 + (packed & 0x3ffff) / 1000.0)); }
float4 Mirrored(float3 p, float3 dir, bool feed, inout uint s) { return Beyond(p, dir, Seen(p, dir), feed, s); }
#endif
#ifndef GLASS
[numthreads(8, 8, 1)]
void SeaRays(uint2 id : SV_DispatchThreadID)
{
    if (id.x >= width || id.y >= height) return;
    float4 g = SeaPlace[id]; Held[kRay][id] = float4(0, 0, 0, 1);
    if (g.x <= 0) return;
    uint s = id.x + id.y * width; s = Next(s) + frame; s = Next(s);
    float3 way = Way(id), view = normalize(way), p = eye.xyz + way * g.x, dir;
    float3 n = normalize(g.yzw);
    // 32 in the switches: from above, a second ray goes where the light is bent to. 64: from below, one ray for what is mirrored and one for what is seen through the surface.
    Held[kThrough][id] = float4(0, 0, 0, 1); bool feed = ((id.x & 1) + (id.y & 1) * 2) == (frame & 3), above = (eye.y > sunFade.w + waves.x && dot(view, n) < 0.2) || view.y < 0;
    if (above)
    {
        float nv = -dot(n, view); if (nv < 0.02) n = normalize(n - view * (0.02 - nv));
        dir = reflect(view, n); dir.y = abs(dir.y) + 0.001; Held[kRay][id] = Meets(p, normalize(dir), 1000, feed, s);
        // Most of what lies below is in the picture already, sharper. So a quarter of the pixels sends this ray in a frame, half of them near the edges, where the bent view leaves the picture. Calm fills the rest. a below 0: none.
        uint turn = (id.x & 1) + (id.y & 1) * 2; bool edge = id.y * 3 > height * 2 || min(id.x, width - 1 - id.x) * 8 < width; Held[kThrough][id].a = -1;
        if ((flags & 32) && g.x < 200 && (turn == (frame & 3) || edge && turn == 3 - (frame & 3))) { dir = refract(view, n, optics.x); dir.y = min(dir.y, -0.05); Held[kThrough][id] = Meets(p, normalize(dir), kDeepest, feed, s); }
    }
    else
    {
        n = -n; float nv = -dot(n, view); if (nv < 0.02) { n = normalize(n - view * (0.02 - nv)); nv = 0.02; }
        float sin2 = panes.w * panes.w * (1 - nv * nv), cosT = sqrt(max(1 - sin2, 0)), rs = (panes.w * nv - cosT) / (panes.w * nv + cosT), rp = (nv - panes.w * cosT) / (nv + panes.w * cosT), fresnel = sin2 >= 1 ? 1 : 0.5 * (rs * rs + rp * rp);
        float3 down_ = reflect(view, n), up = sin2 < 1 ? refract(view, n, panes.w) : float3(0, 1, 0); down_.y = -abs(down_.y) - 0.001; up.y = abs(up.y) + 0.001;
        // With one ray this must pick the same as Sea.shader: the mirror where it is the stronger of the two.
        if (!(flags & 64)) Held[kRay][id] = Meets(p, normalize(fresnel > 0.5 ? down_ : up), 1000, feed, s);
        else
        {
            if (fresnel > 0.03) Held[kRay][id] = Meets(p, normalize(down_), 1000, feed && fresnel > 0.5, s);  // straight up hardly anything is mirrored
            if (sin2 < 1) Held[kThrough][id] = Meets(p, normalize(up), 1000, feed && fresnel <= 0.5, s);
        }
    }
}
#endif

#ifdef GLASS
// What a pane mirrors, and what is seen through it where it bends the light. The points that get a ray are gathered first, in squares of 16 x 16: only every fourth one mirrors in a picture, and the card works on 32 points in step, so with one thread per point three quarters of it stood idle.
// sort: 0 = the light goes straight on, 1 = from water into air, from 2 = from air into water, at a pane that is (sort - 2) * 0.04 m behind this one, from 40 = out of a vehicle, whose own hull and arms end (sort - 40) * 0.2 m further on, 64 = into a tank.
struct Pane { float4 g; float3 view, p, n; uint sort, packed, s; };
bool At(uint2 id, out Pane o)
{
    o = (Pane)0; o.g = SeaPlace[id]; if (o.g.x <= 0) return false; o.s = id.x + id.y * width; o.s = Next(o.s) + frame; o.s = Next(o.s);
    float3 way = Way(id); o.view = normalize(way); o.p = eye.xyz + way * o.g.x; o.n = Facing(o.g); o.packed = (uint)(o.g.w + 0.5); o.sort = o.packed >> 18;
    // Every frame looks at another spot within the pixel, still on the pane, so that fine detail in the reflection settles instead of flickering.
    float2 spot = (id + float2(Rand(o.s), Rand(o.s))) / float2(width, height); float3 other = corner.xyz + right.xyz * spot.x + down.xyz * spot.y; float along = dot(other, o.n);
    if (abs(along) > 0.05 * length(other)) { float t = dot(o.p - eye.xyz, o.n) / along; if (abs(t - o.g.x) < 0.05 * o.g.x) { o.p = eye.xyz + other * t; o.view = normalize(other); } }
    if (dot(o.n, o.view) > 0) o.n = -o.n; float facing = -dot(o.n, o.view); if (facing < 0.02) o.n = normalize(o.n - o.view * (0.02 - facing)); return true;
}
bool Turn(uint2 id) { return ((id.x & 1) + (id.y & 1) * 2) == (frame & 3); }
bool Feeds(uint2 id) { return Turn(id) && (!kFine || ((id.x >> 1 & 1) + (id.y >> 1 & 1) * 2) == (frame >> 2 & 3)); }
// As Within in Glass.shader.
float2 OnScreen(float3 v) { float3 f = cross(right.xyz, down.xyz); v = v / max(dot(v, f) / dot(corner.xyz, f), 0.05) - corner.xyz; return float2(dot(v, right.xyz) / dot(right.xyz, right.xyz), dot(v, down.xyz) / dot(down.xyz, down.xyz)); }
float3 Within(float3 view, float3 dir)
{
    float2 own = OnScreen(view), go = OnScreen(dir) - own, room = max(select(go > 0, 1 - own, own), 1e-4), much = 3 * abs(go) / room; much *= much; own += go * pow(1 + much * much, -0.25); return normalize(corner.xyz + right.xyz * own.x + down.xyz * own.y);
}
void Through(uint2 id)
{
    Pane o; if (!At(id, o)) return; uint s = o.s; bool feed = Feeds(id); float3 view = o.view, n = o.n, p = o.p, dir;
    if (o.sort >= 64)
    {
        // Into a tank: first what is in it, then out again through its far side, or back in where the angle is too flat. There is no fog of ours in it, the game tints it.
        float run = (o.packed & 0x3ffff) / 10000.0; dir = normalize(refract(view, n, panes.z)); Hit h = Seen(p, dir, max(run - 0.05, 0.01)); float4 got; float before = 0;
        if (h.dist < 0) { float3 m = Tight(o.g.z < 0 ? -o.g.z - 1 : o.g.z), q = p + dir * run, on = refract(dir, -m, 1 / panes.z); if (!any(on)) on = reflect(dir, -m); on = normalize(on); before = run; h = Seen(q, on); got = Beyond(q, on, h, feed, s, true, true); if (abs(got.a) < 290 || got.a > 500 && got.a < 1000) got.a += got.a < 0 ? -before : before; }
        else { got = Beyond(p, dir, h, feed, s, true); got.a = -2 - h.dist; }
        Held[kThrough][id] = got; return;
    }
    bool intoAir = o.sort == 1; float past = o.sort >= 40 ? (o.sort - 40) * 0.2 : 0; if (!intoAir && o.sort < 40) p += view * ((o.sort - 2) * 0.04 / max(-dot(n, view), 0.2)); // windows have two panes, and only the outer one bends the light
    dir = refract(view, n, intoAir ? 1 + (o.packed & 0x3ffff) / 1000.0 : IntoWater(o.sort)); if (!any(dir)) return;
    dir = normalize(dir); if (Mixed(o.g)) dir = Within(view, dir); p += dir * past; float3 ahead = cross(right.xyz, down.xyz); Hit h; if (intoAir) h = Seen(p, dir, 1000, kSolid, 0.005); else h = SeenPast(p, dir, dot(p - eye.xyz, ahead) / dot(corner.xyz, ahead), o.sort >= 40 ? kOutside : kSolid);
    float4 got; if (!intoAir && (o.packed & 0x3ffff) && Thrown(p, dir, float2((o.packed >> 9) & 511, o.packed & 511) / 170.0 - 256 / 170.0, h, feed, s, got)) { Held[kThrough][id] = got; return; }
    if (intoAir && (h.dist < 0 || !Instances[h.instance].indoors && h.dist > kAcross)) intoAir = false; // in the water beyond the room
    got = Beyond(p, dir, h, feed, s, true, intoAir); if (abs(got.a) < 290 || got.a > 500 && got.a < 1000) got.a += got.a < 0 ? -past : past; Held[kThrough][id] = got;
}
groupshared uint mirrors, throughs; groupshared uint mirrorAt[256], throughAt[256];
[numthreads(8, 8, 1)]
void GlassRays(uint2 id : SV_DispatchThreadID, uint2 square : SV_GroupID, uint thread : SV_GroupIndex)
{
    if (thread == 0) mirrors = throughs = 0; GroupMemoryBarrierWithGroupSync(); uint k, n;
    for (k = 0; k < 4; k++)
    {
        uint2 q = id * 2 + uint2(k & 1, k >> 1); if (q.x >= width || q.y >= height) continue;
        float4 g = SeaPlace[q]; if (g.x <= 0) { Held[kRay][q] = float4(0, 0, 0, 1); continue; }
        Held[kThrough][q] = float4(0, 0, 0, -1); uint sort = (uint)(g.w + 0.5) >> 18, at = (q.x & 15) | (q.y & 15) << 4; bool turn = Turn(q), half_ = ((q.x + q.y + frame) & 1) == 0, dull = Dull(g), now = !dull && (turn || !kFine);
        if (!dull && !now && half_ && sort == 1) { Pane o; At(q, o); now = AllMirror(g, o.view, o.n); }
        if (now) { InterlockedAdd(mirrors, 1, n); mirrorAt[n] = at; } else Held[kRay][q] = float4(0, 0, 0, dull ? 1 : -1);
        // At full size half of the points take turns, like a chessboard. The others are filled from their neighbours and earlier pictures (Calm). 512: every point.
        if (sort > 0 && (!kFine || (Few(g) ? turn : (flags & 512) || half_))) { InterlockedAdd(throughs, 1, n); throughAt[n] = at; }
    }
    GroupMemoryBarrierWithGroupSync();
    for (k = thread; k < mirrors; k += 64)
    {
        uint2 q = square * 16 + uint2(mirrorAt[k] & 15, mirrorAt[k] >> 4); Pane o; if (!At(q, o)) continue; uint s = o.s;
        Held[kRay][q] = Mirrored(o.p, normalize(reflect(o.view, o.n)), Feeds(q), s);
    }
    for (k = thread; k < throughs; k += 64) Through(square * 16 + uint2(throughAt[k] & 15, throughAt[k] >> 4));
}
bool None(float a) { return a < 0 && a > -1.5; }  // below that: a distance through air
// Where the bent way from an eye to a thing goes through a flat pane: p on it, n towards the eye, eta = how much denser it is behind the pane than before it. Snell's law, solved in four steps.
float3 Crossing(float3 from, float3 p, float3 n, float3 thing, float eta)
{
    float h1 = max(dot(from - p, n), 1e-3), h2 = max(dot(p - thing, n), 1e-3); float3 foot = from - n * h1, l = thing - foot + n * h2; float len = length(l); if (len < 1e-4) return foot; float s = len * h1 / (h1 + h2 / eta);
    for (int k = 0; k < 4; k++) { float r = len - s, a = sqrt(s * s + h1 * h1), b = sqrt(r * r + h2 * h2); s = clamp(s - (s / a - eta * r / b) / (h1 * h1 / (a * a * a) + eta * h2 * h2 / (b * b * b)), 0, len); }
    return foot + l / len * s;
}
float3 Rode(float3 p) { return float3(dot(craftX, float4(p, 1)), dot(craftY, float4(p, 1)), dot(craftZ, float4(p, 1))); }
float3 RodeTurned(float3 n) { return float3(dot(craftX.xyz, n), dot(craftY.xyz, n), dot(craftZ.xyz, n)); }
float Far(float a) { return None(a) ? 0 : a > 2000 ? 300 : a > 500 ? a - kSways : a < 0 ? -a - 2 : a; } // metres to what was seen through the pane
static const float kFromNeighbours = 0.15;
#else
bool None(float a) { return a < 0; }
static const float kFromNeighbours = 0.5;
#endif
void Calm(uint2 id, float4 g, uint part, uint from, int round_, float still)
{
    float4 sum = 0, sq = 0; float weight = 0;
    for (int y = -round_; y <= round_; y++) for (int x = -round_; x <= round_; x++)
    {
        int2 q = clamp(int2(id) + int2(x, y), 0, int2(width, height) - 1); float4 c = Held[from][q]; if (None(c.a) || SeaPlace[q].x <= 0) continue;
        float w = (round_ + 1 - abs(x)) * (round_ + 1 - abs(y)); sum += c * w; sq += c * c * w; weight += w;
    }
    float4 mine = Held[from][id]; if (weight <= 0)
    {
#ifdef GLASS
        SeaOut[id + uint2(0, part * height)] = SeaOld[id + uint2(0, part * height)]; // a point that stands alone where rays and the picture meet, and whose turn it is not: its last colour, not black.
#else
        SeaOut[id + uint2(0, part * height)] = float4(0, 0, 0, kDeepest);
#endif
        return;
    }
    sum /= weight; float4 dev = sqrt(max(0, sq / weight - sum * sum)) * 1.25 + 0.01 * sum, now = None(mine.a) ? sum : lerp(mine, sum, kFromNeighbours);
    float3 p = eye.xyz + Way(id) * g.x - prevEye.xyz;
#ifdef GLASS
    // No ray of its own this time: as far as the nearest thing beside it, which hides what is behind.
    bool lent = None(mine.a); float least = 1e9, most = -1e9; static const int2 beside[8] = { int2(1, 0), int2(-1, 0), int2(0, 1), int2(0, -1), int2(1, 1), int2(-1, 1), int2(1, -1), int2(-1, -1) };
    if (lent) { still *= 0.35; for (int k = 0; k < 8; k++) { float a = Held[from][clamp(int2(id) + beside[k], 0, int2(width, height) - 1)].a; if (None(a)) continue; least = min(least, a); most = max(most, a); if (None(mine.a) || Far(a) < Far(mine.a)) mine.a = a; } }
    // What is seen through the pane moves in the picture like that thing, not like the pane. Walking past a window that is a step away, the pane moves a hundred points in a picture and a plant behind it only a few.
    float3 view = normalize(Way(id)), n = Facing(g); uint packed = (uint)(g.w + 0.5), sort = packed >> 18; if (dot(n, view) > 0) n = -n; float dense = sort == 1 ? 1 + (packed & 0x3ffff) / 1000.0 : IntoWater(sort);
    float3 pane = eye.xyz + Way(id) * g.x + (sort > 1 && sort < 40 ? view * ((sort - 2) * 0.04 / max(-dot(n, view), 0.2)) : 0), on = refract(view, n, dense); bool moved = any(abs(eye.xyz - prevEye.xyz) > 0.0005) && any(on);
    // What is outside stays where it is, but a vehicle's own window was elsewhere a picture ago.
    float3 paneThen = pane, nThen = n; if (Rides(g)) { p = Rode(Way(id) * g.x); paneThen = prevEye.xyz + Rode(pane - eye.xyz); nThen = RodeTurned(n); }
    if (moved) p = Crossing(prevEye.xyz, paneThen, nThen, pane + on * max(Far(mine.a), 0.05), 1 / dense) - prevEye.xyz;
#endif
    float d = dot(p, prevZ.xyz);
    if (prevEye.w > 0 && d > 0)
    {
        float2 uv = float2(dot(p, prevX.xyz) / d + prevX.w, dot(p, prevY.xyz) / d + prevY.w);
#ifdef GLASS
        if (moved && all(uv == saturate(uv)))
        {
            // Was it this thing that stood there? If the thing seen there then would have moved elsewhere since, its colour is of no use here.
            float was = SeaOld.Load(int3(min(uv * float2(width, height), float2(width, height) - 1) + float2(0, part * height), 0)).a; float3 q = Crossing(prevEye.xyz, paneThen, nThen, pane + on * max(Far(was), 0.05), 1 / dense) - prevEye.xyz; float e = dot(q, prevZ.xyz);
            float2 there = e > 0 ? float2(dot(q, prevX.xyz) / e + prevX.w, dot(q, prevY.xyz) / e + prevY.w) : -1; still = was == 0 ? 1 : lerp(still, 1, saturate(length((there - uv) * float2(width, height)) * 0.5 - 0.5));
        }
#endif
        if (all(uv == saturate(uv))) { uv.y = (clamp(uv.y * height, 0.5, height - 0.5) + part * height) / (2.0 * height); float4 old = SeaOld.SampleLevel(LinearClamp, uv, 0); now = lerp(clamp(old, sum - dev, sum + dev), now, still);
#ifdef GLASS
            if (lent && old.a >= least && old.a <= most && least * most > 0 && most < 290) mine.a = old.a; // it was seen itself a picture ago
#endif
        }
    }
#ifdef GLASS
    now.a = None(mine.a) ? 0 : mine.a; // a distance and a mark, not to be blended
#endif
    SeaOut[id + uint2(0, part * height)] = Broken(now) ? float4(0, 0, 0, 1) : now;
}
#ifdef GLASS
float3 Soft(float3 c) { return c / (1 + Bright(c)); }      // so that one very bright pixel does not outweigh its neighbours
float3 Hard(float3 c) { return c / max(1 - Bright(c), 0.02); }
// Where the glass mirrored a place in the last picture. A curved pane, such as the bubble of the Seamoth, moves a mirrored thing quite differently from a flat one, near its middle even the other way.
// So the point on the glass is searched whose mirrored way led there: from this point on, with the slope of that way over the glass. real and then are counted from the eye of the last picture.
bool MirroredThen(uint2 id, float3 real, bool rides, out float3 then)
{
    float2 at = id; then = 0; float fine = length(right.xyz) / width; static const int kStep = 3;
    for (int k = 0; k < 6; k++)
    {
        int2 c = int2(at + 0.5); if (any(c < kStep) || any(c >= int2(width, height) - kStep)) return false;
        float3 p0 = 0, n0 = 0, a = 0, b = 0, moved[2]; float2 e0 = 0, slope[2]; bool there = false;
        for (int j = 0; j < 3; j++)
        {
            bool ok = false;
            for (int side = 1; side >= (j ? -1 : 1) && !ok; side -= 2)
            {
                float4 o = GlassPlace[c + (j == 1 ? int2(kStep, 0) : j == 2 ? int2(0, kStep) : 0) * side]; if (o.x <= 0 || Rides(o) != rides) continue;
                float3 q = Way(c + (j == 1 ? int2(kStep, 0) : j == 2 ? int2(0, kStep) : 0) * side) * o.x, n = Facing(o), p = rides ? Rode(q) : q + eye.xyz - prevEye.xyz; if (rides) n = RodeTurned(n);
                if (j && (dot(n, n0) < 0.98 || abs(length(p) - length(p0)) > 0.05 * length(p0))) continue; // another pane
                float3 way = reflect(normalize(p), n), to = normalize(real - p); if (!j) { a = normalize(cross(to, abs(to.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0))); b = cross(to, a); there = dot(way, to) > 0; }
                float2 e = float2(dot(way - to, a), dot(way - to, b)); if (!j) { p0 = p; n0 = n; e0 = e; } else { slope[j - 1] = (e - e0) / (kStep * side); moved[j - 1] = (p - p0) / (kStep * side); } ok = true;
            }
            if (!ok) return false;
        }
        float det = slope[0].x * slope[1].y - slope[0].y * slope[1].x; if (abs(det) < 0.002 * fine * fine) return false; // hugely enlarged there
        float2 go = -float2(e0.x * slope[1].y - e0.y * slope[1].x, slope[0].x * e0.y - slope[0].y * e0.x) / det; float far = length(go);
        if (far < 0.75) { then = p0 + moved[0] * go.x + moved[1] * go.y; return there; }
        at = c + go * min(1, 60 / far);
    }
    return false;
}
// The rest of the smoothing, once the points around are added up.
void Settle_(uint2 id, float4 g, bool rides, bool sharp, float3 sum, float3 sq, float3 near, float weight, float nearWeight, float closer)
{
    if (weight <= 0) { float4 was = GlassOld[id]; GlassOut[id] = was.a > 0 ? was : float4(0, 0, 0, 1); return; }
    sum /= weight; near /= nearWeight; float away = nearWeight / closer; float3 dev = sqrt(max(0, sq / weight - sum * sum)) * 1.75 + 0.02 * sum, now = near;
    float3 way = Way(id), view = normalize(way); float kept = 0; float3 old = 0; bool moving = rides || any(abs(eye.xyz - prevEye.xyz) > 1e-5); // from a place that stays the same, everything is mirrored where it was
    for (int k = 0; k < 2 && prevEye.w > 0; k++)               // where the mirrored thing was; if nothing fits there, where the pane was
    {
        float3 p = eye.xyz + way * g.x + (k == 0 ? view * away : 0) - prevEye.xyz; bool still = !rides;
        if (rides)
        {
            // The glass of our own vehicle, and the cabin it mirrors, came along. Something further off stood still: from its true place and where the pane was then follows where its mirror image was.
            float3 q = way * g.x; p = Rode(q + (k == 0 ? view * away : 0));
            if (k == 0 && away > craftMore.x) { still = true; float3 real = q + view * away; real -= 2 * dot(view * away, g.yzw) * g.yzw; real += eye.xyz - prevEye.xyz; float3 m = RodeTurned(g.yzw); p = real - 2 * dot(real - Rode(q), m) * m; }
        }
        if (k == 0 && still && moving) { float3 real = way * g.x + view * away, then; real -= 2 * dot(view * away, g.yzw) * g.yzw; if (MirroredThen(id, real + eye.xyz - prevEye.xyz, rides, then)) p = then; }
        float d = dot(p, prevZ.xyz); if (d <= 0) continue;
        float2 uv = float2(dot(p, prevX.xyz) / d + prevX.w, dot(p, prevY.xyz) / d + prevY.w); if (any(uv != saturate(uv))) continue;
        float4 was = GlassOld.SampleLevel(LinearClamp, float2(uv.x, clamp(uv.y * height, 0.5, height - 0.5) / (2.0 * height)), 0); if (was.a <= 0) continue;   // no pane there
        old = Soft(was.rgb); kept = 1; break;
    }
    if (kept > 0) now = lerp(clamp(old, sum - dev, sum + dev), near, sharp ? 0.14 : rides && away < craftMore.x ? 0.05 : 0.07);
    GlassOut[id] = Sane(float4(Hard(now), away));
}
// A mirrored thing seems to stand behind the pane, as far as it is in front of it. When the camera moves, the picture in the pane moves like that thing, not like the pane.
// The points around are read once for the whole square of 8 x 8.
groupshared float4 around_[144], faces[144]; // what they mirror, a = how far away; the way the pane faces there, w = its distance, 0 = no pane
[numthreads(8, 8, 1)]
void GlassCalm(uint2 id : SV_DispatchThreadID, uint2 square : SV_GroupID, uint thread : SV_GroupIndex)
{
    for (uint i = thread; i < 144; i += 64)
    {
        int2 q = clamp(int2(square * 8) + int2(i % 12, i / 12) - 2, 0, int2(width, height) - 1); float4 o = GlassPlace[q]; if (o.x <= 0) { faces[i] = 0; around_[i] = -1; continue; }
        float4 c = Held[kRay][q]; faces[i] = float4(Facing(o), o.x); around_[i] = float4(Soft(c.rgb), c.a);
    }
    GroupMemoryBarrierWithGroupSync(); if (id.x >= width || id.y >= height) return;
    float4 g = GlassPlace[id]; if (g.x <= 0) { GlassOut[id] = 0; GlassOut[id + uint2(0, height)] = 0; return; }
    if (g.w > 262143) Calm(id, g, 1, kThrough, 1, 0.1); else GlassOut[id + uint2(0, height)] = 0; bool rides = Rides(g); uint mid = (thread / 8 + 2) * 12 + thread % 8 + 2; g.yzw = faces[mid].xyz;
    float3 sum = 0, sq = 0, near = 0, look = normalize(Way(id)); float weight = 0, nearWeight = 0, closer = 0; bool sharp = AllMirror(g, look, dot(g.yzw, look) > 0 ? -g.yzw : g.yzw);
    for (int y = -2; y <= 2; y++) for (int x = -2; x <= 2; x++)
    {
        uint at = mid + y * 12 + x; float4 c = around_[at]; if (None(c.a)) continue; float4 o = faces[at]; if (o.w <= 0 || abs(o.w - g.x) > 0.1 * g.x || dot(o.xyz, g.yzw) < 0.9) continue;
        float w = exp((sharp ? -1.5 : -0.5) * (x * x + y * y)); sum += c.rgb; sq += c.rgb * c.rgb; weight++; near += c.rgb * w; closer += w / max(c.a, 0.05); nearWeight += w;
    }
    Settle_(id, g, rides, sharp, sum, sq, near, weight, nearWeight, closer);
}
#else
[numthreads(8, 8, 1)]
void SeaCalm(uint2 id : SV_DispatchThreadID)
{
    if (id.x >= width || id.y >= height) return;
    float4 g = SeaPlace[id]; if (g.x <= 0) { SeaOut[id] = float4(0, 0, 0, 1); SeaOut[id + uint2(0, height)] = float4(0, 0, 0, 1); return; }
    Calm(id, g, 0, kRay, 1, 0.2); if (flags & 96) Calm(id, g, 1, kThrough, (flags & 32) && eye.y > sunFade.w ? 2 : 1, 0.25);
}
#endif
