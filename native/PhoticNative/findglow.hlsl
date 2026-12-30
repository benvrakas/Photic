// Where does a glowing thing glow? Runs once for every shape with a glow texture: cuts its triangles into small pieces and
// measures the glow of each. plugin.cpp groups the pieces into a few points of light, so that fog and surfaces can aim at them.
#include "scene.hlsli"
#define geometry stepSize
#define material readFrom
#define split writeTo        // pieces along each side of a triangle
#define triangles last
RWByteAddressBuffer Found : register(u0, space3); // 10 numbers per piece: middle of its glow, glow * area, outward direction, area; in the shape's own space

// Corners of piece k when a triangle is cut into n * n equal ones, as shares of the second and third corner.
void Piece(uint k, uint n, out float2 a, out float2 b, out float2 c)
{
    uint r = (uint)sqrt(k + 0.5), col = k - r * r, j = col / 2;
    // Point (i, j) lies i steps from the first corner towards the opposite side, and j steps along that side.
    #define At(i, j) (float2((i) - (j), j) / n)
    if (col & 1) { a = At(r, j); b = At(r + 1, j + 1); c = At(r, j + 1); }
    else { a = At(r, j); b = At(r + 1, j); c = At(r + 1, j + 1); }
}
// TRIAL(T-85): is something painted over the ground here, so that its own glow is not seen? As in Trace, scene.hlsli.
bool Covered(float3 at, float3 n, float lod)
{
#ifndef NO_RAYS
    RayDesc r; r.Origin = at + n * 0.03; r.Direction = -n; r.TMin = 0; r.TMax = 0.06; RayQuery<RAY_FLAG_NONE> l; l.TraceRayInline(Scene, RAY_FLAG_NONE, kLayers, r);
    while (l.Proceed())
    {
        Geometry g; Material m = Lookup(l.CandidateInstanceID(), l.CandidateGeometryIndex(), g); if (!(m.ground & 3)) continue;
        uint3 c = Triangle(g, l.CandidatePrimitiveIndex()); float2 b = l.CandidateTriangleBarycentrics(); float weight = UV(g, c.x).x * (1 - b.x - b.y) + UV(g, c.y).x * b.x + UV(g, c.z).x * b.y; if (weight <= 0) continue;
        float3 albedo, glow; float alpha; Ground(m, at, n, weight, lod, albedo, glow, alpha); if (alpha >= 0.5) return true;
    }
#endif
    return false;
}
[numthreads(64, 1, 1)]
void FindGlow(uint i : SV_DispatchThreadID)
{
    uint per = split * split;
    if (i >= triangles * per) return;
    Geometry g = Geometries[geometry]; Material m = Materials[material];
    uint3 t = Triangle(g, i / per);
    float3 p0 = Position(g, t.x), e1 = Position(g, t.y) - p0, e2 = Position(g, t.z) - p0, n = cross(e1, e2);
    float2 u0 = UV(g, t.x) * m.st.xy + m.st.zw, f1 = UV(g, t.y) * m.st.xy + m.st.zw - u0, f2 = UV(g, t.z) * m.st.xy + m.st.zw - u0;
    float2 a, b, c; Piece(i % per, split, a, b, c);
    if (m.ground & 3)
    {
        float2 w1 = UV(g, t.y) - UV(g, t.x), w2 = UV(g, t.z) - UV(g, t.x); float w0 = UV(g, t.x).x, size = length(n) * 0.5 / per; n /= max(length(n), 1e-20);
        float3 all3 = 0, where = 0; float w = 0; bool hidden = false; float lod = clamp(0.5 * log2(max(size * place.w * place.w * m.st.x * m.st.x * 128 * 128 / 16, 1)), 0, 7);
        for (uint k = 0; k < 16; k++)
        {
            float2 x, y, z; Piece(k, 4, x, y, z); float2 q = (x + y + z) / 3; q = a + (b - a) * q.x + (c - a) * q.y;
            float3 p = p0 + e1 * q.x + e2 * q.y, albedo, l; float alpha; Ground(m, p * place.w + place.xyz, n, w0 + w1.x * q.x + w2.x * q.y, lod, albedo, l, alpha); if (alpha < 0.5) l = 0;
            if (!(m.ground & 4) && k % 4 == 0) hidden = Covered(p * place.w + place.xyz, n, lod); if (hidden) l = 0; // the lowest layer goes on beneath the others
            float v = max(l.r, max(l.g, l.b)) + 1e-9; all3 += l; where += p * v; w += v;
        }
        where /= w; all3 *= size / 16;
        Found.Store4(i * 40, asuint(float4(where, all3.r))); Found.Store4(i * 40 + 16, asuint(float4(all3.gb, n.xy))); Found.Store2(i * 40 + 32, asuint(float2(n.z, size)));
        return;
    }
    float texels = abs(f1.x * f2.y - f1.y * f2.x) * 0.5 / per * 128 * 128 / 16, lod = clamp(0.5 * log2(max(texels, 1)), 0, 7);
    float3 sum = 0, at = 0; float all = 0;
    for (uint k = 0; k < 16; k++)
    {
        float2 x, y, z; Piece(k, 4, x, y, z);
        float2 q = (x + y + z) / 3; q = a + (b - a) * q.x + (c - a) * q.y;
        float4 shine = GlowMaps.SampleLevel(Linear, float3(u0 + f1 * q.x + f2 * q.y, m.glowMap), lod); float3 l = shine.rgb;
        if (m.ground & 128) l = l * m.cap.rgb + saturate(m.tint.rgb * (m.albedo >= 0 ? AlbedoMaps.SampleLevel(Linear, float3(u0 + f1 * q.x + f2 * q.y, m.albedo), lod).rgb : 1)) * (shine.a * m.cap.w); // as in Lookup, scene.hlsli
        if (m.ground & 8) l = saturate(l.g - 0.04) * saturate(m.tint.rgb * (m.albedo >= 0 ? AlbedoMaps.SampleLevel(Linear, float3(u0 + f1 * q.x + f2 * q.y, m.albedo), lod).rgb : 1));
        // Leaves, and cards with a picture of a shoal on them: only the parts that are there.
        if (m.cutoff > 0 && m.albedo >= 0 && AlbedoMaps.SampleLevel(Linear, float3(u0 + f1 * q.x + f2 * q.y, m.albedo), lod).a < m.cutoff) l = 0;
        float w = max(l.r, max(l.g, l.b)) + 1e-9;
        sum += l; at += (e1 * q.x + e2 * q.y) * w; all += w;
    }
    float area = length(n) * 0.5 / per;
    n /= max(length(n), 1e-20);
    at = p0 + at / all; sum *= area / 16;
    Found.Store4(i * 40, asuint(float4(at, sum.r))); Found.Store4(i * 40 + 16, asuint(float4(sum.gb, n.xy))); Found.Store2(i * 40 + 32, asuint(float2(n.z, area)));
}
