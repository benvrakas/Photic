// Traces a whole picture from the camera. For tests and picking.
#include "scene.hlsli"

[numthreads(8, 8, 1)]
void Main(uint2 id : SV_DispatchThreadID)
{
    if (id.x >= width || id.y >= height) return;
    // Scramble pixel and frame separately, so neighbouring pixels and frames do not share a pattern.
    uint s = id.x + id.y * width;
    s = Next(s) + frame;
    s = Next(s);
    float2 uv = (id + (bounces > 0 ? float2(Rand(s), Rand(s)) : 0.5)) / float2(width, height);
    float3 pos = eye.xyz, dir = normalize(corner.xyz + right.xyz * uv.x + down.xyz * uv.y);

    Hit h = Trace(pos, dir, 0.1, 300);
    bool found = h.dist >= 0;
    if (bounces < 0) { Out[id] = float4(found ? h.instance : -1, h.dist, 0, 1); return; } // which object is here?
    float3 light = found ? h.glow : 0, carry = 1;
    if (bounces == 0 && found) light += h.albedo * (0.25 + 0.75 * abs(dot(h.normal, dir)));
    for (int i = 0; i < bounces && h.dist >= 0; i++)
    {
        carry *= h.albedo;
        pos += dir * h.dist + h.normal * 0.004;
        float z = Rand(s) * 2 - 1, a = Rand(s) * 6.2831853, q = sqrt(max(0, 1 - z * z));
        dir = normalize(h.normal * 1.0001 + float3(q * cos(a), q * sin(a), z));
        h = Trace(pos, dir, 2, 300);
        if (h.dist >= 0) light += carry * h.glow;
    }
    float4 o = float4(light, found ? 1 : 0);
    Out[id] = frame == 0 ? o : lerp(Out[id], o, 1.0 / (frame + 1));
}
