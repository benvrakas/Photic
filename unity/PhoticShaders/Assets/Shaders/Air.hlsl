// The fog above water, for everything that shows it (set by AirFog.cs). Needs Heavens.hlsl before it.
// Haze depends on height alone and is worked out exactly here, so nothing shows steps, not even flat above the water. Mist is summed up along the view in every pixel from two maps of the sea around the eye, because it is only a few degrees high:
// a grid coarse enough to be cheap showed neither its banks nor its gaps. Such a grid (Air.compute) only holds where light gets to.
Texture3D<float4> _AirSum, _AirGlow;          // from the eye up to the far side of each slice: share of the direct light that gets there. Light of lamps
Texture2D<float2> _AirBanks; Texture2D<float> _AirWisps; // seen from above, 4 km and 512 m wide: how thick the mist is at the water, 1 on average, and how high; streaks and gaps in the smoke that lies right on the water
float4 _AirBanksAt, _AirWispsAt;              // a corner of each map (x, z), 1 / its size; how high the highest mist reaches; a new number between 0 and 1 for each frame
Texture2D<float4> _AirSky;                    // the whole sky with its clouds, round
float4 _AirOn;                                // 1 = there is some; nearest metre, log(farthest / nearest), slices; 0 slices = no grid in this frame
float4 _AirX, _AirY, _AirZ;                   // the camera it was made for: this frame's
float4 _AirHaze;                              // loss per metre at the water, its height in metres; loss of mist per metre at the water, its usual height
float4 _AirRain, _AirVeil, _AirFlash;         // veil of rain: loss per metre at the water, its height in metres, how uneven it is, how far its curtains have drifted; its light, w = how much clearer it is high up; lightning: way there (x, z), brightness
float4 _AirAll, _AirLook;                     // light of the whole sky, w = how much of the colour comes from the clouds; share of the sun that clouds let through on average, share of the light that has shadows, sharpness of the sun in mist, height of the water
float4 _AirMore;                              // height of the eye above the water; 1 = there are lamps; where the eye is, x and z
float4 _AirBankA, _AirBankB, _AirBankSize;    // cloud around the islands: middle, loss per metre; half width, height; how far its shapes have drifted; 1 = the ground of the islands ends, as below
float4 _AirLand;                              // where land at the islands ends for now: least x and z, greatest x and z

float Hash(int3 p) { uint3 q = uint3(p) * uint3(1597334673u, 3812015801u, 2798796415u); uint n = (q.x ^ q.y ^ q.z) * 1597334673u; n ^= n >> 15; n *= 2246822519u; n ^= n >> 13; return (n & 0xffffff) / 16777215.0; }
float Noise(float3 x)
{
    int3 i = floor(x); float3 f = x - i; f = f * f * f * (f * (f * 6 - 15) + 10); const int2 o = int2(0, 1);
    return lerp(lerp(lerp(Hash(i), Hash(i + o.yxx), f.x), lerp(Hash(i + o.xyx), Hash(i + o.yyx), f.x), f.y), lerp(lerp(Hash(i + o.xxy), Hash(i + o.yxy), f.x), lerp(Hash(i + o.xyy), Hash(i + o.yyy), f.x), f.y), f.z);
}
float Hump(float x) { return abs(x) < 1e-3 ? 1 - x * 0.5 : (1 - exp(-x)) / x; }
// Metres of air as thick as at the water that lie between the eye and a point: up metres higher, len metres away. The layer thins out with height.
float Layer(float up, float len, float eye, float tall) { return exp(-eye / tall) * len * Hump(max(up, -eye) / tall); }
float LayerOut(float up, float eye, float tall, float least) { return exp(-eye / tall) * tall / max(up, least); } // the same without an end

