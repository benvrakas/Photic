// How wet a place is, for Wet.shader (hulls, walls, ground) and WetGlass.shader (panes). Filled in by Wet.cs, Lend.
Texture2D _WetDrops; SamplerState linearRepeatSampler, trilinearRepeatSampler; Texture2D<float2> _WetReach;
float4 _WetEye, _WetCorner; // eye w: 1 / height of the picture, corner w: how high waves usually reach
float4 _WetSea;      // height of the still sea, 1 / metres of the map (0 = none), strength, 1 = there is a sea
float4 _WetRain;     // how soaked hulls and walls are, how hard it rains now, 1 / metres of the map of roofs, seconds
float4 _WetGround;   // the same for sand and rock, which dry slower; how full puddles are; 1 / points of the map of roofs; 1 = it shines, 0 = it only gets darker
float4x4 _WetInto[5]; float4 _WetLow[5], _WetHigh[5]; // into a vehicle's own space, and its box. The fifth is the one the eye is in, whose inside stays dry
StructuredBuffer<float> _WetAges;
static float3 OfPane = float3(0, 0, 1); // WetGlass.shader: x: 1 = a window of a base, 2 = of a vehicle, 0 = no pane; y: how soaked it is from rain; z: how much faster than a hull it dries, by its size (Drop.cs)
#include "Roof.hlsl"
#include "Wet.hlsl"
float Age(int who, float3 share)
{
    float3 g = saturate(share) * float3(1, 7, 3); int3 a = min((int3)g, int3(0, 6, 2)); float3 f = g - a; float sum = 0;
    [unroll] for (int i = 0; i < 8; i++) { int3 o = int3(i & 1, i >> 1 & 1, i >> 2), c = a + o; float3 w = lerp(1 - f, f, o); sum += _WetAges[who * 64 + c.x + c.y * 2 + c.z * 16] * w.x * w.y * w.z; }
    return sum;
}
// at, n: place and normal in the world; who: number of the vehicle, below 0 = none; l: the place in its own space, or in the world; porous: 1 = sand and rock; pixel: metres per pixel. false: dry.
bool Amount(float3 at, float3 n, int who, float3 l, float porous, float pixel, out Water w)
{
    w = (Water)0; float high = at.y - _WetSea.x, fine = saturate(1.6 - pixel * 14), t = _WetRain.w;
    // How high the sea stands here, and how high it reached lately. Beyond the map as high as waves usually do.
    float2 sea = float2(_WetCorner.w, 0), off = abs(at.xz - _WetEye.xz) * _WetSea.y; float out_ = _WetSea.y > 0 ? smoothstep(0.40, 0.47, max(off.x, off.y)) : 1; if (out_ < 1) sea = lerp(_WetReach.SampleLevel(linearRepeatSampler, at.xz * _WetSea.y, 0), sea, out_);
    float above = _WetSea.w > 0 ? smoothstep(-0.03, 0.01, high - sea.y) : 1; if (above <= 0) return false; w.above = above; // below the surface nothing is wet: there is water
    float top = (who >= 0 ? sea.y : sea.x) + 0.22 - high; // the noise takes at most 0.15
    [branch] if (_WetSea.w > 0 && top > -0.18)
    {
        float line_ = top + (Lump(l * 2.7) - 0.5) * 0.22 + (Lump(l * 11) - 0.5) * 0.08 * fine; w.beads = w.soaked = smoothstep(-0.02, 0.05, line_); w.film = w.band = smoothstep(0, 0.06, line_); w.streams = smoothstep(0, 0.12 + 0.4 * max(0, sea.x - sea.y), line_); // the film has an edge, or white paint hardly shows it; streams get fewer towards the top
        w.streams *= 1 - porous;
    }
    [branch] if (who >= 0)
    {
        // Water runs off from the top down, faster in some places than in others; a thin film stays and dries in patches.
        float3 share = (l - _WetLow[who].xyz) / max(_WetHigh[who].xyz - _WetLow[who].xyz, 0.01); float age = Age(who, share) * OfPane.z, down = 1 - saturate(share.y);
        [branch] if (age < 31)
        {
            float lanes = Lump(l * float3(5, 0, 5)), front = (2 + 9 * down) * (0.6 + 0.8 * lanes), dries = lerp(15, 30, saturate(0.7 * Lump(l * 2.1) + 0.2 * Lump(l * 7) + 0.25 * down - 0.05));
            float run = 1 - smoothstep(front, front + 4, age), left = 1 - smoothstep(dries - 9, dries, age); w.soaked = max(w.soaked, max(run, left)); w.film = max(w.film, max(run, 0.6 * left)); w.streams = max(w.streams, run); w.beads = max(w.beads, left); w.band = max(w.band, run * smoothstep(0.3, 0.75, lanes) * 0.8);
        }
    }
    float rained = OfPane.x > 0 ? OfPane.y : lerp(_WetRain.x, _WetGround.x, porous); [branch] if (rained > 0.004)
    {
        float open = 1; float2 away = abs(at.xz - _WetEye.xz) * _WetRain.z; float past = smoothstep(0.40, 0.47, max(away.x, away.y)); // a map of the highest thing at every place, asked a little in front of a wall, or its own top would be its roof
        if (_WetRain.z > 0 && OfPane.x < 1.5) open = max(past, smoothstep(-0.6, -0.2, at.y - _Roofs.SampleLevel(linearRepeatSampler, (at.xz + n.xz * 0.8) * _WetRain.z, 0)));
        float d = 0.55 * Lump(l * 1.7 + 7), fell = smoothstep(d, d + 0.45, rained) * open * saturate(0.8 + 0.9 * n.y), now = saturate(_WetRain.y * 1.4);
        // Rain comes down a wall in broad sheets with dry-looking lanes between them; that is what one sees of it from afar.
        float sheet = 0; if (now > 0 && porous < 0.99) sheet = smoothstep(0.40, 0.66, 0.75 * Lump(float3(l.x * 2.3, l.y * 0.3 + t * 0.22, l.z * 2.3)) + 0.25 * Lump(float3(l.x * 7, l.y * 0.7 + t * 0.5, l.z * 7)));
        w.soaked = max(w.soaked, fell); w.film = max(w.film, fell * lerp(0.3 + 0.7 * sheet * now, 0.5 + 0.5 * now, porous)); w.beads = max(w.beads, fell); w.streams = max(w.streams, fell * (0.15 + 0.6 * now) * lerp(1, now * 0.8 * _WetGround.w, porous)); w.band = max(w.band, fell * sheet * (1 - porous));
        // Puddles: where the ground lies lower than what is around it, by the same map, and only on the ground itself.
        [branch] if (porous > 0.5 && who < 0 && _WetGround.y * _WetGround.w > 0.01 && past < 1 && _WetRain.z > 0)
        {
            float2 q = at.xz * _WetRain.z; float2 s = float2(3 * _WetGround.z, 0); float here = _Roofs.SampleLevel(linearRepeatSampler, q, 0), e = _Roofs.SampleLevel(linearRepeatSampler, q + s.xy, 0), f = _Roofs.SampleLevel(linearRepeatSampler, q - s.xy, 0), g = _Roofs.SampleLevel(linearRepeatSampler, q + s.yx, 0), h = _Roofs.SampleLevel(linearRepeatSampler, q - s.yx, 0);
            float metres = 6 * _WetGround.z / _WetRain.z, slope = length(float2(e - f, g - h)) / metres; if (slope < 0.3 && abs(at.y - here) < 0.3)
            {
                float hollow = clamp((e + f + g + h) / 4 - here, -0.3, 0.3), level = hollow * 2.2 + (Lump(at * float3(0.6, 0, 0.6)) - 0.5) * 0.9 + (Lump(at * float3(2.6, 0, 2.6)) - 0.5) * 0.25 - (1 - n.y) * 0.8, need = lerp(0.8, 0.02, _WetGround.y);
                w.puddle = smoothstep(need, need + 0.10, level) * (1 - smoothstep(0.12, 0.3, slope)) * saturate(fell * 3) * (1 - past) * smoothstep(0.5, 1, porous); w.rings = _WetRain.y;
            }
        }
    }
    w.soaked *= above; w.film *= above; w.streams *= above; w.beads *= above; w.band *= above; w.puddle *= above; return w.soaked >= 0.004;
}
