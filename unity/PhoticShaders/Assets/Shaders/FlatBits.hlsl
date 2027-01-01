// The smallest things of Flat.cs, drawn by formula and so sharp at any size: glints, sparks, flakes, grains, shards and torn leaves.
float Smooth1(float x, float seed, float round) { float i = floor(x), f = x - i; f = f * f * (3 - 2 * f); return lerp(Rand2(float2(fmod(i, round), seed)), Rand2(float2(fmod(i + 1, round), seed)), f); } // noise that closes after "round" steps
float Smooth2(float2 p, float seed) { float2 i = floor(p), f = p - i; f = f * f * (3 - 2 * f); i += seed * 91; return lerp(lerp(Rand2(i), Rand2(i + float2(1, 0)), f.x), lerp(Rand2(i + float2(0, 1)), Rand2(i + 1), f.x), f.y); }
float2 Turn(float2 p, float a) { float s, c; sincos(a, s, c); return float2(p.x * c - p.y * s, p.x * s + p.y * c); }

// Things that shine: how bright this place is, 0 to 1, a little more in the core. q from -1 to 1 across the card, pixel: size of a pixel in it.
float Shine(float2 q, float2 own, float age, float pixel)
{
    float seed = own.x * 7 + own.y, r = length(q);
    if (_FlSet.x < 6.5)
    {
        // Glint: a small hot core, its glare, and rays of uneven length.
        float turn = atan2(q.y, q.x) / 6.2831853 + 0.5, ray = pow(Smooth1(turn * 23, seed, 23), 3) * 0.7 + pow(Smooth1(turn * 51, seed + 3, 51), 4) * 0.5;
        return (exp(-r * r * 26) * 1.2 + exp(-r * 5.5) * 0.45 + ray * exp(-r * 4.2) * 0.8) * smoothstep(1, 0.55, r);
    }
    if (_FlSet.x < 7.5)
    {
        // A single spark: a glowing thread, thickest at a third of its way, that flickers along its length.
        float along = q.x * 0.5 + 0.5, wide = 0.075 * pow(saturate(along * 1.02), 0.35) * saturate(1 - along) + 1e-3, y = q.y + (Smooth1(along * 4, seed, 64) - 0.5) * 0.035, thick = max(wide, pixel * 0.8);
        return (exp(-y * y / (thick * thick)) * 1.3 + exp(-abs(y) * 9) * 0.16) * (wide / thick) * smoothstep(0, 0.12, along) * smoothstep(1, 0.7, along) * lerp(0.6, 1.1, Smooth1(along * 9, seed + 1, 64));
    }
    // A sheaf of sparks thrown off to one side, each on its own way; near ones overtake.
    float sum = 0, gone = _FlMore.x > 0 ? 1 : 1 - exp(-3.5 * age); float2 from = float2(0.92, 0);
    for (int k = 0; k < 48; k++)
    {
        float a = Rand2(float2(k * 12.7, seed + k * 0.37)), b = Rand2(float2(k * 7.3 + 5, seed + k * 0.71)), c = Rand2(float2(k * 9.1 + 11, seed + k * 0.53)); float s, co; sincos((a - 0.5) * 1.5 * (1 - 0.4 * b), s, co); float2 way = float2(-co, s), to = q - from; float reach = (0.12 + 1.6 * b) * gone, l = 0.012 + 0.05 * c * c, x = dot(to, way) - reach, y = dot(to, float2(-way.y, way.x));
        float thick = 0.004 + 0.006 * c, wide = max(thick, pixel * 0.7), d = max(abs(x) - l, 0); sum += exp(-(y * y + d * d) / (wide * wide)) * (thick / wide) * saturate((1.15 - age * lerp(0.7, 1.6, a)) * 3);
    }
    return min(sum * 1.4, 1.5) * smoothstep(1, 0.93, max(abs(q.x), abs(q.y)));
}
// Things that are lit: cover, a slope for the light, and how much the inside is darker or brighter than the rest.
float4 Solid(float2 q, float2 own, float age, float pixel)
{
    float seed = own.x * 7 + own.y;
    if (_FlSet.x < 9.5)
    {
        // Flake: a thin scrap with torn edges and holes, tumbling, so that it turns its edge to us now and then.
        float spin = own.y * 6.28 + age * (3 + 5 * own.x), narrow = 0.28 + 0.72 * abs(cos(spin)); q = Turn(q, own.x * 6.28); q.y /= narrow; q.y *= 1.5; float r = length(q), a = atan2(q.y, q.x) / 6.2831853 + 0.5;
        float rim = 0.50 + 0.30 * Smooth1(a * 5, seed, 5) + 0.16 * Smooth1(a * 13, seed + 2, 13) - 0.10 * Smooth1(a * 37, seed + 4, 37), rough = Smooth2(q * 4, seed), hole = smoothstep(0.80, 0.86, Smooth2(q * 2.6 + 7, seed)), cover = saturate((rim - r) / max(pixel * 1.5, 0.02)) * (1 - hole);
        float2 g = float2(Smooth2(q * 4 + float2(0.25, 0), seed) - rough, Smooth2(q * 4 + float2(0, 0.25), seed) - rough) * 2; return float4(cover, g + float2(0, sin(spin) * 0.7), 0.7 + 0.6 * rough);
    }
    if (_FlSet.x < 10.5)
    {
        // Grains: _FlMore.x of them side by side, in drifts; _FlMore.w: how crowded.
        float cover = 0; float r = length(q), drift = Smooth2(q * 2.2, seed) * 0.6 + Smooth2(q * 5.3, seed + 5) * 0.4, here = smoothstep(1, 0.45, r + (drift - 0.5) * 0.7) * smoothstep(0.25, 0.65, drift); q /= 1 + 0.35 * age;
        for (int layer = 0; layer < 2; layer++)
        {
            float many = _FlMore.x * (layer ? 0.5 : 0.8); float2 g = q * many + own * 31 + layer * 17, id = floor(g), f = g - id - 0.5; float k = Rand2(id), keep = step(k, here * _FlMore.w), size = lerp(0.06, 0.2, pow(Rand2(id + 5.1), 3)), soft = pixel * many, wide = max(size, soft * 0.8);
            f += (float2(Rand2(id + 1.7), Rand2(id + 9.2)) - 0.5) * (1 - 2 * size) * 0.9; f *= float2(1, 1 + 0.8 * Rand2(id + 2.2)); cover += keep * saturate((wide - length(f)) / max(soft, wide * 0.4)) * (size / wide) * (size / wide);
        }
        cover = 1 - (1 - saturate(cover)) * (1 - here * (_FlMore.x > 60 ? 0.7 : 0.15) * lerp(1, 0.4, age)); // the dust between them, too fine to be seen as grains
        return float4(cover, 0, 0, 1);
    }
    if (_FlSet.x < 11.5)
    {
        // Shard of glass: straight broken edges, bright where they catch the light, nearly clear between them.
        float spin = own.y * 6.28 + age * (2 + 4 * own.x); q = Turn(q, own.x * 6.28); q.y /= 0.3 + 0.7 * abs(cos(spin)); float d = -9; float2 lean = 0;
        for (int k = 0; k < 5; k++) { float s, c; sincos((k + 0.7 * Rand2(float2(k, seed))) * 1.2566, s, c); float e = dot(q, float2(c, s)) - lerp(0.25, 0.75, Rand2(float2(k + 9, seed))); if (e > d) { d = e; lean = float2(c, s); } }
        float inside = saturate(-d / max(pixel * 1.5, 0.01)), edge = smoothstep(-0.10, -0.02, d); return float4(inside * lerp(0.22, 0.95, edge), lean * edge + float2(0, sin(spin)), 0.8 + 1.2 * edge);
    }
    // Torn plant: a leaf with its rib, frayed at one end.
    float bent = own.y * 0.8 - 0.4; q = Turn(q, own.x * 6.28); q.y += bent * (q.x * q.x - 0.4); float along = q.x * 0.55 + 0.5, wide = 0.34 * sqrt(saturate(along)) * saturate(1.05 - along) * 1.8 * lerp(0.45, 1, own.y), fray = Smooth1(along * 26 + 3, seed, 999) * 0.35 * saturate(along * 1.4) + 0.75;
    float side = abs(q.y) / max(wide * fray, 1e-3), on = saturate((1 - side) * wide / max(pixel * 1.5, 0.01)) * step(0, along) * step(along, 1), rib = exp(-q.y * q.y / 0.0012), vein = Smooth1((along + side * 0.12) * 18, seed + 1, 999); return float4(on, 0, sign(q.y) * 0.5, 0.65 + 0.35 * vein + 0.4 * rib);
}
Out Bit(V i, float4 tint, float2 uv, float2 dx, float2 dy, float fade, float3 p, float3 right, float3 up)
{
    float2 q = uv * 2 - 1, own = i.own.xy; float age = i.own.z, pixel = max(length(dx), length(dy)) * 2; float4 c; float3 through = 1;
    if (_FlSet.x < 8.5)
    {
        // The game's own strength: brighter ones cover more. The core of anything hot is paler than its rim.
        float s = Shine(q, own, age, pixel), high = max(tint.r, max(tint.g, tint.b)); c.rgb = lerp(tint.rgb, high, 0.55 * saturate(s * s)) * s * _FlStrong.z; c.a = saturate(fade * s * saturate((tint.r + tint.g + tint.b) / 3)) * _FlMore.z;
    }
    else
    {
        float4 s = Solid(q, own, age, pixel); float3 n = right * s.y + up * s.z, to = -(i.at.y < _FxSunFade.w ? _FxSunWet.xyz : _FxSunDir.xyz);
        c = float4(pow(saturate(tint.rgb), 1 + _FlMore.y) * (1 - _FlMore.y) * LightOn(i.at, p, 0, 1, 1, 1) * s.w * clamp(1 + dot(n, to) * 0.8 + dot(n, float3(0, 1, 0)) * 0.3, 0.25, 2), saturate(s.x * fade * _FlStrong.z * _FlMore.z));
    }
    clip(c.a - 0.0015); if (_FxOn.x > 0) c.rgb = BehindWater(c.rgb, i.at, p, through); return Lay(c, 0, i.screen.z);
}
