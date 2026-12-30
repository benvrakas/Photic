// The spots on hunters' eyes that throw a lamp's light back (EyeShine.cs), for a point of what is seen. EyeShine.shader draws them in the picture; glass that shows a traced view asks for the points its rays met.
#define MOST_EYES 32
float4 _EyeAt[MOST_EYES];    // from the camera in the world, half its width
float4 _EyeLook[MOST_EYES];  // where it looks
float4 _EyeLong[MOST_EYES];  // the way of its long side, half its length
float4 _EyeColor[MOST_EYES]; // light it sends to the camera, before the water
float4 _EyeCount;            // how many; width of a pixel one metre away
// Dimmed by the water on the way, but keeping most of its own colour.
float3 EyeWater(float3 t) { return lerp(max(t.r, max(t.g, t.b)), t, 0.4); }
// at: the point, from the camera; pixel: metres a pixel covers there; slack: how exactly the point is known.
float3 EyeSpot(uint i, float3 at, float pixel, float slack)
{
    // The shape lies on the curve of the eyeball from every side. Its middle is the highest place; what stands out further is a lid, a tooth or a rock in front of it.
    float3 n = _EyeLook[i].xyz, p = at - _EyeAt[i].xyz; float2 size = float2(_EyeAt[i].w, _EyeLong[i].w); float high = dot(p, n); if (high > size.y * 0.15 + 0.002 + slack + pixel || high < -size.y * 1.2 - slack - pixel * 3) return 0;
    // Never thinner than a pixel, or it would blink on and off far away. It then gets darker instead.
    float2 wide = max(size, pixel * 0.9), q = float2(dot(p, cross(n, _EyeLong[i].xyz)), dot(p, _EyeLong[i].xyz)) / wide; float r = length(q), edge = pixel * length(q / wide) / max(r, 1e-3);
    float3 color = _EyeColor[i].rgb; float most = max(max(color.r, max(color.g, color.b)), 1e-6), middle = saturate(1 - r * r); float3 tone = color / most;
    return most * lerp(pow(max(tone, 0), 1.7), lerp(tone, 1, 0.08), middle) * ((0.6 + 0.4 * middle) * saturate(0.5 + (1 - r) / max(edge, 1e-4)) * (size.x * size.y / (wide.x * wide.y))); // deep colour at the rim, paler in the middle
}
// All eyes, for a point that a ray met. t: what the water on the way lets through.
float3 EyesAt(float3 at, float3 t)
{
    float3 sum = 0; float far = length(at); [loop] for (uint i = 0; i < (uint)_EyeCount.x; i++) sum += EyeSpot(i, at, far * _EyeCount.y, far * 0.01); return sum * EyeWater(t);
}
