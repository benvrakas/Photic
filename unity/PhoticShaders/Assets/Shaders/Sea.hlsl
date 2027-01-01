// The waves, for every shader that needs them.
Texture2DArray _SeaShift, _SeaSlope, _SeaSpread; SamplerState trilinearRepeatSampler, sampler_SeaSlope;
#define kDense 1.333 // how much denser water is than air, for light (Settings.Dense)
float _PhoticAbove; // the same for whoever looks down into the sea from above, as the player set it
#define kAbove max(_PhoticAbove, 1.0)
float _PhoticMirrored; // how clearly it mirrors for whoever looks at it from below: 1 = as in reality, 0 = the plain colour of the water instead
float _PhoticBelow; // the same for whoever looks at the sea from below, as the player set it
#define kBelow max(_PhoticBelow, 1.0)
float4 _SeaSizes;     // metres per layer
float4 _SeaMore;      // height of the still water, of the wave at the camera above it, amount of old foam in streaks, amount of foam

// Wakes and drifting foam near the camera (Wakes.compute), in maps that are wrapped around.
Texture2D _Wake, _Froth; SamplerState linearRepeatSampler;
float4 _WakeAt;       // camera x and z, 1 / metres of the map, strength
float4 _FrothAt;      // how far the foam has drifted, 1 / metres of the map, share of the way from the step before to the last one
float WakeEdge(float2 at) { float2 d = abs(at - _WakeAt.xy) * _WakeAt.z; return _WakeAt.z > 0 ? 1 - smoothstep(0.38, 0.47, max(d.x, d.y)) : 0; }
float WakeUp(float2 at) { float2 h = _Wake.SampleLevel(linearRepeatSampler, at * _WakeAt.z, 0).xy; return lerp(h.y, h.x, _FrothAt.w); }
float2 WakeSlope(float2 at) { const float d = 0.25; return float2(WakeUp(at + float2(d, 0)) - WakeUp(at - float2(d, 0)), WakeUp(at + float2(0, d)) - WakeUp(at - float2(0, d))) / (2 * d) * (_WakeAt.w * WakeEdge(at)); }
// x: fresh foam, y: old foam, z: bubbles below the surface, w: stirred water, which has no small waves.
float4 Froth(float2 at) { float edge = _FrothAt.z > 0 ? WakeEdge(at) : 0; [branch] if (edge <= 0) return 0; return _Froth.SampleLevel(linearRepeatSampler, (at - _FrothAt.xy) * _FrothAt.z, 0) * edge; }

// The same foam in a coarser map, 512 m wide. x: trails of large ships, y: old foam in streaks. Past the map as much as there is on average.
Texture2D _FrothFar; float4 _FrothFarAt; // 1 / metres of the map
float2 FrothFar(float2 at)
{
    if (_FrothFarAt.x <= 0) return 0; float2 d = abs(at - _WakeAt.xy) * _FrothFarAt.x, f = _FrothFar.Sample(sampler_SeaSlope, (at - _FrothAt.xy) * _FrothFarAt.x).xy;
    f = lerp(f, float2(0, _FrothFar.SampleLevel(trilinearRepeatSampler, 0.5, 10).y), smoothstep(0.38, 0.47, max(d.x, d.y))); return float2(f.x, f.y * _SeaMore.z * (1 - WakeEdge(at)));
}

// Foam of waves that broke (Wakes.compute, Caps): x fresh and white, y old and being eaten away. A fine map near the camera, a coarse one around it, and past that as much as there is on average.
Texture2D _CapsNear, _CapsFar; float4 _CapsAt; // camera x and z, 1 / metres of each map
float2 Caps(float2 at)
{
    if (_CapsAt.w <= 0) return 0; float2 d = abs(at - _CapsAt.xy); float away = max(d.x, d.y);
    float2 n = _CapsNear.Sample(sampler_SeaSlope, at * _CapsAt.z).xy, f = _CapsFar.Sample(sampler_SeaSlope, at * _CapsAt.w).xy;
    f = lerp(f, _CapsFar.SampleLevel(trilinearRepeatSampler, 0.5, 10).xy, smoothstep(0.38, 0.47, away * _CapsAt.w)); f = lerp(n, f, smoothstep(0.36, 0.46, away * _CapsAt.z)); return float2(f.x, f.y * 0.6);
}
// Fresh foam, old foam, old foam in the lane of a hull, and the bubbles there, all kinds together, for compute shaders, which know no neighbours. wide: metres between the points that are asked for.
float4 AllFoam(float2 at, float wide)
{
    float2 sum = 0, d = abs(at - _CapsAt.xy); float away = max(d.x, d.y);
    [branch] if (_CapsAt.w > 0)
    {
        float far = smoothstep(0.36, 0.46, away * _CapsAt.z);
        [branch] if (far > 0) sum = lerp(_CapsFar.SampleLevel(trilinearRepeatSampler, at * _CapsAt.w, max(0, log2(wide))).xy, _CapsFar.SampleLevel(trilinearRepeatSampler, 0.5, 10).xy, smoothstep(0.38, 0.47, away * _CapsAt.w));
        [branch] if (far < 1) sum = lerp(_CapsNear.SampleLevel(trilinearRepeatSampler, at * _CapsAt.z, max(0, log2(wide * 4))).xy, sum, far);
    }
    float4 f = Froth(at); float lane = saturate(f.w * 1.5); return float4(sum.x + f.x, sum.y * 0.6 + f.y * _SeaMore.z * (1 - lane), f.y * lane, f.z);
}

