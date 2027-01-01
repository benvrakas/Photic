// What Flat.cs draws in place of the game's small pictures, for one of its particles: the game says where, when, how large, which tint and how far gone it is.
Texture2DArray _FlFine, _FlFineMove, _FlSoft, _FlSoftMore, _FlSoftMove; // our own series, made by tools/effect-pictures. fine: water and ink; soft: smoke, lit from six sides
float4 _FlStrong;                           // the sliders: water, smoke and fire, sparks and bits
float4 _FlSet;                              // what it is (1 torn water, 2 smoke and mist, 3 bubbles, 4 threads of ink and blood, 5 fire; 6 and more: FlatBits.hlsl), first frame, frames, times through them in a life
float4 _FlMore;                             // widest movement in the series; how much of the body is seen: clear water 0, sap and blood 1, for smoke how dark it is itself, for bubbles how closely they fill the card; cover; for bubbles their size in metres, for smoke 1 = goes round without an end
float4 _FlTiles;                            // pictures in the game's sheet, across and down: its place in them tells the place on the card

// Between two frames everything moves on along its own way, so nothing jumps.
struct Two { float3 a, b; float t; float2 move; };
Two Between(Texture2DArray moves, float2 uv, float age, bool round)
{
    float at = age * _FlSet.w * _FlSet.z; if (!round) at = min(at, _FlSet.z - 1.001); float n = floor(at); Two o; o.t = at - n; float2 wrap = float2(fmod(n, _FlSet.z), fmod(n + 1, _FlSet.z)) + _FlSet.y;
    o.move = (moves.SampleLevel(linearClampSampler, float3(uv, wrap.x), 0).rg * 2 - 1) * _FlMore.x; o.a = float3(uv - o.move * o.t, wrap.x); o.b = float3(uv + o.move * (1 - o.t), wrap.y); return o;
}
// The size of picture is the same for both frames, so it is reckoned once: SampleGrad would do it for each of them, at a quarter of the speed.
float4 Series(Texture2DArray t, Two w, float2 dx, float2 dy)
{
    [branch] if (_FlBefore <= 0) { float2 size; float n; t.GetDimensions(size.x, size.y, n); float lod = 0.5 * log2(max(max(dot(dx * size, dx * size), dot(dy * size, dy * size)), 1e-8)); return lerp(t.SampleLevel(linearClampSampler, w.a, lod), t.SampleLevel(linearClampSampler, w.b, lod), w.t); }
    return lerp(t.SampleGrad(linearClampSampler, w.a, dx, dy), t.SampleGrad(linearClampSampler, w.b, dx, dy), w.t);
}

