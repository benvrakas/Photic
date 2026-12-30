// The glowing things around the camera as points of light, so that nothing has to find them by chance. Made anew every frame in plugin.cpp.
struct Spot { float3 at; float range; float3 light; float size; float3 normal; uint indoors; }; // indoors: the lowest bit; the rest is "nearby" of GlowBoost, in sixteenths
float NearbyOf(Spot o) { return (o.indoors >> 1) / 16.0; }
 // light = glow * area. normal: which way it shines; short when it shines to many sides
StructuredBuffer<Spot> Spots : register(t0, space3);
static const uint kSpots = 512;
// A spot is only for choosing. The light and the ray belong to one of these points, which lie on the bright pieces the spot was made from,
// so that the water around a net of glowing veins shows the net, and the water around a school of fish the fish.
struct Point { float3 at; uint normal; float3 light; float size; };
StructuredBuffer<Point> Points : register(t1, space3);
static const uint kPoints = 8;
Spot PointOf(uint spot, float random)
{
    Point a = Points[spot * kPoints + min(kPoints - 1, (uint)(random * kPoints))]; Spot o = Spots[spot];
    o.at = a.at; o.light = a.light; o.size = a.size; o.normal = (float3(a.normal & 1023, a.normal >> 10 & 1023, a.normal >> 20 & 1023) - 512) / 511;
    return o;
}

// Light of one spot at a point, as an average over all directions, before the water in between. soft: metres over which the point is smeared out.
float3 SpotLight(Spot o, float3 p, float soft, out float3 dir, out float dist)
{
    float3 d = o.at - p; float dd = dot(d, d); dist = sqrt(dd); dir = d / max(dist, 1e-4);
    float x = dd / (o.range * o.range);
    if (x >= 1) return 0;
    float seen = saturate(-dot(o.normal, dir)) + (1 - length(o.normal)) * 0.25; // share of its area that faces the point
    float boost = GlowBoost(dd, NearbyOf(o));
    return o.light * (seen * boost * (1 - x) * (1 - x) / (12.5663706 * (dd + o.size * o.size + soft * soft)));
}
// Fog aims at the spots nearby by itself, for a sharp glow. The rest of their light goes through the light grid, which is coarse but cheap.
// This is the share of a spot that counts as nearby. It fades from half way, so there is no border.
float NearRange(float3 p) { return clamp(4 + 0.08 * distance(p, eye.xyz), 4, 10); }
float NearShare(float dist, float range) { return smoothstep(1, 0.5, dist / range); }
// Light of the chosen point, given that its spot was chosen for a brightness of w. A point much closer than its spot may only add so much at once.
float3 PointLight(uint spot, float3 p, float soft, float w, inout uint s, out float3 dir, out float dist)
{
    float3 c = SpotLight(PointOf(spot, Rand(s)), p, soft, dir, dist) / max(w, 1e-9);
    return c * min(1, 6 / max(max(c.r, max(c.g, c.b)), 1e-6));
}
// Whoever aims rays at these must not count them a second time when a ray meets them by chance: AimShare is the share of the light that is aimed for, ByChance what is left for chance.
StructuredBuffer<float> Counted : register(t2, space3); // for every object: how much of its glow is in the list
float AimShare(float dist) { return smoothstep(0.35, 1.2, dist); }
float ByChance(Hit h) { return sky.z > 0 ? 1 - AimShare(h.dist) * Counted[h.instance] : 1; }
float PointReach(float dist) { return max(0.002, dist - 0.05); } // stops just before the surface it lies on
