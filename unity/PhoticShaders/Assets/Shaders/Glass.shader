// Traced reflections on glass and on the water in pools and flooded rooms (Glass.cs), and the bend of light where a pane has air on one side and water on the other. The game still draws the pane itself.
Shader "Hidden/Photic/Glass"
{
    CGINCLUDE
    #pragma target 5.0
    #include "UnityCG.cginc"
    #include "WaterGrid.hlsl"
    #include "EyeSpots.hlsl"
    #include "Beams.hlsl"
    #include "Sea.hlsl"
    struct V { float4 at : SV_Position; float3 world : TEXCOORD0; float3 normal : TEXCOORD1; float4 screen : TEXCOORD2; float3 body : TEXCOORD3; }; // body: metres along the pane's own axes, so that what is on the glass stays on it
    float3 Scale() { float3x3 m = (float3x3)unity_ObjectToWorld; return max(float3(length(m._m00_m10_m20), length(m._m01_m11_m21), length(m._m02_m12_m22)), 1e-5); }
    V Vert(appdata_base v)
    {
        V o; o.world = mul(unity_ObjectToWorld, float4(v.vertex.xyz, 1)).xyz; o.normal = UnityObjectToWorldNormal(v.normal);
        o.at = mul(UNITY_MATRIX_VP, float4(o.world, 1)); o.screen = ComputeScreenPos(o.at); o.screen.z = o.at.w; o.body = v.vertex.xyz * Scale(); return o;
    }
    // ---- Used glass (Glass.cs, Settings "Surface"): a pane is never quite flat, and there is always something on it. ----
    float4 _GlassSeed;  // xyz: every pane has another part of the pattern; w above 0: a real pane, and how fine the pattern on it is; 0: nothing of this
    float4 _GlassWorn;  // roughness, smudges, scratches, water marks
    float2 _GlassWave;  // waviness, dust
    // How much the glass leans away from its shape there. Many slopes of different lengths in all directions, none a multiple of another, so nothing repeats. What is too fine to be drawn is left out, or it would flicker.
    float3 Wavy(float3 n, V i, float far)
    {
        if (_GlassWave.x <= 0 || _GlassSeed.w <= 0) return n;
        static const float4 way[10] = { float4(0.81, 0.35, -0.47, 4.9), float4(-0.32, 0.88, 0.35, 7.1), float4(0.45, -0.28, 0.85, 9.7), float4(-0.71, -0.62, 0.33, 14.3), float4(0.22, 0.61, -0.76, 19.9), float4(0.66, -0.74, -0.13, 27.7), float4(-0.52, 0.19, 0.83, 38.3), float4(0.93, 0.31, 0.2, 53.9), float4(-0.14, -0.79, 0.6, 73.1), float4(0.38, 0.12, -0.92, 101.3) };
        static const float much[10] = { 1.9e-3, 1.9e-3, 1.8e-3, 1.7e-3, 1.5e-3, 1.3e-3, 1.1e-3, 0.8e-3, 0.6e-3, 0.45e-3 };
        float wide = far * 2 / (unity_CameraProjection._m11 * _ScreenParams.y); float3 p = i.body + _GlassSeed.xyz, g = 0; p += 0.06 * sin(p.yzx * 6.1 + 1.3) + 0.03 * sin(p.zxy * 13.7);
        [unroll] for (int k = 0; k < 10; k++) g += way[k].xyz * (cos(dot(p, way[k].xyz) * way[k].w + k * 2.4) * much[k] * saturate(2 - wide * way[k].w * 0.8));
        g = mul((float3x3)unity_ObjectToWorld, g / Scale()); return normalize(n - (g - n * dot(g, n)) * _GlassWave.x * 1.8);
    }
    float _GlassWater; // 1 = pool water
    // Small waves for still water indoors: a few that run in different directions, fading out with distance before they get too fine to draw.
    float3 Waves(float3 p, float far)
    {
        [branch] if (_PoolSet.z > 0) { float2 s2 = StillSlope(p.xz, far); if (_PoolSet.w > 0) s2 += WakeSlope(p.xz); return normalize(float3(-s2.x, 1, -s2.y)); }
        float2 s = 0; float2 dirs[5] = { float2(0.8, 0.6), float2(-0.38, 0.92), float2(0.97, -0.26), float2(-0.7, -0.71), float2(0.1, 0.99) }; float k[5] = { 2.1, 3.7, 6.3, 11.0, 19.0 };
        for (int i = 0; i < 5; i++) s += dirs[i] * cos(dot(p.xz, dirs[i]) * k[i] + _Time.y * sqrt(9.81 * k[i]) * 0.6 + i * 1.7) * 0.011 * saturate(1.5 - far * k[i] * 0.006);
        return normalize(float3(-s.x, 1, -s.y));
    }
    float4 _GlassAxis; // w = 1: a window of two panes that counts as flat, xyz = where it faces
    float3 Normal(V i, float3 view, float far)
    {
        float3 n = _GlassAxis.w > 0 && _GlassWater <= 0 ? _GlassAxis.xyz : normalize(i.normal); if (_GlassWater > 0 && abs(n.y) > 0.9) n = Waves(i.world, far); if (_GlassWater <= 0) n = Wavy(n, i, far);
        return dot(n, view) > 0 ? -n : n;
    }
    // What is in front of the pane and what is behind it: 0 = air, 1 = water, 2 = the sea outside, which is water only below the waves. z = 1 when the far side is a tank with a shape we know; below 0: this is the inner of two panes, and the outer one is that many metres behind it. w = height of the still sea.
    float4 _GlassSides;
    float _GlassHigh; // no wave is higher than this. Farther from the still sea nobody has to look how high the waves are there
    bool Wet(float kind, float3 p)
    {
        if (kind < 0.5) return false; if (kind < 1.5) return true; float over = p.y - (_SeaMore.x < -9000 ? _GlassSides.w : _SeaMore.x), wave = 0;
        [branch] if (_SeaMore.x >= -9000 && abs(over) < _GlassHigh) wave = LensWater(p.xz); return over < wave;
    }
    // Where a view through the inner pane of a window comes to the outer one. What is behind the window starts there: the sea can stand higher or lower than at the inner pane, and only there the light bends.
    float3 Outer(float3 world, float3 view, float3 n) { return _GlassSides.z < 0 ? world + view * min(-_GlassSides.z / max(-dot(n, view), 0.2), 3) : world; }
    // How strongly light bends on its way from water into air. Domes, tunnels and the bubbles of vehicles are round: really bent, their outer part is a mirror all around, as in any bubble of air. _GlassCurve says how much of that there is.
    float _GlassCurve; float _GlassHow; // the second: 0 = no rays, 1 = rays where the picture has nothing, 2 = rays for everything
    // The player can weaken the bend of glass, apart from that of the sea: _GlassBend, 1 = as in reality. kPane = how much denser the water behind or before this pane seems to be. kDense stays for the sea's surface.
    float _GlassBend;
    #define kPane (1 + (kDense - 1) * _GlassBend)
    float Round() { return _GlassSides.x > 1.5 && _GlassAxis.w <= 0 ? saturate(_GlassCurve) : 1; }
    // Share that is mirrored there; 1 = nothing gets out.
    float Inside(float nv)
    {
        float k = Round() * _GlassBend, e = 1 + (kDense - 1) * k, sin2 = e * e * (1 - nv * nv); if (sin2 >= 1) return 1; float c = sqrt(1 - sin2), rs = (e * nv - c) / (e * nv + c), rp = (nv - e * c) / (nv + e * c);
        return max(0.5 * (rs * rs + rp * rp), (1 - k) * (0.02 + 0.6 * pow(1 - nv, 5)));
    }
    // The sea lies between the eye and the pane: then the sea shows it, bent by its own waves, and nothing may be drawn on top of it. _GlassOver: 0 = both are in the same dry room, so there is no sea between them.
    float _GlassOver; bool SeaBetween(float3 world) { return _GlassOver > 0.5 && Wet(2, _WorldSpaceCameraPos) != Wet(2, world); }
    // How much is mirrored, as the player set it. What cannot get out of the water at all stays a mirror, otherwise it would turn black.
    float _GlassGain; float Gain(float f) { return min(f * lerp(_GlassGain, 1, smoothstep(0.7, 1, f)), 1); }
    float _GlassShow; bool Shown(float n) { return abs(_GlassShow - n) < 0.5; } // for tests: 1 = only the traced ray, 2 = only what the picture has, 3 = how surely the picture has it, 4 = traced ray without the picture's help, 5 = nothing mirrored, 6 = nothing but what is mirrored, 30 times as bright
    // The sea's surface as a bent way meets it from below. The rays do not know it, so it is worked out here from the same waves Sea.shader draws.
    float _GlassSky; // how bright the sky is seen from below; 0 = the sea is not ours
    float Surface_(float3 from, float3 d, bool outside)
    {
        if (_GlassSky <= 0 || !outside || d.y < 0.01) return 1e6; float s = max(_SeaMore.x - from.y, 0.01) / d.y;
        [unroll] for (int k = 0; k < 2; k++) s = max(_SeaMore.x + SeaShift((from + d * s).xz, max(0.1, s * 0.01)).y - from.y, 0.01) / d.y; return min(s, 2000);
    }
    // Its slope there, as wide as a pixel is: that is a long way at a flat angle, but only along the view. sq = the waves too small to see.
    float2 SlopeAt(float3 at, float3 d, float s, float pixels, out float2 sq)
    {
        float2 slope = 0, along = normalize(d.xz + 1e-5); float wide = max(s * 2 * pixels / (unity_CameraProjection._m11 * _ScreenParams.y), 0.002); sq = 0; if (WakeEdge(at.xz) > 0) slope = WakeSlope(at.xz);
        [unroll] for (int i = 0; i < 4; i++) { float3 uv = float3(at.xz / _SeaSizes[i], i); float2 x = float2(-along.y, along.x) * wide / _SeaSizes[i], y = along * wide / max(d.y, 0.02) / _SeaSizes[i]; float2 k = _SeaSlope.SampleGrad(sampler_SeaSlope, uv, x, y).xy; slope += k; sq += max(0, _SeaSpread.SampleGrad(sampler_SeaSlope, uv, x, y).xy - k * k); }
        return slope;
    }
    Texture2D _SkyMap;
    float4 _GlowZone; // y: metres of clear water before our fog starts
    // past: what the ray met above the water, a = 1 when it met something there. The way back to the eye comes on top later.
    // thrown: what the ray met after the surface threw it back, a = the share that is open water.
    float3 FromBelow(float3 at, float3 d, float s, float4 past, float4 thrown)
    {
        float2 sq, slope = SlopeAt(at, d, s, 1, sq);
        float3 n = normalize(float3(-slope.x, 1, -slope.y)); float rough = max(0.5 * (sq.x + sq.y), 0.0008), nv = max(dot(d, n), 0.02);
        float sin2 = kBelow * kBelow * (1 - nv * nv), soft = 0.02 + 3 * sqrt(rough), cosT = sqrt(max(1 - sin2, 0)), rs = (kBelow * nv - cosT) / (kBelow * nv + cosT), rp = (nv - kBelow * cosT) / (nv + kBelow * cosT), kept = lerp(saturate(0.5 * (rs * rs + rp * rp)), 1, smoothstep(1 - soft, 1 + soft, sin2));
        float3 out_ = sin2 < 0.999 ? refract(d, -n, kBelow) : normalize(float3(d.x, 0.02, d.z)); out_.y = max(out_.y, 0.01); out_ = normalize(out_);
        float w, h, m; _SkyMap.GetDimensions(0, w, h, m); float3 sky = _SkyMap.SampleLevel(linearClampSampler, out_.xz / (1 + out_.y) * 0.454546 + 0.5, clamp(log2(sqrt(rough) * 1.5 * w * 0.35), 0, max(m - 1, 0))).rgb;
        // What is mirrored is the bright water just under the surface, as in Sea.shader: the glow our fog adds along the last half of the way to it. The fog is only known inside the picture,
        // so it is taken from the nearest place there; that also makes this meet the picture without a seam.
        float2 lens = float2(unity_CameraProjection._m00, unity_CameraProjection._m11); float3 v = mul((float3x3)UNITY_MATRIX_V, d); float2 q = v.xy * lens / max(-v.z, 0.15); q = clamp(q, -0.96, 0.96);
        float3 near = normalize(mul(float3(q / lens, -1), (float3x3)UNITY_MATRIX_V)); if (near.y < 0.03) near = normalize(float3(near.x, 0.03, near.z)); near *= min(max(_SeaMore.x - _WorldSpaceCameraPos.y, 0.3) / near.y, 150);
        float3 l1, t1, l2, t2, l, t, lamps; Even(near * clamp(_GlowZone.y / length(near), 0.5, 0.98), l1, t1, lamps); Even(near * 0.98, l2, t2, lamps); Even(normalize(float3(near.x, min(near.y, 0.02), near.z)) * 200, l, t, lamps); float3 took = t1 - t2; float3 mirrored = reflect(d, -n); l = lerp(l, min(max(l2 - l1, 0) / max(took, 1e-3), 4), saturate(took * 25) * lerp(0.35, 1, saturate(-mirrored.y * 2.5))); return lerp(lerp(sky, past.rgb, past.a) * _GlassSky, thrown.rgb + thrown.a * l * 0.8, kept);
    }
    float4x4 _GlassTo, _GlassFrom; float4 _GlassShape;      // from the world to the tank and back; half its size, or radius, 0, length of the straight part; w = 1 for a box, 2 for an upright round or long tank; 3 = the glass of a vehicle, seen from inside, x = 1: with its hull and arms in _GlassOwn
    // Metres to where a way that starts inside the tank or on its wall leaves it, and the wall's normal there, outwards.
    float Leaves(float3 o, float3 d, out float3 n)
    {
        float3 p = mul(_GlassTo, float4(o, 1)).xyz, v = mul((float3x3)_GlassTo, d), m; float t = 0; m = 0;
        if (_GlassShape.w < 1.5)
        {
            float3 far = (sign(v) * _GlassShape.xyz - p) / (abs(v) < 1e-5 ? 1e-5 * (v < 0 ? -1 : 1) : v); t = min(far.x, min(far.y, far.z)); m = t == far.x ? float3(sign(v.x), 0, 0) : t == far.y ? float3(0, sign(v.y), 0) : float3(0, 0, sign(v.z));
        }
        else
        {
            float r = _GlassShape.x, l = _GlassShape.z, a = max(dot(v.xz, v.xz), 1e-6); m = float3(0, 1, 0);
            [unroll] for (int k = 0; k < 2; k++) { float2 q = p.xz - float2(k * l, 0); float b = dot(q, v.xz), e = b * b - a * (dot(q, q) - r * r); if (e > 0) { float x = (-b + sqrt(e)) / a; if (x > t) { t = x; m = float3(q + v.xz * x, 0).xzy; } } }
            if (l > 0 && abs(v.z) > 1e-4) { float x = (sign(v.z) * r - p.z) / v.z, at = p.x + v.x * x; if (at > 0 && at < l && x > t) { t = x; m = float3(0, 0, sign(v.z)); } }
        }
        n = normalize(mul((float3x3)_GlassFrom, m)); return max(t, 0);
    }
    float2 Folded8(float3 n) { float3 o = n / (abs(n.x) + abs(n.y) + abs(n.z)); if (o.z < 0) o.xy = (1 - abs(o.yx)) * float2(o.x < 0 ? -1 : 1, o.y < 0 ? -1 : 1); return o.xy; }
    float Tight(float3 n) { float2 o = round((Folded8(n) * 0.5 + 0.5) * 4095); return o.x * 4096 + o.y; }
    // Where the bent way from an eye to a thing goes through a flat pane: p on it, n towards the eye, eta = how much denser it is behind the pane than before it. Snell's law, solved in four steps.
    float3 Crossing(float3 from, float3 p, float3 n, float3 thing, float eta)
    {
        float h1 = max(dot(from - p, n), 1e-3), h2 = max(dot(p - thing, n), 1e-3); float3 foot = from - n * h1, l = thing - foot + n * h2; float len = length(l); if (len < 1e-4) return foot; float s = len * h1 / (h1 + h2 / eta);
        for (int k = 0; k < 4; k++) { float r = len - s, a = sqrt(s * s + h1 * h1), b = sqrt(r * r + h2 * h2); s = clamp(s - (s / a - eta * r / b) / (h1 * h1 / (a * a * a) + eta * h2 * h2 / (b * b * b)), 0, len); }
        return foot + l / len * s;
    }
    // The traced picture. part 0: what the pane mirrors, 1: what is seen through it.
    float4x4 _GlassWas; // where a point of the pane was a frame ago: a vehicle's windows move
    Texture2D _GlassPlace, _GlassMirror; float4 _GlassEye, _GlassX, _GlassY, _GlassZ;
    // Beside the last frame's picture there is nothing: what lies as far inside its edge looks much more natural there than its last column drawn long.
    float2 Inside(float2 at) { return saturate(1 - abs(1 - abs(at))); }
    float2 TracedAt(float3 world, float part, out float away)
    {
        float w, h; _GlassMirror.GetDimensions(w, h); h *= 0.5; float3 p = mul(_GlassWas, float4(world, 1)).xyz - _GlassEye.xyz; float d = max(dot(p, _GlassZ.xyz), 0.01); float2 at = Inside(float2(dot(p, _GlassX.xyz), dot(p, _GlassY.xyz)) / d + float2(_GlassX.w, _GlassY.w));
        away = 0; if (part < 0.5)
        {
            // A mirrored thing seems to stand behind the pane, as far as it is in front of it.
            float a = _GlassMirror.Load(int3(min(at * float2(w, h), float2(w, h) - 1), 0)).a; away = a; float3 q = p + normalize(world - _WorldSpaceCameraPos) * a; float e = dot(q, _GlassZ.xyz); float2 to = float2(dot(q, _GlassX.xyz), dot(q, _GlassY.xyz)) / max(e, 0.01) + float2(_GlassX.w, _GlassY.w);
            if (a > 0 && e > 0.01 && all(to == saturate(to))) { float b = _GlassMirror.Load(int3(min(to * float2(w, h), float2(w, h) - 1), 0)).a; if (b > 0 && abs(a - b) < 0.35 * a + 0.2) at = to; }
        }
        at.y = (clamp(at.y, 0.5 / h, 1 - 0.5 / h) + part) * 0.5; return at;
    }
    float4 Traced(float3 world, float part) { float away; return _GlassMirror.SampleLevel(linearClampSampler, TracedAt(world, part, away), 0); }
    // Where a point was in the picture the rays belong to, as seen from the eye of that time.
    float2 Then(float3 q, out bool there) { q -= _GlassEye.xyz; float e = dot(q, _GlassZ.xyz); float2 at = float2(dot(q, _GlassX.xyz), dot(q, _GlassY.xyz)) / max(e, 0.01) + float2(_GlassX.w, _GlassY.w); there = e > 0.01 && all(at == saturate(at)); return at; }
    // Points without a ray (a = 0) are black. They count for nothing: mixed in, they drew a thin dark line where rays and the picture meet.
    float Reached(float2 at) { float w, h; _GlassMirror.GetDimensions(w, h); h *= 0.5; return _GlassMirror.Load(int3(min(at * float2(w, h), float2(w, h) - 1) + float2(0, h), 0)).a; }
    float4 Kept(float2 at, float a)
    {
        float w, h; _GlassMirror.GetDimensions(w, h); h *= 0.5; float2 t = clamp(at * float2(w, h) - 0.5, 0, float2(w, h) - 1), c = floor(t), f = t - c; float4 sum = 0;
        for (int k = 0; k < 4; k++) { float2 o = float2(k & 1, k >> 1), s = lerp(1 - f, f, o); float4 g = _GlassMirror.Load(int3(min(c + o, float2(w, h) - 1) + float2(0, h), 0)); if (g.a != 0) sum += float4(g.rgb, 1) * s.x * s.y; }
        return float4(sum.rgb / max(sum.a, 1e-5), a);
    }
    // What was seen through it, with its distance: that is a number per pixel and must not be blended. dry = nothing but air on the way. sways = a plant that the game moves and the rays do not. From 2100 on: what the sea's surface throws back from below, + 1000 * the share that is open water.
    // This was traced a picture ago, from where the eye was then. A window a step away moves a hundred points from one picture to the next when you walk past it, and a plant behind it only a few. So the bent way of today is followed outwards, and at each distance
    // it is looked up whether the thing seen there then stood that far away. The first that fits is it. lost = nothing did: it was hidden then, or beside the pane. Only taking what stood at the same place of the pane would draw things twice.
    // p, n: where the light bends and which way the pane faces there; d: the bent way; dense: how much denser it is behind the pane; up: metres to the sea's surface.
    float Metres(float a, float up) { return a > 2000 ? min(up, 300) : a > 500 ? a - 600 : a < -1.5 ? -a - 2 : a; }
    // gone = there is none at all: that part of the glass was hidden or outside the picture then.
    float4 Beyond(float3 world, float3 p, float3 n, float3 d, float dense, float up, out bool dry, out bool sways, out bool lost, out bool gone)
    {
        bool there; float3 then = mul(_GlassWas, float4(world, 1)).xyz, pane = mul(_GlassWas, float4(p, 1)).xyz, face = mul((float3x3)_GlassWas, n); float2 from = Inside(Then(then, there)); float r = Reached(from); lost = gone = !there || r == 0;
        if (distance(_WorldSpaceCameraPos, _GlassEye.xyz) + distance(pane, p) > 0.001)
        {
            float last = 0.05, far = -1, best = 0; float2 bestAt = 0; lost = true; bool behind = false;
            [loop] for (int k = 0; k < 24 && lost; k++)
            {
                float t = 0.15 * pow(2000, k / 23.0); float3 q = Crossing(_GlassEye.xyz, pane, face, p + d * t, dense); float2 at = Then(q, there); if (!there) { last = t; continue; }
                float c = Reached(at); if (c == 0) { last = t; continue; } float m = Metres(c, up), over = distance(p + d * t, q) - m; if (m > far) { far = m; best = c; bestAt = at; }
                if (over >= 0 || k == 23 && m > 285)
                {
                    if (!behind && over >= 0)
                    {
                        float lo = last, hi = t; [loop] for (int j = 0; j < 7; j++) { float mid = (lo + hi) * 0.5; q = Crossing(_GlassEye.xyz, pane, face, p + d * mid, dense); float2 to = Then(q, there); float e = there ? Reached(to) : 0, o = e == 0 ? -1 : distance(p + d * mid, q) - Metres(e, up); if (o >= 0) { hi = mid; c = e; at = to; over = o; m = Metres(e, up); } else lo = mid; }
                    }
                    if (over < 0.05 * m + 0.08) { r = c; from = at; lost = false; } behind = over >= 0;
                }
                else behind = false;
                last = t;
            }
            gone = lost && best == 0; if (lost) { r = best; from = bestAt; } // the furthest of what was seen along it: a gap that opens beside a thing shows what is behind it
        }
        // Where rays and the picture meet, the border wanders by a point from one picture to the next, and the rays are a picture old. So a point without a ray there takes that of the point beside it.
        [branch] if (gone)
        {
            float w, h; _GlassMirror.GetDimensions(w, h); static const int2 beside[8] = { int2(1, 0), int2(-1, 0), int2(0, 1), int2(0, -1), int2(1, 1), int2(-1, 1), int2(1, -1), int2(-1, -1) }; float2 home = Inside(Then(then, there));
            [loop] for (int k = 0; k < 8 && gone; k++) { float2 at = saturate(home + beside[k] / float2(w, h * 0.5)); float a = Reached(at); if (a != 0) { r = a; from = at; gone = false; } }
        }
        sways = r > 500 && r < 1000; dry = r < -1.5; return Kept(from, sways ? r - 600 : dry ? -r - 2 : r);
    }
    // Is this the pane that was traced here? Behind it there may be others.
    float Front(V i)
    {
        float w, h; _GlassPlace.GetDimensions(w, h); float2 at = i.screen.xy / i.screen.w * float2(w, h) - 0.5; int2 c = floor(at); float off = 1e9;
        for (int k = 0; k < 4; k++) { float z = _GlassPlace.Load(int3(clamp(c + int2(k & 1, k >> 1), 0, int2(w, h) - 1), 0)).x; if (z > 0) off = min(off, abs(z - i.screen.z)); }
        return 0.01 + i.screen.z * 0.01 + fwidth(i.screen.z) * 2 - off;
    }
    sampler2D _CameraDepthTexture;
    float Eye(float2 uv) { return LinearEyeDepth(tex2Dlod(_CameraDepthTexture, float4(uv, 0, 0)).r); }
    float Rim(float2 at) { return smoothstep(0, 0.09, min(min(at.x, 1 - at.x), min(at.y, 1 - at.y))); } // the picture gives way to the traced ray towards its edge
    // The hull and the arms of the vehicle around the eye, as far as they are in the picture (pass 5). They stay as they are: the glass does not bend them, and what they hide is looked for behind them. A box around the vehicle cut its moving arms into pieces.
    Texture2D _GlassOwn; bool Ours(float2 at) { if (_GlassShape.w < 2.5 || _GlassShape.x <= 0) return false; float w, h; _GlassOwn.GetDimensions(w, h); return _GlassOwn.Load(int3(min(at * float2(w, h), float2(w, h) - 1), 0)).r > 0.5; }
    // whole: the picture counts right up to its edge, and w = 2 says that the way left it there.
    // Follows a way through the picture. xy = where it ends there, z = how surely that is it, w = 1 when it met something, 0 when it was still open at the end. metres = how long it is; hid = it went behind something, so it may have met that and not what we found. Things in front of the way are passed behind. The steps are even in the picture, so that small things are not stepped over.
    float4 Find(float3 from, float3 dir, float reach, bool whole, out float metres, out bool hid)
    {
        metres = reach; hid = false;
        float4 q = mul(UNITY_MATRIX_VP, float4(from, 1)); float3 a = float3(ComputeScreenPos(q).xy, q.w); q = mul(UNITY_MATRIX_VP, float4(dir, 0)); float3 b = float3(ComputeScreenPos(q).xy, q.w), c; float last = 0, s = 0; float2 at = 0; bool behind = false;
        if (a.z + b.z * reach < 0.1) reach = max(a.z - 0.1, 0) / max(-b.z, 1e-4); float end = max(a.z + b.z * reach, 0.05); // not behind the camera
        // A step every four pixels, or thin leaves are stepped over. Only as far as the way stays in the picture.
        float2 first = a.xy / a.z, all_ = (a.xy + b.xy * reach) / end - first, to = ((all_ > 0) - first) / (abs(all_) < 1e-6 ? 1e-6 : all_); float out_ = min(1, min(to.x, to.y)); if (out_ <= 0) { if (whole) metres = 0; return float4(saturate(first), 0, whole ? 2 : 1); } int steps = clamp(ceil(length(all_ * out_ * _ScreenParams.xy) / 4), 12, 72);
        [loop] for (int k = 1; k <= steps + (out_ < 1 ? 1 : 0); k++)
        {
            { float t = out_ * k / steps; s = reach * t * a.z / ((1 - t) * end + t * a.z); } c = a + b * s; at = c.xy / c.z; if (c.z < _ProjectionParams.y || any(at != saturate(at))) { if (whole) metres = s; return float4(saturate(at), 0, whole ? 2 : 1); }
            float still = c.z - Eye(at); if (still > 0 && Ours(at)) { behind = hid = true; last = s; continue; } if (behind && still > 0.1 + 0.1 * c.z) { last = s; continue; } // still behind the same thing
            if (still > 0)
            {
                float lo = last, hi = s; [loop] for (int j = 0; j < 9; j++) { float m = (lo + hi) * 0.5; c = a + b * m; float over = c.z - Eye(c.xy / c.z); if (over > 0 && !(behind && over > 0.1 + 0.1 * c.z)) hi = m; else lo = m; }
                c = a + b * hi; float2 hit = saturate(c.xy / c.z); float sure = Ours(hit) ? 0 : saturate(2 - abs(Eye(hit) - c.z) / (0.015 + 0.008 * c.z + (hi - lo) * abs(b.z))) * // a way that passes a little behind something has not met it
                     (whole ? 1 : Rim(hit));
                if (sure > 0.05) { metres = hi; return float4(hit, sure, 1); } behind = hid = true;
            }
            else behind = false;
            last = s;
        }
        return float4(at, behind ? 0 : whole ? 1 : Rim(at), 0);
    }
    // Whether the picture at a place was seen through the same stuff as the bent view. At the water line, what stands above it shows the sea from above. pane: a point on it and its normal.
    bool Same(float2 at, float3 pane, float3 n, bool wet)
    {
        if (_GlassSides.y < 1.5) return true;
        float4 q = mul(unity_CameraInvProjection, float4(at * 2 - 1, 1, 1)); float3 v = mul((float3x3)unity_CameraToWorld, float3(q.xy / q.w, -q.z / q.w)); float along = dot(v, n); if (abs(along) < 1e-4) return false;
        float t = dot(pane - _WorldSpaceCameraPos, n) / along; float3 q3 = _WorldSpaceCameraPos + v * t; if (wet) q3.y += 0.012 * t; return t <= 0 || Wet(_GlassSides.y, q3) == wet; // the foam along the edge itself belongs to neither
    }
    // Mixed, looking out: towards the picture's edge nothing is moved outwards by more than a third of what is left up to it, so that the bent view never needs what lies beside the picture: rays know it with other plants and without far ground, and that showed as a frame of its own around the view.
    // The way itself is turned, and in sea.hlsl by the same rule (Within), so that what a ray brings for a hidden place fits what the picture shows beside it.
    float3 Within(float2 own, float3 view, float3 d)
    {
        float4 q = mul(UNITY_MATRIX_VP, float4(d, 0)); q.w = max(q.w, 0.05); float2 go = ComputeScreenPos(q).xy / q.w - own, room = max(go > 0 ? 1 - own : own, 1e-4), much = 3 * abs(go) / room; much *= much; go *= pow(1 + much * much, -0.25); /* fading the bend out over a fixed strip smeared the view there */
        float3 ahead = -UNITY_MATRIX_V[2].xyz, v = view / max(dot(view, ahead), 0.05); return normalize(v + UNITY_MATRIX_V[0].xyz * (go.x * 2 / unity_CameraProjection._m00) + UNITY_MATRIX_V[1].xyz * (go.y * 2 / unity_CameraProjection._m11));
    }
    // Whether a frame, a strip or an arm is within two points of a place in the picture. Its soft edge colours the points beside it, and where the bent view took them, a thin grey line of its outline lay on the glass.
    bool Beside(float2 at, float3 p)
    {
        float pane = mul(UNITY_MATRIX_VP, float4(p, 1)).w * 1.02 + 0.05; [loop] for (int k = 0; k < 9; k++) { float2 uv = saturate(at + (float2(k % 3, k / 3) - 1) * 2 / _ScreenParams.xy); if (Eye(uv) < pane || Ours(uv)) return true; } return false;
    }
    // The bent way out through a window, in the picture. d: from Within.
    float4 Pictured(float2 own, float3 p, float3 d, float3 n, float reach, bool wet, out float metres, out bool hid)
    {
        float4 at = Find(p, d, reach, true, metres, hid);
        if (at.w > 1.5) { at.z = 1; at.w = 1; } // up to the picture's edge, and nothing in the way
        else if (at.w > 0 && metres < 0.3) at.z = 0; // its own frame, an arm or something held, never what lies outside
        if (at.z > 0 && Beside(at.xy, p)) { at.z = 0; hid = true; }
        if (at.z > 0 && !Same(at.xy, p, n, wet)) at.z = 0; return at;
    }
    ENDCG
    SubShader
    {
        // 0: where the panes are, half size: distance along the view, normal. Only the nearest pane counts, which pass 7 has found.
        Pass
        {
            Tags { "LightMode" = "PhoticPlace" }
            Cull Off ZWrite Off ZTest Equal
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float _GlassId, _GlassStep; // which pane this is, for _GlassFound; metres the eye may move past it in the time the smoothing needs
            float _GlassTall; float4 _GlassMarks; // rows of this smaller picture; marks for the plugin: fewer rays for the bent view, none for what is mirrored, glass of the vehicle around the eye; w = 1: for the bent view, rays only where the picture has nothing
            float Deep(float2 at) { return LinearEyeDepth(tex2Dlod(_CameraDepthTexture, float4(at, 0, 0)).r); }
            // Traced views come a picture late. Glass that a frame, an arm or a leg hides now may be free by then, so what lies close to a place where it is seen is traced too.
            // Only moving the eye brings it out, not turning it, and the farther the closer the thing is that hides it.
            bool Soon(float2 own, float z, float before)
            {
                float wide = _ScreenParams.y / _ScreenParams.x, much = min(0.0632, 0.008 + _GlassStep * 0.5 * unity_CameraProjection._m11 * max(1 / max(before, 0.05) - 1 / z, 0));
                [loop] for (int k = 0; k < 24; k++) { float s, c; sincos(k * 2.39996, s, c); if (Deep(saturate(own + float2(c * wide, s) * (much * (0.127 + 0.03796 * k)))) > z) return true; } return false;
            }
            float4 Frag(V i, out float2 found : SV_Target1) : SV_Target0
            {
                found = 0; float3 view = i.world - _WorldSpaceCameraPos; float far = length(view); view /= far; float2 own = i.screen.xy / i.screen.w;
                float before = Deep(own); bool covered = before < i.screen.z; [branch] if (covered && !Soon(own, i.screen.z, before)) { discard; return 0; } if (SeaBetween(i.world)) discard;
                if (_GlassWater > 0) clip(_WorldSpaceCameraPos.y - i.world.y); // from below the game draws no more than a tint
                // Packed for the plugin, see sea.hlsl. How the light goes on: 0 = straight, 1 = bent on its way from water into air, from 2 = from air into water, and the pane that bends it is behind this one, by 4 cm for each step; from 40 = out of a vehicle. 64 = into a tank.
                // And how the sea's surface is tilted where the bent way meets it: there the ray is thrown back.
                float3 n = Normal(i, view, far); bool a = Wet(_GlassSides.x, i.world), b = Wet(_GlassSides.y, Outer(i.world, view, n));
                float sort = a == b || _GlassSides.z > 0 && !a ? 0 : a ? 1 : 2 + min(round(max(-_GlassSides.z, 0) / 0.04), 37), tilt = 0;
                if (sort > 1.5 && _GlassMarks.w > 0)
                {
                    // What the picture shows of the bent way is sharper, and has the grass and far plants that rays do not know.
                    if (covered) sort = 0; else { float3 p = Outer(i.world, view, n), d = Within(own, view, refract(view, n, 1 / kPane)); float metres; bool hid; float4 at = Pictured(own, p, d, n, min(60, Surface_(p, d, _GlassSides.y > 1.5)), b, metres, hid); if (at.z >= 1 && !hid) { sort = 0; if (_GlassId > 0) found = float2(at.x + 2 * _GlassId, at.y); } }
                }
                if (sort > 1.5)
                {
                    float3 p = Outer(i.world, view, n), d = refract(view, n, 1 / kPane); if (_GlassMarks.w > 0) d = Within(own, view, d); float s = Surface_(p, d, _GlassSides.y > 1.5); float2 sq; if (_GlassShape.w > 2.5) sort = 40;
                    if (s < 1e5) { float2 k = clamp(round(SlopeAt(p + d * s, d, s, _ScreenParams.y / max(_GlassTall, 1), sq) * 170) + 256, 1, 511); tilt = k.x * 512 + k.y; }
                }
                if (a && !b && sort > 0) tilt = round(1000 * (kPane - 1) * Round()); if (_GlassHow < 0.5) sort = tilt = 0;
                // A tank: how far the bent way runs in it, and the far wall it leaves through. The two normals then share the places of one, 12 bits for each number.
                if (_GlassSides.z > 0 && !a && _GlassHow > 0.5) { float3 m; float reach = Leaves(i.world, refract(view, n, 1 / kPane), m); return float4(i.screen.z, _GlassMarks.x > 0 ? -1 - Tight(n) : Tight(n), _GlassMarks.y > 0 ? -1 - Tight(m) : Tight(m), 64 * 262144.0 + min(round(reach * 5000) * 2, 262142)); }
                return float4(i.screen.z, Folded8(n) + 4 * float2(_GlassMarks.y > 0 && !(a && !b), _GlassMarks.x > 0) + 8 * float2(_GlassMarks.z > 0, _GlassMarks.w > 0 && sort > 1.5), sort * 262144 + tilt);
            }
            ENDCG
        }
        // 1: adds the reflection to the picture. Second picture, only while something needs to know how the picture moves (pass 9): how bright the mirror image is there, and what lies on the glass.
        Pass
        {
            Tags { "LightMode" = "PhoticPlace" }
            Cull Off ZWrite Off ZTest LEqual Blend 0 One SrcAlpha, Zero One Blend 1 One One
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            Texture2D _GlassDirt; SamplerState sampler_GlassDirt; // pass 6: smudges, scratches, water marks, dust, on a square of 1.6 m
            float4 Dirt(float2 uv, float2 gx, float2 gy, float pick)
            {
                float2 b = float2(0.37 - uv.x, uv.y + 0.61) * 1.39; float soft = 1 + 5 * smoothstep(1.5, 8, 2048 * sqrt(min(dot(gx, gx), dot(gy, gy)))); gx *= soft; gy *= soft; // from afar a point holds a few specks, now more, now fewer, and they sparkled. Then only their average counts.
                float4 one = 0, two = 0; [branch] if (pick < 1) one = _GlassDirt.SampleGrad(sampler_GlassDirt, uv, gx, gy); [branch] if (pick > 0) two = _GlassDirt.SampleGrad(sampler_GlassDirt, b, float2(-gx.x, gx.y) * 1.39, float2(-gy.x, gy.y) * 1.39); return lerp(one, two, pick);
            }
            // What is on the glass there, 0 to 1 each. Two sizes of the same pattern take turns in patches that never repeat, and there is more of it in some places than in others.
            float4 On(V i, float3 n, float3 gx, float3 gy)
            {
                i.body *= _GlassSeed.w; gx *= _GlassSeed.w; gy *= _GlassSeed.w; float3 p = i.body + _GlassSeed.xyz, own = abs(normalize(mul(n, (float3x3)unity_ObjectToWorld) / Scale())), w = pow(own, 8); w /= w.x + w.y + w.z; float3 q = p + 0.21 * sin(p.zxy * 3.1);
                float pick = smoothstep(-0.25, 0.25, sin(q.x * 2.3 + q.y * 1.7) + sin(q.z * 2.9 - q.y * 1.1) + 0.7 * sin(q.y * 4.3 + q.x * 3.7 - q.z * 2.1)); float4 much = saturate(0.75 + 0.5 * float4(sin(q.x * 1.9 - q.z * 1.3 + q.y) + 0.5 * sin(q.y * 5.3 + q.z * 3.9), sin(q.z * 2.2 + q.y * 1.4), sin(q.x * 2.7 + q.z * 1.6 + 2) - 0.2, 0.4 * sin(q.y * 1.5 + q.x)));
                p /= 1.6; gx /= 1.6; gy /= 1.6; const float least = 0.004; float4 sum = 0; // most panes face along one axis of their own
                [branch] if (w.x > least) sum += Dirt(p.zy, gx.zy, gy.zy, pick) * w.x; [branch] if (w.y > least) sum += Dirt(p.xz, gx.xz, gy.xz, pick) * w.y; [branch] if (w.z > least) sum += Dirt(p.xy, gx.xy, gy.xy, pick) * w.z; return sum * much;
            }
            float _GlassFog, _GlassDeep; // 1 = there is our water between the eye and the pane; above 0 = the eye is under water, times the strength of reflections
            float _GlassFogged; // 1 = our water fog is there to be looked up
            // What lies on the glass is lit like the water right beside it: by the sun, where it gets there, and brighter towards it; by lamps, glowing things and all the water around. The fog knows all that. What it adds over two metres, for what it takes away there, is the light on something white that hangs in it.
            // Before the pane when the eye is in the water too, else behind it. The mirror image, which stood for that light before, is dark in a cabin: from the seat nothing could be seen on the glass.
            float3 DirtLight(float3 world, float3 view, float far, float3 without)
            {
                [branch] if (_GlassFogged <= 0 || world.y > _GlassSides.w) return without; bool before = _GlassFog > 0; float from = before ? max(far - 2, far * 0.3) : far + 0.3, to = before ? far : far + 2.3; float3 l1, t1, l2, t2, lamps; Even(view * from, l1, t1, lamps); Even(view * to, l2, t2, lamps); // TRIAL(T-123): without the beams of lamps, decided by "air-inside:mirror". They shine away from the glass, and clear water shows them without losing light, so light over loss came out many times too bright: smudges blazed in front of the Prawn Suit's own lamps
                float3 took = max(t1 - t2, 0), lit = min(max(l2 - l1, 0) / max(took, 1e-3), 8); return lerp(without, lerp(lit, dot(lit, float3(0.2126, 0.7152, 0.0722)), 0.7) * 1.5, saturate(max(took.r, max(took.g, took.b)) * 25));
            }
            float _GlassStays; // 0 = the glass of another vehicle, whose movement nobody knows here
            float2 Shine(float3 mirror, float3 dirt) { return float2(dot(mirror, float3(0.2126, 0.7152, 0.0722)), dot(dirt, float3(0.2126, 0.7152, 0.0722))) * _GlassStays; }
            float4 Frag(V i, out float2 shine : SV_Target1) : SV_Target0
            {
                shine = 0; float front = Front(i); float3 gx = ddx(i.body), gy = ddy(i.body); [branch] if (front < 0) { discard; return 0; } if (Shown(5) || SeaBetween(i.world)) discard;
                float3 view = i.world - _WorldSpaceCameraPos; float far = length(view); view /= far;
                if (_GlassWater > 0) clip(_WorldSpaceCameraPos.y - i.world.y);
                float3 n = Normal(i, view, far); float nv = saturate(-dot(n, view)), f0 = _GlassWater > 0 ? 0.02 : 0.04, f = f0 + (1 - f0) * pow(1 - nv, 5);
                if (_GlassWater <= 0) f = 2 * f / (1 + f);                  // a pane has two sides, and both mirror
                if (Wet(_GlassSides.x, i.world) && !Wet(_GlassSides.y, Outer(i.world, view, n))) f = Inside(nv); // seen from the water
                f = Gain(f);
                // Parts of some panes lie on the frame itself, up to a hand above it (the Seamoth's arms). There is no glass to see there.
                float bare = 1; if (_GlassWater <= 0) bare = smoothstep(0.03, 0.15, (Eye(i.screen.xy / i.screen.w) / i.screen.z - 1) * far * nv); f *= bare;
                float away; float2 spot = TracedAt(i.world, 0, away); float4 mirror = _GlassMirror.SampleLevel(linearClampSampler, spot, 0); float3 around = 0; float cover = 0; float2 open = 0; // open: how much of what is mirrored, and of the haze around it, is open water
                // Roughness blurs what is mirrored, more the farther it is from the glass. Smudges and marks throw a part of it much wider. What lies on the glass is lit by all that, and it hides what is behind it: hardly anything seen straight on, a lot at a flat angle.
                if (_GlassSeed.w > 0 && mirror.a > 0 && any(_GlassWorn + _GlassWave.y > 0))
                {
                    float4 on = On(i, n, gx, gy) * float4(_GlassWorn.yzw, _GlassWave.y); float w, h; _GlassMirror.GetDimensions(w, h); h *= 0.5; float reach = away / (away + far) * 0.5; float2 lens = float2(unity_CameraProjection._m00, unity_CameraProjection._m11) * reach * float2(w, h);
                    float2 fine = lens * (0.0035 * _GlassWorn.x + 0.010 * on.x + 0.008 * on.z), wide = lens * 0.11; float turn = frac(52.9829189 * frac(dot(floor(i.at.xy), float2(0.06711056, 0.00583715)))) * 6.2831853; float4 sum = float4(mirror.rgb, 1), far_ = float4(mirror.rgb, 1) * 0.5; float2 mid = spot * float2(w, h * 2);
                    // In the water its own colour hangs on the distance. Blurring only the light left a hard, ragged outline where things end before open water. So things and open water are counted apart and laid over each other at the end. One mean distance for both drew a mesh into the open water.
                    float thick = _GlassDeep > 0 && i.world.y < _GlassSides.w ? 0.03 : 0, first = thick > 0 && mirror.a >= 299 ? 0 : exp(-thick * clamp(mirror.a, 0.05, 299)); sum = float4(mirror.rgb * first, first); far_ = sum * 0.5; float2 taken = float2(1, 0.5), none = first > 0 ? 0 : taken;
                    [loop] for (int k = 0; k < 16; k++)
                    {
                        float s, c; sincos(turn + k * 2.39996, s, c); bool near = k < 8; float2 q = mid + float2(c, s) * (near ? fine * sqrt((k + 0.5) / 8) : wide * sqrt((k - 7.5) / 8)); if (near && fine.y < 0.35 || q.x < 0 || q.y < 0 || q.x >= w || q.y >= h) continue;
                        float4 t = _GlassMirror.Load(int3(q, 0)); if (t.a <= 0) continue; float left_ = thick > 0 && t.a >= 299 ? 0 : exp(-thick * clamp(t.a, 0.05, 299)); if (near) { sum += float4(t.rgb, 1) * left_; taken.x++; none.x += left_ <= 0; } else { far_ += float4(t.rgb, 1) * left_; taken.y++; none.y += left_ <= 0; }
                    }
                    around = far_.rgb / max(far_.a, 1e-9); float haze = saturate(0.02 * _GlassWorn.x + 0.30 * on.x + 0.22 * on.z + 0.25 * on.y); sum = lerp(sum / taken.x, far_ / taken.y, haze); mirror.rgb = sum.rgb / max(sum.a, 1e-9); none /= taken; open.x = lerp(none.x, none.y, haze); open.y = none.y; if (thick > 0) mirror.a = min(-log(max(sum.a / max(1 - open.x, 1e-4), 1e-5)) / thick, 299);
                    cover = 1 - exp(-(0.05 * on.x + 0.45 * on.y + 0.16 * on.z + 0.35 * on.w) * (0.35 + 0.65 / max(nv, 0.12))); cover *= bare * saturate(_GlassGain); around *= 0.75;
                }
                float3 light = 0, through = 1, dirt = 0; if (_GlassFog > 0) At(i.world - _WorldSpaceCameraPos, light, through);
                [branch] if (cover > 0) dirt = (DirtLight(i.world, view, far, around) * through + light) * cover; // light: the water before the pane is not hidden by what lies on it
                if (_GlassDeep > 0 && i.world.y < _GlassSides.w)
                {
                    // The ray brought the bare light of what it met. The water on the whole way comes on top, without the part in front of the pane, which the picture has already. Where it met nothing, that is all there is to see.
                    float3 r = reflect(view, n), all_, left; float s = clamp(mirror.a, 0.05, 300); if (r.y > 0.001) s = min(s, max(_GlassSides.w - i.world.y, 0.05) / r.y); At(i.world + r * s - _WorldSpaceCameraPos, all_, left);
                    all_ = max(all_ - light, 0) * _GlassDeep; float3 water = all_;
                    if (any(open > 0) || mirror.a >= 299 || r.y > 0.01) { float3 none_; s = 300; if (r.y > 0.001) s = min(s, max(_GlassSides.w - i.world.y, 0.05) / r.y); At(i.world + r * s - _WorldSpaceCameraPos, water, none_); water = max(water - light, 0) * _GlassDeep; }
                    // Upwards the way ends at the sea's surface, seen from below. The rays do not know it.
                    float up = Surface_(i.world, r, true), top = mirror.a >= min(up, 299) ? 1 : open.x; float3 over = 0;
                    [branch] if (up < 1e5 && top * f > 0.005) { float3 l_, t_; At(i.world + r * min(up, 300) - _WorldSpaceCameraPos, l_, t_); over = FromBelow(i.world + r * up, r, up, 0, float4(0, 0, 0, 1)) * t_ * _GlassDeep; if (top >= 1) mirror.rgb = 0; open.x = max(open.x, top); }
                    float3 seen = (mirror.rgb * left * (1 - open.x) + lerp(all_, water + over, open.x)) * f * (1 - cover); if (Shown(6)) { seen *= 30; dirt *= 30; } shine = Shine(seen, dirt); return float4(max(seen + dirt, 0), 1 - cover);
                }
                mirror.rgb *= f * (1 - cover) * through; if (Shown(6)) { mirror.rgb *= 30; dirt *= 30; } shine = Shine(mirror.rgb, dirt); return float4(max(mirror.rgb + dirt, 0), 1 - cover);
            }
            ENDCG
        }
        // 2: bends the view where a pane parts air and water. Two flat sides of a pane cancel out, so only what lies before and behind it counts.
        Pass
        {
            Tags { "LightMode" = "PhoticPlace" }
            Cull Off ZWrite Off ZTest Equal
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float _GlassPlain; // what a pane lets through that the game lays straight over the picture (the moonpool from outside), not in the layers: a ray has to pass it too
            Texture2D _GlassBehind, _GlassTint, _GlassVeil; // the picture so far with all see-through things; what those make of white and of black
            Texture2D _GlassFound; float _GlassId; // what pass 0 found in the picture already: where, + 2 * the number of the pane
            float _GlassFogged; // 1 = our water fog is there to be looked up
            // The place in the picture of a point whose distance is known from the traced ray. z = how surely it is seen there.
            float3 There(float3 p, float slack)
            {
                float4 q = mul(UNITY_MATRIX_VP, float4(p, 1)); float2 at = ComputeScreenPos(q).xy / q.w; if (q.w < _ProjectionParams.y || any(at != saturate(at))) return float3(saturate(at), 0);
                return float3(at, saturate(2 - abs(Eye(at) - q.w) / (slack * q.w + 0.05)) * Rim(at));
            }
            // The beams of sunlight on the way to a place that a ray found: from the picture of them where it reaches that far, otherwise added up here, behind a frame, an arm or a strip. Without them such a place stood out as a plain band with a hard edge.
            Texture2D _SeaBeams;
            float3 BeamsTo(float3 to, float2 pixel)
            {
                if (_RippleAt.w <= 0) return 0; float3 way = to - _WorldSpaceCameraPos; float z = max(dot(way, -UNITY_MATRIX_V[2].xyz), 0.05 * length(way)); float4 q = mul(UNITY_MATRIX_VP, float4(to, 1)); float2 at = ComputeScreenPos(q).xy / max(q.w, 1e-3);
                [branch] if (q.w > 0.05 && all(at == saturate(at)) && Eye(at) > min(z, 100) * 0.97) return _SeaBeams.SampleLevel(linearClampSampler, at, 0).rgb;
                return BeamsUpTo(BeamsBy(way / z, 96, frac(52.9829189 * frac(dot(floor(pixel), float2(0.06711056, 0.00583715))))), way / z, z);
            }
            // See-through things, other panes among them, dim what lies behind them. So this has to be looked up where the bent way leads. At the pane's own place it would show the outline of a dome where that would be without the bend.
            float2 Dimmed(float2 own, float3 to, float3 p, float3 n, bool wet, float z)
            {
                float4 q = mul(UNITY_MATRIX_VP, float4(to, 1)); if (q.w < _ProjectionParams.y) return own; float2 at = ComputeScreenPos(q).xy / q.w; if (any(at != saturate(at)) || !Same(at, p, n, wet)) return own;
                return Eye(at) > z * 1.03 + 0.05 ? at : own; // the frame is in front there
            }
            // What something hides, from beside that thing: only from places as far away (z), from open water (z = 0), or from further away than something (z = minus its distance). a = how much of it there is.
            float4 Aside(float2 at, float z, float3 pane, float3 n)
            {
                float4 sum = 0; float most = 0, wide = _ScreenParams.y / _ScreenParams.x;
                [loop] for (int k = 0; k < 20; k++)
                {
                    float s, c; sincos(k * 2.39996, s, c); float r = 0.012 + 0.007 * k; float2 q = at + float2(c * wide, s) * r; most += 1 / r; if (any(q != saturate(q))) continue; float e = Eye(q);
                    if ((z > 0 ? abs(e - z) < 0.1 + 0.07 * z : e > (z < 0 ? -z : 20)) && Same(q, pane, n, true)) sum += float4(_GlassBehind.SampleLevel(linearClampSampler, q, 0).rgb, 1) / r;
                }
                return sum.a > 0 ? float4(sum.rgb / sum.a, saturate(sum.a / most * 3)) : 0;
            }
            // Open water that lies outside the picture, usually the sea's surface overhead: the picture folded back at its edge, squeezed together more and more further out. Only repeating the edge would draw stripes.
            float2 Folded(float3 way)
            {
                float4 q = mul(UNITY_MATRIX_VP, float4(way, 0)); q.w = max(q.w, 0.03); float2 at = ComputeScreenPos(q).xy / q.w, under = max(-at, 0), over = max(at - 1, 0); return saturate(at) + under / (1 + under) - over / (1 + over);
            }
            float3 Picture(float2 at) { return _GlassBehind.SampleLevel(linearClampSampler, at, 0).rgb; }
            // The same for a look from the water into a room. The picture's fog runs on through the room as if it were full of water; it ends at the pane, as for rays. The game marks what is indoors in the last two bits of the normal picture.
            sampler2D _CameraGBufferTexture2; Texture2D _Glow; 
            // What glows there by itself, and how much of it the fog gives back for the game's clear zone, as in VolumeFog.shader.
            float3 Glows(float2 at, float3 way, out float3 back)
            {
                back = 1; if (_GlowZone.z <= 0) return 0; float far = length(way); float3 l, t; At(way * min(1, _GlowZone.x / max(far, 1e-3)), l, t); t = min(1, t / max(exp(-_Dusty * float3(0.93, 1, 1.12)), 1e-7)); back = min(1 / max(t, 1e-3), 100);
                float w, h; _Glow.GetDimensions(w, h); return _Glow.Load(int3(min(at * float2(w, h), float2(w, h) - 1), 0)).rgb;
            }
            float3 IntoRoom(float2 at, float3 p, bool in_)
            {
                float3 c = Picture(at); if (!in_ || _GlassFogged <= 0 || _WorldSpaceCameraPos.y > _GlassSides.w || frac(tex2Dlod(_CameraGBufferTexture2, float4(at, 0, 0)).a * 1.5) < 0.25) return c;
                float4 q = mul(unity_CameraInvProjection, float4(at * 2 - 1, 1, 1)); float3 v = mul((float3x3)unity_CameraToWorld, float3(q.xy / q.w, -q.z / q.w)), l, t, l1, t1; v *= Eye(at) / max(dot(v, -UNITY_MATRIX_V[2].xyz), 1e-4);
                At(v, l, t); c = max(c - l, 0) / max(t, 0.05); float3 g, back; g = Glows(at, v, back); g = min(g, c / back); c -= g * (back - 1);
                float3 w = p - _WorldSpaceCameraPos; Glows(at, w, back); At(w, l1, t1); return (c + g * (back - 1)) * t1 + l1;
            }
            // What a pane mirrors is only traced for the nearest pane. Behind another one, such as the cockpit's own, it would be missing, and at a flat angle, where the pane is all mirror, there would be a black hole.
            // Seen that flat, the picture shows most of it. For the rest there is the open water that way.
            float3 AlsoMirrored(float3 p, float3 r)
            {
                float metres; bool hid; float4 at = Find(p + r * 0.05, r, 40, false, metres, hid); float3 open = Picture(saturate(at.xy));
                if (_GlassFogged > 0) { float s = r.y > 0.001 ? min(60, max(_SeaMore.x - p.y, 0.1) / r.y) : 60; float3 t; At(p + r * s - _WorldSpaceCameraPos, open, t); }
                return lerp(open, Picture(at.xy), at.z);
            }
            float4 Frag(V i, float face : VFACE) : SV_Target
            {
                clip(Eye(i.screen.xy / i.screen.w) - i.screen.z); if (SeaBetween(i.world)) discard; float3 view = i.world - _WorldSpaceCameraPos; float far = length(view); view /= far; float2 own = i.screen.xy / i.screen.w; float front = Front(i);
                float3 n = Normal(i, view, far), p = Outer(i.world, view, n); bool a = Wet(_GlassSides.x, i.world), b = Wet(_GlassSides.y, p); if (a == b) discard; float nv = saturate(-dot(n, view)), kept = a ? 1 - Gain(Inside(nv)) : 1; float3 straight = _GlassBehind.SampleLevel(linearClampSampler, own, 0).rgb, seen = 0; if (!a && Ours(own)) return float4(straight, 1);
                if (kept > 0)
                {
                    float3 d = refract(view, n, a ? 1 + (kPane - 1) * Round() : 1 / kPane), m, exact = d; bool tank = _GlassSides.z > 0 && !a; bool full = _GlassHow > 1.5, first = !a && !tank && !full, hid = false, known = false; float metres = 0; float4 at = 0; if (first) d = Within(own, view, d); full = full || Shown(4);
                    [branch] if (first && _GlassId > 0) { float w, h; _GlassFound.GetDimensions(w, h); float2 k = _GlassFound.Load(int3(min(own * float2(w, h), float2(w, h) - 1), 0)).xy; if (k.x > 0 && floor(k.x * 0.5) == _GlassId) { known = true; at = float4(k.x - 2 * _GlassId, k.y, 1, 1); } }
                    float up = 1e6; [branch] if (b && !tank && !known) up = Surface_(p, d, _GlassSides.y > 1.5); float reach = min(60, up); [branch] if (tank) reach = Leaves(i.world, d, m); [branch] if (known) { } else if (first) at = Pictured(own, p, d, n, max(reach, 0.1), b, metres, hid); else { at = Find(p, d, max(reach, 0.1), false, metres, hid); if (!tank && at.z > 0 && !Same(at.xy, p, n, b)) at.z = 0; }
                    if (tank && at.w == 0)
                    {
                        // Out again on the other side, or back in from there when the angle is too flat.
                        float3 o = i.world + d * reach, e = refract(d, -m, kPane); bool back = !any(e); if (back) { e = reflect(d, -m); }
                        at = Find(o, e, back ? 4 : 40, false, metres, hid); metres += reach;
                    }
                    float3 other = straight;
                    bool dryRay = true, sways = false, lost = false, gone = false; float4 ray = 0; if (tank && (full || at.z < 1)) { ray = Beyond(i.world, p, n, d, kPane, 1e6, dryRay, sways, lost, gone); if (gone) ray.a = 0; }
                    if (tank && ray.a > 0)
                    {
                        // As for other panes below: the ray, and from the picture what stands clearly in front of what it met.
                        if (full && !((sways || lost) && !hid && !Shown(4))) at.z = at.w > 0 && !hid && !Shown(4) ? at.z * saturate((ray.a * 0.96 - 0.1 - metres) / (0.03 * ray.a + 0.06)) : 0;
                        other = ray.rgb; if (!dryRay && _GlassFogged > 0) { float3 l, t; At(p + d * min(ray.a, 300) - _WorldSpaceCameraPos, l, t); other = other * t + l; }
                        float2 dim = Dimmed(own, p + d * min(ray.a, 60), p, n, true, i.screen.z); float3 veil = _GlassVeil.SampleLevel(linearClampSampler, dim, 0).rgb; other = other * (face < 0 ? 1 : _GlassPlain) * saturate(_GlassTint.SampleLevel(linearClampSampler, dim, 0).rgb - veil) + veil;
                    }
                    else if (tank) { if (at.z > 0) other = Picture(at.xy); else if (!gone) { float4 beside = Aside(at.xy, -1.1 * Eye(at.xy), i.world, n); other = beside.a > 0 ? beside.rgb : Picture(at.xy); } } // the edge of what is there, rather than the view that is not bent
                    else if (at.z < 1 || hid || full || a || Shown(1))
                    {
                        // Hidden by the frame, behind something, or off the picture: the traced ray. It knows how far the thing is, and it may be in the picture there after all, sharper.
                        // Otherwise it brings the bare light of what it met, and the water on the way comes on top.
                        bool dry; float4 r = Beyond(i.world, p, n, exact, a ? 1 / (1 + (kPane - 1) * Round()) : kPane, up, dry, sways, lost, gone), thrown = float4(0, 0, 0, 1); if (gone && _GlassHow > 0.5) { r = 0; dry = false; if (first && at.z > 0) at.z = 1; } bool none = r.a <= 0; if (r.a > 2000) { thrown = float4(r.rgb, saturate((r.a - 2100) / 1000)); r = float4(r.rgb, 300); none = up < 1e5; } if (none) r.a = 0; // the traced picture is half as fine, so along the edge of the water some points have no ray
                        if (b && (none || dry && d.y * max(d.y, 0) < 1 - 1 / (kBelow * kBelow))) { dry = false; r = float4(0, 0, 0, 300); } // a wave higher than the mean sea: the ray took itself to be in the air, but at such a flat angle no way leads out of the water
                        // Through the sea's surface, before it met anything.
                        [branch] if (a && !b && !none && !dry) up = Surface_(p, d, true); // through the room and out into the water again
                        bool top = up < 1e5 && (b && (none || dry) || r.a > up); if (top) { bool some = !none && (dry || r.a < 290) && r.a < 290; r = float4(FromBelow(p + d * up, d, up, some ? float4(r.rgb, 1) : 0, thrown), up); dry = false; }
                        bool open = !top && !dry && r.a >= 290; if (hid && (dry || !open) && r.a > 0 && metres > r.a * 1.15 + 0.4) at.z = 0; // it met the thing it went behind. Also when it met nothing in the picture: the wall it went through hid that.
                        float3 there = There(p + d * (open ? 60 : r.a), 0.03); if (top) there.z = all(there.xy > 0 && there.xy < 1) && Eye(there.xy) > max(dot(p + d * up - _WorldSpaceCameraPos, -UNITY_MATRIX_V[2].xyz), 0) * 0.97 ? Rim(there.xy) : 0; if (open) there.z = Eye(there.xy) > 20 ? Rim(there.xy) : 0;
                        // Rays for everything: then the picture only gives what they don't know, such as schools of fish and grass. That is whatever stands clearly in front of what the ray met.
                        // The same for what the rays have in another place than the picture, because it sways, and for what they had not seen yet.
                        if (full && !((sways || lost) && !hid && !Shown(4))) { float met = open ? 300 : r.a; at.z = at.w > 0 && !hid && !Shown(4) ? at.z * saturate((met * 0.99 - 0.04 - metres) / (0.01 * met + 0.04)) : 0; } // tight, because grass, which rays do not know, stands close in front of the ground
                        other = r.rgb; if (_GlassFogged > 0 && (!dry || _GlassSides.x > 1.5)) {
                            float3 l, t, q = p + d * (dry ? 0 : (top ? min(r.a, 5000) : open ? 5000 : min(r.a, 300))); if (b && _WorldSpaceCameraPos.y > _GlassSides.w - 0.3) q.y = min(q.y, _GlassSides.w - 0.2 * length(q.xz - _WorldSpaceCameraPos.xz)); // the eye is above the sea, where the fog only knows ways that go down into it
                            At(q - _WorldSpaceCameraPos, l, t); other = max(other * t + l + (dry ? 0 : BeamsTo(q, i.at.xy)), 0);
                            [branch] if (_EyeCount.x > 0 && !dry && !top && !open) other += EyesAt(p + d * r.a - _WorldSpaceCameraPos, t); } // hunters' eyes throw a lamp's light back; the ray does not know that
                        float4 beside = 0; bool within = all(there.xy > 0 && there.xy < 1); if (there.z < 1 && !top && (within || open || none) && _GlassHow < 0.5) beside = Aside(saturate(there.xy), open ? 0 : max(mul(UNITY_MATRIX_VP, float4(p + d * r.a, 1)).w, 0.1), p, n);
                        if (open && _GlassHow < 0.5 && any(there.xy != saturate(there.xy) || there.xy == 0 || there.xy == 1)) { float2 f = Folded(d); beside = Eye(f) > 20 && Same(f, p, n, true) ? float4(Picture(f), 1) : Aside(f, 0, p, n); there.z = 0; }
                        if (none && !b) { other = straight; beside = 0; there.z = 0; }
                        if (gone && !top && _GlassHow > 0.5) { beside = float4(straight, 1); there.z = 0; } // for one picture the view without the bend: the right things, a little beside their place
                        float2 dim = Dimmed(own, p + d * min(r.a, 60), p, n, b, i.screen.z);
                        if (full || there.z > 0 && (!Same(there.xy, p, n, b) || !a && Beside(there.xy, p))) there.z = 0;
                        { float3 veil = _GlassVeil.SampleLevel(linearClampSampler, dim, 0).rgb; other = lerp(other * (face < 0 ? 1 : _GlassPlain) * saturate(_GlassTint.SampleLevel(linearClampSampler, dim, 0).rgb - veil) + veil, beside.rgb, beside.a); }
                        if (there.z > 0) other = lerp(other, IntoRoom(there.xy, p, a), there.z);
                    }
                    seen = lerp(other, IntoRoom(at.xy, p, a), at.z); if (Shown(1)) seen = other; else if (Shown(2)) seen = Picture(at.xy); else if (Shown(3)) seen = at.z * 0.3;
                }
                seen *= kept; if (a && kept < 0.97 && front < 0 && !Shown(5)) seen += AlsoMirrored(p, reflect(view, n)) * (1 - kept);
                // A pane that mirrors hides what is behind it, but not the water and the silt in front of it. The mirror image comes without that part, so it was missing here: a black ring around the glass, in front of a cloud of silt.
                else if (a && kept < 1 && _GlassFogged > 0) { float3 l, t; At(i.world - _WorldSpaceCameraPos, l, t); seen += l * (1 - kept); }
                // Not where the pane lies on its own frame: closer than the rays begin behind it (5 mm looking in, 3 cm looking out). So close nothing moves visibly.
                float least = a ? 0.005 : 0.03, glass = smoothstep(least, least * 2, (Eye(own) / i.screen.z - 1) * far * nv); return float4(lerp(straight, seen, glass), 1);
            }
            ENDCG
        }
        // 3: puts the bent views on the picture. They were drawn on their own, so that of several panes behind each other the nearest one counts.
        Pass
        {
            Tags { "LightMode" = "PhoticPlace" }
            Cull Off ZWrite Off ZTest Always Blend SrcAlpha OneMinusSrcAlpha, Zero One
            CGPROGRAM
            #pragma vertex Whole
            #pragma fragment Frag
            Texture2D _GlassBent;
            float4 Whole(uint i : SV_VertexID) : SV_Position { return float4(i == 1 ? 3 : -1, i == 2 ? 3 : -1, 0.5, 1); }
            float4 Frag(float4 at : SV_Position) : SV_Target { return _GlassBent.Load(int3(at.xy, 0)); }
            ENDCG
        }
        // 4: empties the game's two layers of see-through things where a bent view was drawn, which has them already.
        Pass
        {
            Tags { "LightMode" = "PhoticPlace" }
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma vertex Whole
            #pragma fragment Frag
            Texture2D _GlassBent;
            float4 Whole(uint i : SV_VertexID) : SV_Position { return float4(i == 1 ? 3 : -1, i == 2 ? 3 : -1, 0.5, 1); }
            void Frag(float4 at : SV_Position, out float4 a : SV_Target0, out float4 b : SV_Target1) { if (_GlassBent.Load(int3(at.xy, 0)).a < 0.5) discard; a = b = float4(0, 0, 0, 1); }
            ENDCG
        }
        // 5: marks where the vehicle around the eye is what one sees.
        Pass
        {
            Tags { "LightMode" = "PhoticPlace" }
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(V i) : SV_Target { clip(0.01 + 0.01 * i.screen.z - abs(Eye(i.screen.xy / i.screen.w) - i.screen.z)); return 1; }
            ENDCG
        }
        // 6: paints what lies on used glass, once: r = smudges and wiping marks, g = scratches, b = dried drops and runs, a = dust. A square of 1.6 m whose edges fit together.
        Pass
        {
            Tags { "LightMode" = "PhoticPlace" }
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma vertex Whole
            #pragma fragment Frag
            static const float kDirt = 2048;
            float4 Whole(uint i : SV_VertexID) : SV_Position { return float4(i == 1 ? 3 : -1, i == 2 ? 3 : -1, 0.5, 1); }
            float Value(float2 p, float2 times, float seed)
            {
                p *= times; float2 c = floor(p), f = p - c; f = f * f * (3 - 2 * f); c *= c < times; float2 d = c + 1; d *= d < times; // fmod rounds on the card, and left a cut
                return lerp(lerp(Hash3(float3(c, seed)).x, Hash3(float3(d.x, c.y, seed)).x, f.x), lerp(Hash3(float3(c.x, d.y, seed)).x, Hash3(float3(d, seed)).x, f.x), f.y);
            }
            float2 Near(float2 d) { return frac(d + 0.5) - 0.5; }
            float4 Frag(float4 at : SV_Position) : SV_Target
            {
                float2 uv = frac(at.xy / kDirt); float px = 1 / kDirt; float4 o = 0;
                // Smudges: soft clouds, and in them the arcs a cloth leaves.
                float2 bent = frac(uv + 0.06 * float2(sin(6.2831853 * uv.y), cos(6.2831853 * uv.x)) + 0.02 * float2(sin(12.566371 * uv.y + 2), sin(18.849556 * uv.x)) + 1); float cloud = 0.45 * Value(uv, 5, 3) + 0.3 * Value(bent, 11, 5) + 0.17 * Value(uv, 23, 7) + 0.08 * Value(uv, 61, 9);
                float greasy = 0.5 * Value(bent, 61, 17) + 0.5 * Value(uv, 149, 19), arcs = 0;
                [loop] for (int w = 0; w < 22; w++)
                {
                    float3 a = Hash3(float3(w, 101, 3)), b = Hash3(float3(w, 103, 5)), e = Hash3(float3(w, 107, 9)); float2 d = Near(uv - a.xy); float r = length(d), beside = abs(r - 0.07 - 0.25 * b.x) / (0.025 + 0.055 * b.y); if (beside >= 1) continue;
                    float s, c; sincos(a.z * 6.2831853, s, c); float along = acos(clamp(dot(d, float2(c, s)) / max(r, 1e-4), -1, 1)) / (0.45 + 0.8 * e.x); if (along >= 1) continue;
                    float2 q = r * float2(110, 260), f = q; q = floor(q); f -= q; f = f * f * (3 - 2 * f); float lines = 0.6 * lerp(Hash3(float3(q.x, w, 23)).x, Hash3(float3(q.x + 1, w, 23)).x, f.x) + 0.4 * lerp(Hash3(float3(q.y, w, 29)).x, Hash3(float3(q.y + 1, w, 29)).x, f.y);
                    arcs = max(arcs, (1 - smoothstep(0.45, 1, along)) * (1 - smoothstep(0.5, 1, beside)) * (0.25 + 0.75 * smoothstep(0.25, 0.85, lines)) * (0.3 + 0.7 * e.y));
                }
                o.r = smoothstep(0.42, 0.78, cloud) * (0.52 + 0.2 * greasy) * (1 - 0.5 * arcs) + 0.6 * arcs * (0.4 + 0.6 * smoothstep(0.3, 0.6, cloud));
                // Scratches: fine, slightly bent, most of them short and faint; some in groups, as from one sweep of sand.
                [loop] for (int j = 0; j < 130; j++)
                {
                    float group = j < 60 ? floor(j / 5.0) : j; float3 a = Hash3(float3(group, 1, 7)), b = Hash3(float3(j, 5, 3)), e = Hash3(float3(j, 9, 21)); float2 from = a.xy + (j < 60 ? (b.xy - 0.5) * 0.05 : 0); float s, c; sincos((a.z + (j < 60 ? (b.z - 0.5) * 0.02 : 0)) * 6.2831853, s, c);
                    float2 d = Near(uv - from); float x = d.x * c + d.y * s, len = lerp(0.015, 0.2, e.x * e.x * e.x), y = d.y * c - d.x * s + (a.x - 0.5) * 1.6 * x * x, on = saturate(1 - x * x / (len * len)); if (on <= 0) continue;
                    o.g = max(o.g, saturate(1.15 - abs(y) * kDirt / lerp(0.7, 1.3, e.y)) * sqrt(on) * lerp(0.15, 1, e.z * e.z) * (0.6 + 0.4 * Value(uv, 120, 31)));
                }
                // Dried drops: a rim of lime around next to nothing. And runs, downwards.
                [loop] for (int g = 0; g < 3; g++)
                {
                    float cells = g == 0 ? 13 : g == 1 ? 29 : 67; float2 q = uv * cells, c = floor(q);
                    [loop] for (int k = 0; k < 9; k++)
                    {
                        float2 t = c + float2(k % 3, k / 3) - 1, wrap = t - cells * floor((t + 0.5) / cells); float3 a = Hash3(float3(wrap, g * 11 + 41)), b = Hash3(float3(wrap, g * 11 + 43)); if (a.z > 0.3) continue;
                        float2 d = q - t - a.xy; float r = lerp(0.12, 0.42, b.x * b.x), far = length(d) + (Value(uv, cells * 5, 51) - 0.5) * 0.12 * r / 0.3, thick = 0.018 + 0.03 * r; o.b = max(o.b, (exp(-pow((far - r) / thick, 2)) * (0.4 + 0.6 * Value(uv, cells * 3, 53)) + 0.14 * smoothstep(r, r * 0.6, far)) * (0.35 + 0.65 * b.y));
                    }
                }
                [loop] for (int l = 0; l < 26; l++)
                {
                    float3 a = Hash3(float3(l, 61, 2)), b = Hash3(float3(l, 67, 4)); float2 d = Near(uv - a.xy); d.x += 0.004 * sin(uv.y * 37.699112 + l) + 0.0015 * sin(uv.y * 119.38052 + l * 2); float len = lerp(0.05, 0.3, b.x), down = -d.y; if (down < 0 || down > len) continue;
                    float wide = lerp(0.0015, 0.005, b.y); o.b = max(o.b, (exp(-pow((abs(d.x) - wide) / (wide * 0.35), 2)) * 0.5 + 0.12 * step(abs(d.x), wide)) * (1 - down / len) * smoothstep(0, 0.15, down / len) * b.z);
                }
                // Dust: specks, a few hairs of it, thicker in some places.
                [loop] for (int m = 0; m < 2; m++)
                {
                    float cells = m == 0 ? 150 : 290; float2 q = uv * cells, c = floor(q);
                    [loop] for (int n = 0; n < 9; n++) // anywhere in its cell, so the neighbours' specks reach in. Specks near the middle of their cells showed as a raster from afar.
                    {
                        float2 t = c + float2(n % 3, n / 3) - 1, wrap = t - cells * floor((t + 0.5) / cells); float3 a = Hash3(float3(wrap, m * 7 + 71)), b = Hash3(float3(wrap, m * 7 + 73)); if (a.z > 0.55) continue;
                        float r = (0.45 + 1.3 * b.x * b.x * b.x) * px * cells; o.a = max(o.a, saturate((r - length(q - t - a.xy)) / (px * cells) + 0.6) * (0.3 + 0.7 * b.y));
                    }
                }
                [loop] for (int v = 0; v < 14; v++) { float3 a = Hash3(float3(v, 81, 6)), b = Hash3(float3(v, 83, 8)); float2 d = Near(uv - a.xy); float s, c; sincos(a.z * 6.2831853, s, c); float x = d.x * c + d.y * s, len = 0.004 + 0.012 * b.x, y = d.y * c - d.x * s + 40 * (b.y - 0.5) * x * x; if (abs(x) < len) o.a = max(o.a, saturate(1.2 - abs(y) * kDirt) * 0.7); }
                o.a *= 0.35 + 0.9 * smoothstep(0.3, 0.75, Value(uv, 7, 91)); return saturate(o);
            }
            ENDCG
        }
        // 7: how far the nearest pane is, before pass 0. Panes have two sides and stand behind each other, and the long way through the picture was followed for each of them.
        Pass
        {
            Tags { "LightMode" = "PhoticPlace" }
            Cull Off ZWrite On ZTest LEqual ColorMask 0
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(V i) : SV_Target { if (SeaBetween(i.world)) discard; if (_GlassWater > 0) clip(_WorldSpaceCameraPos.y - i.world.y); return 0; }
            ENDCG
        }
        // 8: the same before pass 2.
        Pass
        {
            Tags { "LightMode" = "PhoticPlace" }
            Cull Off ZWrite On ZTest LEqual ColorMask 0
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(V i) : SV_Target { clip(Eye(i.screen.xy / i.screen.w) - i.screen.z); if (SeaBetween(i.world) || Wet(_GlassSides.x, i.world) == Wet(_GlassSides.y, i.world)) discard; return 0; }
            ENDCG
        }
        // 9: how the picture moves where a mirror image, or what lies on the glass, stands out more than what is behind the glass. DLSS, FSR, frame generation and the motion blur only know how the things behind it move:
        // under way they dragged the cabin's reflection along with the water outside, and the frames they made up showed it beside its place.
        Pass
        {
            Tags { "LightMode" = "PhoticPlace" }
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma vertex Whole
            #pragma fragment Frag
            Texture2D _GlassShine, _GlassPicture; float4 _GlassCorner, _GlassRight, _GlassDown, _GlassNowX, _GlassNowY, _GlassNowZ, _GlassPrevX, _GlassPrevY, _GlassPrevZ, _GlassMoved; // where the eye looks, now and a picture ago; how far it moved since
            float4 _GlassCraftX, _GlassCraftY, _GlassCraftZ, _GlassCraftMore; // as in sea.hlsl
            float4 Whole(uint i : SV_VertexID) : SV_Position { return float4(i == 1 ? 3 : -1, i == 2 ? 3 : -1, 0.5, 1); }
            // The next four are those of sea.hlsl.
            bool Rides(float4 g) { return g.w < 16700000 && g.y > 6; }
            float3 Unfold(float2 o) { float3 n = float3(o, 1 - abs(o.x) - abs(o.y)); if (n.z < 0) n.xy = (1 - abs(n.yx)) * float2(n.x < 0 ? -1 : 1, n.y < 0 ? -1 : 1); return normalize(n); }
            float3 Facing(float4 g) { if (g.w > 16700000) { float c = g.y < 0 ? -g.y - 1 : g.y; return Unfold(float2(floor(c / 4096), fmod(c, 4096)) / 4095 * 2 - 1); } if (g.y > 6) g.y -= 8; if (g.y > 2) g.y -= 4; if (g.z > 6) g.z -= 8; if (g.z > 2) g.z -= 4; return Unfold(g.yz); }
            float3 Rode(float3 p) { return float3(dot(_GlassCraftX, float4(p, 1)), dot(_GlassCraftY, float4(p, 1)), dot(_GlassCraftZ, float4(p, 1))); }
            float3 RodeTurned(float3 n) { return float3(dot(_GlassCraftX.xyz, n), dot(_GlassCraftY.xyz, n), dot(_GlassCraftZ.xyz, n)); }
            float3 WayAt(float2 id, float2 size) { float2 uv = (id + 0.5) / size; return _GlassCorner.xyz + _GlassRight.xyz * uv.x + _GlassDown.xyz * uv.y; }
            // As MirroredThen in sea.hlsl: the point on a curved pane that mirrored the same thing a picture ago.
            bool MirroredThen(float2 at, float3 real, bool rides, float2 size, out float3 then)
            {
                then = 0; float fine = length(_GlassRight.xyz) / size.x; const int kStep = 3;
                [loop] for (int k = 0; k < 6; k++)
                {
                    int2 c = int2(at + 0.5); if (any(c < kStep) || any(c >= int2(size) - kStep)) return false; float3 p0 = 0, n0 = 0, a = 0, b = 0, moved[2] = { float3(0, 0, 0), float3(0, 0, 0) }; float2 e0 = 0, slope[2] = { float2(0, 0), float2(0, 0) }; bool there = false;
                    [loop] for (int j = 0; j < 3; j++)
                    {
                        bool ok = false;
                        [loop] for (int side = 1; side >= (j ? -1 : 1) && !ok; side -= 2)
                        {
                            int2 at2 = c + (j == 1 ? int2(kStep, 0) : j == 2 ? int2(0, kStep) : int2(0, 0)) * side; float4 o = _GlassPlace.Load(int3(at2, 0)); if (o.x <= 0 || Rides(o) != rides) continue;
                            float3 q = WayAt(at2, size) * o.x, n = Facing(o), p = rides ? Rode(q) : q + _GlassMoved.xyz; if (rides) n = RodeTurned(n);
                            if (j && (dot(n, n0) < 0.98 || abs(length(p) - length(p0)) > 0.05 * length(p0))) continue;
                            float3 way = reflect(normalize(p), n), to = normalize(real - p); if (!j) { a = normalize(cross(to, abs(to.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0))); b = cross(to, a); there = dot(way, to) > 0; }
                            float2 e = float2(dot(way - to, a), dot(way - to, b)); if (!j) { p0 = p; n0 = n; e0 = e; } else if (j == 1) { slope[0] = (e - e0) / (kStep * side); moved[0] = (p - p0) / (kStep * side); } else { slope[1] = (e - e0) / (kStep * side); moved[1] = (p - p0) / (kStep * side); } ok = true;
                        }
                        if (!ok) return false;
                    }
                    float det = slope[0].x * slope[1].y - slope[0].y * slope[1].x; if (abs(det) < 0.002 * fine * fine) return false;
                    float2 go = -float2(e0.x * slope[1].y - e0.y * slope[1].x, slope[0].x * e0.y - slope[0].y * e0.x) / det; float far = length(go);
                    if (far < 0.75) { then = p0 + moved[0] * go.x + moved[1] * go.y; return there; }
                    at = c + go * min(1, 60 / far);
                }
                return false;
            }
            float2 Frag(float4 at : SV_Position) : SV_Target
            {
                int2 mid = at.xy; float w, h; _GlassShine.GetDimensions(w, h); float2 shine = _GlassShine.Load(int3(mid, 0)).xy; [branch] if (shine.x + shine.y <= 0) { discard; return 0; }
                // What is seen of a layer is what changes in it from place to place. The one that changes most gives the movement.
                float3 most = -1e9, least = 1e9; float all = 0, n = 0;
                [loop] for (int k = 0; k < 16; k++)
                {
                    float s, c; sincos(k * 2.39996, s, c); int3 q = int3(clamp(mid + int2(round(float2(c, s) * (1 + k * 0.4))), 0, int2(w, h) - 1), 0); float2 r = _GlassShine.Load(q).xy; if (r.x + r.y <= 0) continue;
                    float sum = dot(max(_GlassPicture.Load(q).rgb, 0), float3(0.2126, 0.7152, 0.0722)); float3 v = float3(r, max(sum - r.x - r.y, 0)); most = max(most, v); least = min(least, v); all += sum; n++;
                }
                float3 range = most - least; [branch] if (n < 4 || max(range.x, range.y) <= max(range.z, 0.015 * all / n)) { discard; return 0; }
                float2 size, uv = at.xy / float2(w, h); _GlassPlace.GetDimensions(size.x, size.y); float2 spot = min(floor(uv * size), size - 1); float4 g = _GlassPlace.Load(int3(spot, 0)); float away = _GlassMirror.Load(int3(spot, 0)).a; [branch] if (g.x <= 0 || away <= 0) { discard; return 0; }
                float3 q = WayAt(uv * size - 0.5, size) * g.x, then; bool rides = Rides(g);
                if (range.y > range.x || rides && away < _GlassCraftMore.x) then = rides ? Rode(q) : q + _GlassMoved.xyz; // on the glass itself, or the cabin, which comes along like the eye: only turning the head moves it
                else
                {
                    float3 face = Facing(g), view = normalize(q), real = q + view * away; real -= 2 * dot(view * away, face) * face; real += _GlassMoved.xyz;
                    if (!MirroredThen(spot, real, rides, size, then)) { if (rides) { float3 m = RodeTurned(face); then = real - 2 * dot(real - Rode(q), m) * m; } else then = q + view * away + _GlassMoved.xyz; }
                }
                float d = dot(q, _GlassNowZ.xyz), e = dot(then, _GlassPrevZ.xyz); [branch] if (d <= 0 || e <= 0) { discard; return 0; }
                return float2(dot(q, _GlassNowX.xyz), dot(q, _GlassNowY.xyz)) / d - float2(dot(then, _GlassPrevX.xyz), dot(then, _GlassPrevY.xyz)) / e; // now minus before as part of the picture, like Unity; without the shift that DLSS and FSR ask for
            }
            ENDCG
        }
        // 10: for BeforeGlass.cs, how far the nearest pane is that has water on the eye's side. The glass around the eye has air there and does not count.
        Pass
        {
            Tags { "LightMode" = "PhoticPlace" }
            Cull Off ZWrite On ZTest LEqual
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(V i) : SV_Target { clip(Eye(i.screen.xy / i.screen.w) - i.screen.z); if (SeaBetween(i.world) || !Wet(_GlassSides.x, i.world)) discard; return i.screen.z; }
            ENDCG
        }
        // 11: puts a picture on where such a pane is; 12: empties the two layers there.
        Pass
        {
            Tags { "LightMode" = "PhoticPlace" }
            Cull Off ZWrite Off ZTest Always Blend One Zero, Zero One
            CGPROGRAM
            #pragma vertex Whole
            #pragma fragment Frag
            Texture2D _FxPlace, _FxLaid;
            float4 Whole(uint i : SV_VertexID) : SV_Position { return float4(i == 1 ? 3 : -1, i == 2 ? 3 : -1, 0.5, 1); }
            float4 Frag(float4 at : SV_Position) : SV_Target { if (_FxPlace.Load(int3(at.xy, 0)).x <= 0) discard; return _FxLaid.Load(int3(at.xy, 0)); }
            ENDCG
        }
        Pass
        {
            Tags { "LightMode" = "PhoticPlace" }
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma vertex Whole
            #pragma fragment Frag
            Texture2D _FxPlace;
            float4 Whole(uint i : SV_VertexID) : SV_Position { return float4(i == 1 ? 3 : -1, i == 2 ? 3 : -1, 0.5, 1); }
            void Frag(float4 at : SV_Position, out float4 a : SV_Target0, out float4 b : SV_Target1) { if (_FxPlace.Load(int3(at.xy, 0)).x <= 0) discard; a = b = float4(0, 0, 0, 1); }
            ENDCG
        }
    }
}