// The card's own right and up in the world, however it is turned, stretched or mirrored.
void Sides(V i, float2 uv, float2 dx, float2 dy, out float3 right, out float3 up, out float3 near)
{
    float3 px = ddx(i.at), py = ddy(i.at); float d = dx.x * dy.y - dy.x * dx.y; d = abs(d) < 1e-12 ? 1e-12 : d;
    right = normalize((px * dy.y - py * dx.y) / d + 1e-9); up = normalize((py * dx.x - px * dy.x) / d + 1e-9); near = normalize(_WorldSpaceCameraPos - i.at);
}
// Light on smoke: each of the six sides has been worked out before, with the shade the billows cast on each other.
float3 SixWay(float3 at, float3 p, float3 a, float3 b, float3 right, float3 up, float3 near, float raise)
{
    float far = length(p); bool wet = at.y < _FxSunFade.w; float3 q = p; q.y -= max(0, at.y - (_FxSunFade.w - 0.4)); float4 here = InGrid(q); if (!wet) { here.a = SunInAir(p); here.rgb *= saturate(1 - (at.y - _FxSunFade.w) / 8); }
    #define SIDE(d) (dot(float3(max(dot(d, right), 0), max(-dot(d, right), 0), max(dot(d, up), 0)), float3(max(dot(d, right), 0), max(-dot(d, right), 0), max(dot(d, up), 0)) * a) + dot(float3(max(-dot(d, up), 0), max(dot(d, near), 0), max(-dot(d, near), 0)), float3(max(-dot(d, up), 0), max(dot(d, near), 0), max(-dot(d, near), 0)) * b))
    float all = (dot(a, 1) + dot(b, 1)) / 6; float3 to = -(wet ? _FxSunWet.xyz : _FxSunDir.xyz); float ahead = pow(saturate(dot(-near, to)), 6);
    float3 light = here.rgb * lerp(all, b.y, 0.3) + SunHere(at, far) * here.a * (SIDE(to) + b.z * b.z * ahead * 0.8);
    if (!wet)
    {
        light += _FxSky.rgb * lerp(0.35, 1, here.a) * lerp(all, SIDE(float3(0, 1, 0)), 0.6);
        for (int k = 0; k < 16; k++) { if (_FlBefore <= 0 && _FxFireColor[k].r <= 0) break; float3 d = _FxFire[k].xyz - at; float dd = dot(d, d), r = _FxFire[k].w * _FxFire[k].w; d /= sqrt(max(dd, 1e-4)); light += _FxFireColor[k].rgb * (r / (r + dd)) * SIDE(d); }
    }
    return Taken(light, raise);
}
// Light on white water in the air, as on the foam of the sea (Sea.shader): thick spray throws nearly all of it back, however bright that is.
float3 White(float3 at, float3 p, float3 n)
{
    if (at.y < _FxSunFade.w) return LightOn(at, p, n * 0.9, 0, 1, 1); float3 q = p; q.y -= at.y - (_FxSunFade.w - 0.4); float share = SunInAir(p), up = at.y - _FxSunFade.w, to = dot(p / max(length(p), 1e-3), -_FxSunDir.xyz);
    float3 light = _FxSunColor.rgb * share * (saturate(dot(n, -_FxSunDir.xyz) * 0.6 + 0.3) * 0.75 + 0.35 * pow(saturate(to), 6)) + _FxSky.rgb * lerp(0.35, 1, share) * (0.75 + 0.25 * n.y) + InGrid(q).rgb * saturate(1 - up / 8);
    for (int k = 0; k < 16; k++) { if (_FlBefore <= 0 && _FxFireColor[k].r <= 0) break; float3 d = _FxFire[k].xyz - at; float dd = dot(d, d), r = _FxFire[k].w * _FxFire[k].w; light += _FxFireColor[k].rgb * (r / (r + dd)) * (0.5 + 0.5 * dot(n, d) / sqrt(max(dd, 1e-4))); }
    return light * _FxOn.y;
}
// Colour of glowing gas from red to pale yellow.
float3 Glow(float h) { return float3(1, 0.34, 0.07) * (h * h * 3.2) + float3(1, 0.62, 0.22) * (h * h * h * h * 5.5); }

float Rand2(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }

#include "FlatBits.hlsl"