// Light that mist sends to the eye. lit: share of the sun that gets there; open: without shadows of single things.
float3 MistLight(float3 d, float lit, float open)
{
    float3 sun = LightLeft(0.05, _SkySun.y) * _SkySunPower.rgb, moon = LightLeft(0.05, _SkyMoon.y) * _SkyMoonPower.rgb;
    float cs = dot(d, _SkySun.xyz), cm = dot(d, _SkyMoon.xyz); const float even = 1 / (4 * SKYPI);
    return (sun * lerp(even, Hg(0.65, cs), _AirLook.z) + moon * lerp(even, Hg(0.65, cm), _AirLook.z)) * lit
        + (sun * max(_SkySun.y, 0.03) + moon * max(_SkyMoon.y, 0)) * (0.07 * open) + _AirAll.rgb * 0.85; // light that has wandered through the mist, and the sky's
}
float3 RoundSky(float3 d, float least, float blur) { d = normalize(float3(d.x, max(d.y, least), d.z)); return _AirSky.SampleLevel(sky_linear_clamp_sampler, d.xz / (1 + d.y) * 0.454546 + 0.5, blur).rgb; }

// Rain between the eye and what is seen in direction d, len metres away: many drops together take the sight. Sky and clouds lie behind it as well, and its light is the same everywhere, so sea, sky and all between them end in one tone.
float RainTook(float dy, float len, float eye, bool open)
{ // the veil up to _AirRain.y, and a low layer of splashes and spray on the water, three times as thick again
    const float low = 12, more = 3; float tall = _AirRain.y;
    // High up everything shows through more, storm clouds and hulls alike; with only the sky clearer, the Aurora was a pale cut-out before it. At the horizon nothing changes.
    return _AirRain.x / (1 + 2.5 * _AirVeil.w * smoothstep(0.03, 0.22, dy)) * (open ? LayerOut(dy, eye, tall, 0.012) + more * LayerOut(dy, eye, low, 0.012) : Layer(dy * len, len, eye, tall) + more * Layer(dy * len, len, eye, low));
}
float3 RainLight(float3 d)
{ // lightning lights the veil from its own side, most around the bolt: a wide halo without a shape of its own, as the bolt runs in a zigzag and a column stood beside it
    if (_AirFlash.z <= 0) return _AirVeil.rgb; float f = dot(d.xz, _AirFlash.xy), glow = 0.02 + 0.22 * pow(saturate((f + 0.1 * d.y) / 1.005), 6);
    if (_AirFlash.w > 0 && f > 0.3) { float y = d.y / f; float x = (d.z * _AirFlash.x - d.x * _AirFlash.y) / f / 0.11; glow += 0.3 * exp(-x * x) * (1 - smoothstep(0.3 * _AirFlash.w, 1.5 * _AirFlash.w, y)) * exp(min(y, 0) * 12); }
    return _AirVeil.rgb + float3(0.62, 0.72, 1) * (glow * _AirFlash.z);
}
float3 RainBefore(float3 c, float3 d, float len, bool open)
{
    if (_AirRain.x <= 0) return c; float took = RainTook(d.y, len, _AirMore.x, open);
    if (_AirRain.z > 0)
    { // slow curtains some hundred metres away: only thicker and thinner, never brighter, or they stood as bands where nothing gets through anyway
        float far = min(open ? 900 : len, 900); float2 q = _AirMore.zw + d.xz * far + _AirRain.w * float2(0.77, 0.64);
        took *= 1 + _AirRain.z * smoothstep(120, 600, far) * (0.6 * sin(dot(q, float2(0.0061, 0.0038))) + 0.4 * sin(dot(q, float2(-0.0047, 0.0102)) + 2));
    }
    return lerp(RainLight(d), c, exp(-took));
}
float Erf(float x) { float a = abs(x), t = 1 / (1 + 0.47047 * a), e = 1 - t * (0.3480242 + t * (-0.0958798 + t * 0.7478556)) * exp(-a * a); return x < 0 ? -e : e; }
// TRIAL(T-125): what the cloud around an island takes on the way from a place, seen from the eye, to another one p farther: a low, soft hill of Gauss, summed exactly. mid: share of the way where it is thickest.
float BankWay(float4 bank, float3 start, float3 p, out float mid)
{
    mid = 0; if (bank.w <= 0) return 0; float3 s = _AirBankSize.xyx, q = float3(_AirMore.z - bank.x, _AirMore.x, _AirMore.w - bank.z) + start, e = p / s; q /= s; float len = max(length(e), 1e-4), far = length(p), b = dot(q, e) / len;
    mid = clamp(-b, 0, len) / len; return max(0, bank.w * far * exp(-max(dot(q, q) - b * b, 0)) * 0.886227 / len * (Erf(b + len) - Erf(b)));
}
// The same from the eye, torn into billows, or it would be a smooth dome. y: how much of a billow there is, for its light; z: metres to its middle.
float3 AirBank(float3 p)
{
    float ma, mb, a = BankWay(_AirBankA, 0, p, ma), b = BankWay(_AirBankB, 0, p, mb), all = a + b; if (all < 0.01) return float3(all, 0.5, 0);
    float3 m = p * (a > b ? ma : mb), w = m + float3(_AirMore.z, _AirMore.x, _AirMore.w); w.xz += _AirBankSize.z * float2(0.765, 0.644);
    float n = 0.55 * Noise(w / float3(190, 80, 190)) + 0.3 * Noise(w / float3(75, 38, 75) + 7) + 0.15 * Noise(w / float3(30, 17, 30) + 19); n = smoothstep(0.25, 0.75, n);
    return float3(all * lerp(0.35, 1.5, n), n, length(m));
}
// Its light. The deeper in, the more even; far away it takes on the haze.
float3 BankLight(float3 d, float lit, float3 bank)
{
    float3 c = MistLight(d, lit, _AirLook.x) * lerp(0.82, 1.06, lerp(bank.y, 0.6, saturate(bank.x / 8))); return lerp(SkyHaze(d), c, exp(-_AirHaze.x * bank.z));
}
// Share of a thing at p that has melted into what lies behind it, because the ground ends soon after. Only land at the islands; the sea goes on.
float LandEnds(float3 p)
{
    if (_AirBankSize.w <= 0) return 0; float2 at = p.xz + _AirMore.zw; float mid = min(length(at - _AirBankA.xz), length(at - _AirBankB.xz)); float4 in_ = saturate(float4(at - _AirLand.xy, _AirLand.zw - at) / 60); in_ *= in_ * (3 - 2 * in_); return (1 - in_.x * in_.y * in_.z * in_.w) * (1 - smoothstep(400, 460, mid)) * smoothstep(0.2, 2, p.y + _AirMore.x);
}
// Smoke on the water: this many times as thick as the banks above it, but only a few metres high. Without it the sea in front of a hull stays clear up to a hard line, because one looks down on it through so little of a tall layer.
static const float kSmokeHigh = 3; float Smoke(float bank) { return 0.09 + bank * 1.5; }
#ifndef AIR_GRID
// Mist between the eye and a point far away in direction d. x = share of the light that gets through it, y = light of the mist itself, as a share of MistLight: darker inside than at its tops, or thick mist would show no shapes.
float2 MistOnWay(float3 d, float far)
{
    float eye = _AirMore.x, top = _AirBanksAt.w, begin = eye > top ? (d.y < -1e-4 ? (eye - top) / -d.y : 1e9) : 0, end = min(min(far, 2000), d.y > 1e-4 ? max(top - eye, 0) / d.y : 1e9); if (d.y < -1e-4 && begin > 0) end = min(far, begin + 2000); if (end <= begin) return float2(1, 0);
    // Every pixel looks at other places in each stretch, and at others again in the next frame.
    float deep = max(dot(d, _AirZ.xyz), 1e-3); float2 at = (float2(dot(d, _AirX.xyz), dot(d, _AirY.xyz)) / deep + float2(_AirX.w, _AirY.w)) * _ScreenParams.xy; float jitter = frac(52.9829189 * frac(dot(floor(at), float2(0.06711056, 0.00583715))) + _AirWispsAt.w);
    const int steps = 14; float left = 1, light = 0, a = begin, ha = max(eye + d.y * a, 0); // fewer steps on short ways showed a grid of dots
    [loop] for (int k = 1; k <= steps; k++)
    {
        float b = begin + (end - begin) * (k * k / float(steps * steps)), s = lerp(a, b, jitter), h = max(eye + d.y * s, 0); float2 p = _AirMore.zw + d.xz * s + h * float2(0.8, 0.6), m = _AirBanks.SampleLevel(sky_linear_clamp_sampler, (p - _AirBanksAt.xy) * _AirBanksAt.z, max(0, log2((b - a) / 32))); // the wind bends it over
        // How thick it is between the two heights where the stretch begins and ends, exactly. At one height by chance, a view that rises through the layer in a few steps showed a grid of dots.
        float hb = max(eye + d.y * b, 0), tall = max(m.y, 0.5), ua = ha / tall, ub = hb / tall, off = ub - ua, body = abs(off) > 0.05 ? 0.886227 * (Erf(ub) - Erf(ua)) / off : exp(-ua * ub);
        float u = min(ua, ub) + 0.5 * min(abs(off), 0.9), low = Smoke(m.x) * (abs(hb - ha) > 0.05 ? kSmokeHigh * (exp(-ha / kSmokeHigh) - exp(-hb / kSmokeHigh)) / (hb - ha) : exp(-ha / kSmokeHigh)); ha = hb; if (s < 230) low *= max(0, 1 + _AirWisps.SampleLevel(sky_linear_clamp_sampler, (p - _AirWispsAt.xy) * _AirWispsAt.z, max(0, log2((b - a) / 4))) * (1 - smoothstep(100, 230, s)));
        float took = left * (1 - exp(-_AirHaze.z * (m.x * body + low) * (b - a))); light += took * lerp(0.6, 1.12, saturate(u * 0.9 + 0.1)); left -= took; a = b;
    }
    if (far > end && end >= 1999 && begin <= 0) { float took = left * (1 - exp(-0.4 * _AirHaze.z * Layer(d.y * (far - end), min(far - end, 1e5), max(eye + d.y * end, 0), _AirHaze.w))); light += took * 0.8; left -= took; }
    return float2(left, light);
}
// Share of the sun that gets to the air in front of p; extra: light of lamps in it.
float LitBefore(float3 p, out float3 extra)
{
    extra = 0; if (_AirOn.w <= 0) return _AirLook.x;
    float deep = max(dot(p, _AirZ.xyz), 1e-3), n = _AirOn.w, k = log(max(deep, _AirOn.y) / _AirOn.y) / _AirOn.z; float3 at = float3(float2(dot(p, _AirX.xyz), dot(p, _AirY.xyz)) / deep + float2(_AirX.w, _AirY.w), min(k, 1) - 0.5 / n);
    if (_AirMore.y > 0) extra = _AirGlow.SampleLevel(sky_linear_clamp_sampler, at, 0).rgb * saturate(k * n); return _AirSum.SampleLevel(sky_linear_clamp_sampler, at, 0).r;
}
// The mist alone, with the light of lamps: light it adds, and the share of what lies behind that gets through.
float4 MistBefore(float3 p, bool open)
{
    float len = max(length(p), 1e-3); float3 d = p / len, extra; float lit = LitBefore(open ? d * 20000 : p, extra); float2 mist = MistOnWay(d, open ? 1e6 : len); return float4(MistLight(d, lit, _AirLook.x) * mist.y + extra, mist.x);
}
// The haze alone, without mist, and the cloud around the islands. c: what is seen at p, measured from the eye; open: nothing is there but the sky.
float3 HazeBefore(float3 c, float3 p, bool open)
{
    float len = max(length(p), 1e-3), eye = _AirMore.x; float3 d = p / len, extra; if (open) p = d * 20000;
    float ends = open ? 0 : LandEnds(p); if (ends > 0) c = lerp(c, RoundSky(d, 0, 0), ends); // the sky there has its haze already
    float haze = (1 - ends) * _AirHaze.x * (open ? LayerOut(d.y, eye, _AirHaze.y, 0.012) : Layer(p.y, len, eye, _AirHaze.y)), lit = LitBefore(p, extra);
    // Haze takes the colour of the sky behind it, so the distance melts into it. Where the sun does not reach, it lacks the sun's part.
    // The sky is painted with all its haze already. A second one only took the clouds out of it, so there it just gets darker or lighter where shadows or beams cross it.
    if (haze > 1e-5)
    {
        float3 hue = SkyHaze(d); if (_AirAll.w > 0) hue = lerp(hue, RoundSky(d, 0.04, 4), _AirAll.w);
        float part = _AirLook.y * lerp(0.55, 0.9, pow(saturate(dot(d, _SkySun.y > -0.12 ? _SkySun.xyz : _SkyMoon.xyz)), 4)), more = part * (clamp(lit / max(_AirLook.x, 0.15), 0, 2) - 1);
        if (open) c = max(0, c + hue * ((1 - exp(-haze)) * more));
        else c = lerp(hue * max(0, 1 + more), c, exp(-haze));
    }
    [branch] if (_AirBankA.w + _AirBankB.w > 0)
    {
        float3 bank = AirBank(p); if (ends > 0) bank = lerp(bank, AirBank(d * 20000), ends); if (bank.x > 1e-3) c = lerp(BankLight(d, lit, bank), c, exp(-bank.x));
    }
    c = RainBefore(c, d, len, open); return _AirHaze.z > 0 ? c : c + extra;
}
// Both, for things that are drawn after the mist (Mist.shader) and bring their own.
float3 InAir(float3 c, float3 p, bool open) { c = HazeBefore(c, p, open); [branch] if (_AirHaze.z > 0) { float4 mist = MistBefore(p, open); c = c * mist.a + mist.rgb; } return c; }
// What the sea mirrors, with the mist in front of it. from: the place on the sea, seen from the eye; r: the mirrored way; len: how far it goes; share: how much of the light is this. By formula, with the mist around that place.
float3 AirMirror(float3 c, float3 from, float3 r, float len, float share)
{
    if (_AirOn.x <= 0 || len <= 0 || share <= 0) return c; r.y = max(r.y, 0.004);
    if (_AirRain.x > 0) { float gets = exp(-RainTook(r.y, len, 0, len > 1e5)); c = c * gets + RainLight(r) * ((1 - gets) * share); }
    if (_AirBankA.w + _AirBankB.w > 0) { float ma, mb, bank = BankWay(_AirBankA, from, r * min(len, 20000), ma) + BankWay(_AirBankB, from, r * min(len, 20000), mb); if (bank > 1e-3) c = lerp(BankLight(r, _AirLook.x, float3(bank, 0.5, length(from))) * share, c, exp(-bank)); }
    if (_AirHaze.z <= 0) return c;
    float2 m = _AirBanks.SampleLevel(sky_linear_clamp_sampler, (_AirMore.zw + from.xz + r.xz * min(len * 0.5, 150) - _AirBanksAt.xy) * _AirBanksAt.z, 1); float left = exp(-_AirHaze.z * (m.x * min(min(len, 2000), m.y * 0.886 / r.y) + Smoke(m.x) * min(min(len, 2000), kSmokeHigh / r.y)));
    return c * left + MistLight(r, _AirLook.x, _AirLook.x) * ((1 - left) * 0.85 * share);
}
#endif