#include "Calm.hlsl"
// Where a point of the still sea has gone. wide: metres between the points that are asked for; smaller waves are left out.
float3 SeaShift(float2 at, float wide)
{
    float3 sum = 0;
    [unroll] for (int i = 0; i < 4; i++) sum += _SeaShift.SampleLevel(trilinearRepeatSampler, float3(at / _SeaSizes[i], i), max(0, log2(wide * 256 / _SeaSizes[i]) + 0.5)).xyz;
    sum *= 1 - Enclosed(at); sum.y += WakeUp(at) * _WakeAt.w * WakeEdge(at) * saturate(2.5 - wide * 2); return sum;
}
#ifdef UNITY_CG_INCLUDED // compute shaders know no camera
// Close to the surface the picture can be half in the water. p: a point right in front of the lens. How far it is above the water; 0 when the camera is not close.
float LensWater(float2 at) { float2 q = at; [unroll] for (int i = 0; i < 3; i++) q = at - SeaShift(q, 0.04).xz; return SeaShift(q, 0.04).y; }
float LensAbove(float3 p)
{
    float2 eye = _WorldSpaceCameraPos.xz; if (_SeaMore.x < -9000 || abs(_WorldSpaceCameraPos.y - _SeaMore.x - _SeaMore.y) > 1) return 0;
    // The lens is a few centimetres wide, so the water in front of it is taken as a flat slope. Looked up per pixel, the line got steps: the card blends its maps in 256 steps only.
    const float r = 0.08; return p.y - _SeaMore.x - (LensWater(eye + float2(r, 0)) + LensWater(eye - float2(r, 0)) + LensWater(eye + float2(0, r)) + LensWater(eye - float2(0, r))) / 4
        - (p.x - eye.x) * (LensWater(eye + float2(r, 0)) - LensWater(eye - float2(r, 0))) / (2 * r) - (p.z - eye.y) * (LensWater(eye + float2(0, r)) - LensWater(eye - float2(0, r))) / (2 * r);
}
#endif
#include "Roof.hlsl"
// Rings of raindrops: every little square has one drop at a time, each at its own place and moment.
float4 _Weather;      // how hard it rains, seconds, strength of the spray, metres kept free in front of the eye
float3 Hash3(float3 p) { p = frac(p * float3(0.1031, 0.1030, 0.0973)); p += dot(p, p.yxz + 33.33); return frac((p.xxy + p.yxx) * p.zyx); }
float2 RainSlope(float2 at)
{
    float2 sum = 0;
    [unroll] for (int l = 0; l < 3; l++)
    {
        float size = 0.33 + 0.19 * l; float2 q = at / size + l * 17.3, cell = floor(q); float3 own = Hash3(float3(cell, l + 1)); float t = _Weather.y * (1.1 + 0.5 * own.z) + own.x * 7, slot = floor(t), age = t - slot;
        float3 r = Hash3(float3(cell + l * 31, slot % 997)); if (r.z > _Weather.x * 1.2) continue;
        float2 d = frac(q) - 0.5 - (r.xy - 0.5) * 0.4; float far = length(d), front = age * 0.34, x = (far - front) * 38;
        sum += d / max(far, 1e-3) * (cos(x) * exp(-x * x * 0.12) * (1 - age) * (1 - age) * smoothstep(0.5, 0.4, far));
    }
    return sum * 0.55;
}
struct SeaSkin { float3 normal; float rough, fresh, old, worn, bubbles, open; }; // rough: how much the slopes that can't be seen vary; foam, worn: old foam in the lane of a hull; bubbles below the surface
SeaSkin SeaAt(float2 at)
{
    float4 s = 0, froth = Froth(at), quiet = 1 - saturate(froth.w) * float4(0, 0.15, 0.55, 0.8); float2 sq = 0, caps = Caps(at), away = FrothFar(at); // stirred water is smooth
    [unroll] for (int i = 0; i < 4; i++)
    {
        float3 uv = float3(at / _SeaSizes[i], i); float4 k = _SeaSlope.Sample(sampler_SeaSlope, uv); s += k * quiet[i];
        sq += max(0, _SeaSpread.Sample(sampler_SeaSlope, uv).xy - k.xy * k.xy) * (quiet[i] * quiet[i]);
    }
    float open = 1 - Enclosed(at); [branch] if (open < 1) { s *= open; sq *= open * open; caps *= open; away *= open; s.xy += StillSlope(at, distance(at, _WakeAt.xy)) * (1 - open); } // no wind in there
    if (WakeEdge(at) > 0) { s.xy += WakeSlope(at); if (_Weather.x > 0) { float near = saturate(1.4 - distance(at, _WakeAt.xy) / 25); if (near > 0 && Sheltered(float3(at.x, _SeaMore.x, at.y))) near = 0; else { if (near > 0) s.xy += RainSlope(at) * near; sq += _Weather.x * 0.012 * (1 - near * 0.7); } } }
    SeaSkin o; o.open = open; o.normal = normalize(float3(-s.x / max(0.3, 1 + s.z), 1, -s.y / max(0.3, 1 + s.w))); o.rough = 0.5 * (sq.x + sq.y); o.fresh = caps.x + froth.x; float lane = saturate(froth.w * 1.5); o.old = caps.y + away.y + froth.y * _SeaMore.z * (1 - lane); o.worn = froth.y * lane + away.x * 0.7; o.bubbles = froth.z + caps.x * 0.5 + away.x * 0.4; return o;
}