Out Made(V i, float4 tint)
{
    float2 uv = i.uv * _FlTiles.xy, dx = ddx(uv), dy = ddy(uv), own = i.own.xy; uv = frac(uv); float age = i.own.z; if (own.x > 0.5) { uv.x = 1 - uv.x; dx.x = -dx.x; dy.x = -dy.x; } // half of them mirrored
    float3 p = i.at - _WorldSpaceCameraPos, through = 1, right, up, near; Sides(i, uv, dx, dy, right, up, near); float far = length(p), fade = saturate(tint.a) * saturate((i.screen.z - 0.12) * 4); float size1 = max(i.own.w, 0.05); { float2 e = min(uv, 1 - uv); fade *= smoothstep(0, 0.09, min(e.x, e.y)) * saturate((LinearEyeDepth(tex2Dlod(_CameraDepthTexture, float4(i.screen.xy / i.screen.w, 0, 0)).r) - i.screen.z) / (0.22 * size1)); } float4 c = 0; float2 bend = 0;
    [branch] if (_FlBefore <= 0 && fade < 0.0004) return (Out)0; // nothing of it can be seen
    if (_FlSet.x > 5.5) return Bit(i, tint, uv, dx, dy, fade, p, right, up);
    if (_FlSet.x < 1.5)
    {
        // Water in the air: mirrors the sky and lets through what is behind, bent. Only what is torn very fine is white.
        float4 w = Series(_FlFine, Between(_FlFineMove, uv, _FlMore.y > 0 ? lerp(0.15, 1, age) : age, false), dx, dy); [branch] if ((w.a + w.b) * fade < 0.004) return (Out)0; // most of a card is empty
        w.xy = w.xy * 2 - 1; w.xy *= saturate(w.a * 4); float z = sqrt(saturate(1 - dot(w.xy, w.xy))); float3 n = normalize(right * w.x + up * w.y + near * (z + 0.02)), r = reflect(p / max(far, 1e-3), n);
        bool wet = i.at.y < _FxSunFade.w; float edge = 0.03 + 0.97 * pow(1 - z, 4), to = saturate(dot(r, -_FxSunDir.xyz)); float3 sun = wet ? 0 : _FxSunColor.rgb * SunInAir(p) * (pow(to, 260) * 10 + pow(to, 30) * 0.35);
        float mirror = w.a * saturate(edge + 0.05), body = w.a * _FlMore.y * (0.25 + 1.5 * saturate(1 - z)), fine = w.b * (_FlMore.y > 0 ? 0.65 : 0.75);
        // White water is thick: a heap of it has a side towards the sun and one away from it, and its strands have too.
        float2 q = uv * 2 - 1; float3 heap = normalize(right * q.x + up * q.y + near * sqrt(saturate(1.2 - dot(q, q))) + (right * w.x + up * w.y) * 0.8), light = White(i.at, p, heap) * (_FlMore.y > 0 ? 0.65 : 0.85); // sheets are seen through and white only where they are bent or torn
        float a = 1 - (1 - mirror) * (1 - body) * (1 - fine);
        c.rgb = (light * (0.65 + 0.6 * saturate(r.y)) * mirror + (light * tint.rgb * lerp(0.75, 1, z)) * body + light * tint.rgb * fine + sun * w.a) / max(a, 1e-3); c.a = saturate(a * fade * _FlStrong.x * _FlMore.z); bend = w.xy * w.a * 0.03 * fade;
    }
    else if (_FlSet.x < 2.5)
    {
        Two w = Between(_FlSoftMove, uv, age + _FlMore.w * own.y * 7, _FlMore.w > 0); float4 a = Series(_FlSoft, w, dx, dy), b = Series(_FlSoftMore, w, dx, dy); float thick = abs(_FlMore.z), body = thick > 1 ? 1 - pow(1 - saturate(a.a), thick) : a.a * thick; c.a = body * fade * (_FlMore.z < 0 ? _FlStrong.x : _FlStrong.y); // those that go round begin anywhere
        c.a = saturate(c.a); c.rgb = saturate(tint.rgb) * (1 - _FlMore.y) * SixWay(i.at, p, a.rgb, b.rgb, right, up, near, 1);
    }
    else if (_FlSet.x > 4.5)
    {
        // Burning gas shines by itself, whitest where it is hottest. A ball of it (_FlMore.y: how much soot) has cooled outside to a dark crust, and the fire shows in the folds, where little light from the front gets in.
        Two w = Between(_FlSoftMove, uv, age + _FlMore.w * own.y * 7, _FlMore.w > 0); float cover = Series(_FlSoft, w, dx, dy).a; float4 b = Series(_FlSoftMore, w, dx, dy); float soot = _FlMore.y, heat = saturate(b.a * lerp(1, 1.7 - 1.75 * b.y, saturate(soot * 1.2)));
        float3 glow = tint.rgb * float3(1, lerp(0.30, 0.85, heat), lerp(0.04, 0.55, heat * heat)) * (heat * heat * lerp(1.6, 1, soot) * max(1, _FlMore.z)); float shine = saturate(heat * 0.9);
        c.a = saturate((shine + cover * soot * (1 - shine)) * fade * _FlStrong.y * _FlMore.z); c.rgb = glow + LightOn(i.at, p, 0, 0.5, 1, 1) * 0.05;
        clip(c.a - 0.0015); if (_FxOn.x > 0) c.rgb = BehindWater(c.rgb, i.at, p, through); return Lay(c, 0, i.screen.z);
    }
    else if (_FlSet.x > 3.5)
    {
        // Ink, blood, sap: threads in the water. The picture holds which way each thread is turned and how deep it lies in the others' shade.
        float4 w = Series(_FlFine, Between(_FlFineMove, uv, age, false), dx, dy); float2 turned = w.xy * 2 - 1; float3 n = right * turned.x + up * turned.y, to = -(i.at.y < _FxSunFade.w ? _FxSunWet.xyz : _FxSunDir.xyz);
        c.a = saturate(w.a * fade * _FlStrong.y * _FlMore.z); c.rgb = pow(saturate(tint.rgb), 1 + 0.5 * w.a) * LightOn(i.at, p, 0, 1, 1, 1) * clamp(0.35 + 0.65 * w.b + dot(n, to) * 0.9 + dot(n, float3(0, 1, 0)) * 0.35, 0.15, 1.5) * lerp(1, 0.72, w.a);
    }
    else
    {
        // A swarm of bubbles where the ones in Floating.shader have no light: inside a base.
        float3 light = LightOn(i.at, p, 0, 1, 1, 1); float a = 0; float3 sum = 0; float size = max(i.own.w, 0.05); float2 q = (uv - 0.5) * size; float edge = saturate((0.5 - length(uv - 0.5)) * 4); float drift = Smooth2(uv * 4 + own * 9 - float2(0, age * 0.8), own.x) * 0.65 + Smooth2(uv * 9 + own * 5 - float2(0, age * 1.6), own.y) * 0.35; edge *= smoothstep(0.28, 0.62, drift + _FlMore.y); // in drifts, not an even carpet
        for (int layer = 0; layer < 2; layer++)
        {
            float cell = _FlMore.w * (layer ? 3.2 : 1.6), t = age * 0.12 * (layer ? 1.4 : 1); float2 g = q / cell + own * 57 + layer * 13 - float2(0, t / cell), id = floor(g), f = frac(g) - 0.5; float k = Rand2(id), keep = step(0.2, Rand2(id + 7.3));
            float radius = lerp(0.12, 0.36, k * k); f += (float2(Rand2(id + 3.1), Rand2(id + 5.7)) - 0.5) * (1 - 2 * radius) * 0.9; float d = length(f) / radius, soft = fwidth(q.x) / (cell * radius), skin = smoothstep(0.6, 0.85, d), on = keep * saturate((1 - d) / max(soft, 0.05));
            float shine = pow(saturate(1 - length(f / radius - float2(-0.3, 0.42)) * 2.2), 2) * 2, here = on * saturate(0.22 + 0.7 * skin + shine); sum += light * (0.55 + 1.1 * skin * (0.6 - 0.4 * f.y / radius) + shine * 1.5) * here; a += here;
            bend += f * on * 0.03;
        }
        c = float4(sum / max(a, 1e-3), saturate(a * edge * fade * _FlStrong.x * _FlMore.z)); bend *= edge * fade;
    }
    clip(c.a - 0.0015); if (_FxOn.x > 0) c.rgb = BehindWater(c.rgb, i.at, p, through);
    return Lay(c, bend * through.g, i.screen.z);
}
