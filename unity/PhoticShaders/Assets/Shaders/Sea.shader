// The surface of the sea, in place of the game's "Custom/WaterSurface": same mesh, own waves (Sea.compute) and own light.
// From above: the sky and traced things mirrored, the water below seen through it, the sun's glitter, light through the crests, foam.
// From below: Snell's window with the sky and what stands above, and around it the mirror that water is from inside.
Shader "Hidden/Photic/Sea"
{
    CGINCLUDE
    #pragma target 5.0
    #include "UnityCG.cginc"
    #include "Sea.hlsl"
    struct V { float4 at : SV_Position; float3 world : TEXCOORD0; float2 still : TEXCOORD1; float4 screen : TEXCOORD2; };
    // All patches of the game's mesh in one draw, without Unity's own way of doing that: it crashes on DirectX 12.
    struct Patch { float2 x, z; float3 at; float unused; }; StructuredBuffer<Patch> _Patches; StructuredBuffer<float2> _Corners;
    V Vert(uint corner : SV_VertexID, uint patch : SV_InstanceID)
    {
        Patch p = _Patches[patch]; float2 c = _Corners[corner];
        V o; o.still = p.at.xz + p.x * c.x + p.z * c.y;
        // The camera sees 1 to 2 km far, and from high up the sea would end there, with a strip of something else below the sky. So its last stretch is pulled out to the real horizon.
        float2 off = o.still - _WorldSpaceCameraPos.xz; float d = length(off), edge = _ProjectionParams.z * 0.85; if (d > edge) o.still += off / d * (d - edge) * 200;
        o.world = float3(o.still.x, p.at.y, o.still.y);
        float far = distance(o.world, _WorldSpaceCameraPos);
        o.world += SeaShift(o.still, max(0.04, far * 0.012));
        o.at = mul(UNITY_MATRIX_VP, float4(o.world, 1)); o.screen = ComputeScreenPos(o.at); o.screen.z = o.at.w; o.at.z = max(o.at.z, o.at.w * 1e-7); return o;
    }
    // Bases and vehicles keep the sea out: the game draws how far their hulls are away, seen from above (WaterClipProxy).
    sampler2D _ClipTexture; float4x4 _WorldToClipMatrix;
    float _SeaInset; // seen from a dry room, the sea ends this many metres further out: the hull the game knows leaves out the gap between the two panes of a window
    sampler3D _SeaCabinField; float4x4 _SeaCabin; float4 _SeaCabinLow, _SeaCabinPer; // the hull of the vehicle one sits in, itself: the map has half a metre between its points. w = 1: there is one
    float4 _PoolHole[16]; int _PoolHoles; // moonpools and flooded rooms with a surface of their own (Pools.cs): middle; the ways to two sides, over their length squared
    float Hull(float3 world) { for (int k = 0; k < _PoolHoles; k++) { float2 o = world.xz - _PoolHole[2 * k].xy; float4 w = _PoolHole[2 * k + 1]; if (max(abs(dot(o, w.xy)), abs(dot(o, w.zw))) < 1) return -1000; } float4 p = mul(_WorldToClipMatrix, float4(world, 1)); float2 c = tex2Dlod(_ClipTexture, float4(p.xy / p.w, 0, 0)).xy; float d = c.x + 10 + c.y * 1000;
        [branch] if (_SeaCabinLow.w > 0) { float3 q = (mul(_SeaCabin, float4(world, 1)).xyz - _SeaCabinLow.xyz) * _SeaCabinPer.xyz; if (all(q == saturate(q))) d = min(d, (tex3Dlod(_SeaCabinField, float4(q, 0)).a * 2 - 1) * 5); } return d; }
    // Seen from inside the cabin, is the vehicle's own wall behind this point of the sea? Then the point is in the cabin too: the wall one sees bulges out further than the shape the game knows. z: how far the point is, behind: how far what is drawn there.
    bool Walled(float3 world, float hull, float z, float behind) { [branch] if (_SeaCabinLow.w <= 0 || hull > 0.4) return false; return Hull(_WorldSpaceCameraPos + (world - _WorldSpaceCameraPos) * (behind / z)) < 0.4 && Hull(_WorldSpaceCameraPos) < 0; }
    ENDCG
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" }
        // 0: the picture
        Pass
        {
            Cull Off ZWrite On ZTest LEqual
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "WaterGrid.hlsl"
            #include "Heavens.hlsl"
            #include "Air.hlsl"
            #include "Foam.hlsl"
            float _OwnFoam; // 0 = the pattern of the game's foam
            float _SkyShare; // share of the sun that the clouds let through at the camera; the light we are given is already dimmed by it
            sampler2D _RefractionTexture, _CameraDepthTexture, _FoamTexture, _FoamMaskTexture; Texture2D _SkyMap;
            Texture2D _SeaMirror; float4 _SeaMirrorUse, _MirrorEye, _MirrorX, _MirrorY, _MirrorZ; // traced for the last frame's surface and camera; x = 1 when there is one
            Texture2D _UweExtinctionTexture, _UweScatteringTexture, _UweEmissiveTexture; float4x4 _UweCameraToVolumeMatrix;
            float _UweFogEnabled, _UweVolumeTextureSlices, _UweExtinctionAndScatteringScale, _UweSunAttenuationFactor, settingsSampleDistance, _SkyFogDensity, _FoamDistance, _FoamScale, _UnderWaterSkyBrightness;
            float3 _UweFogVsLightDirection, _UweFogWsLightDirection, _UweFogMiePhaseConst; float4 _UweFogLightColor, _UweTopAmbientColor, _SkyFogColor, _BackLightTint;
            Texture2D _SeaBeams; float4 _SeaLook;                                             // strength of the sun's glitter, of light through the crests, 1 = our fog, for tests: one layer alone

            float4 _Strike, _StrikeFrom;                                                           // lightning, too short for the round picture of the sky
            float3 Sky(float3 d, float rough)
            {
                d.y = max(d.y, 0); float w, h, n; _SkyMap.GetDimensions(0, w, h, n);
                return _SkyMap.SampleLevel(linearClampSampler, d.xz / (1 + d.y) * 0.454546 + 0.5, clamp(log2(max(rough, 1e-3) * w * 0.35), 0, max(n - 1, 0))).rgb + (_Strike.b > 0 ? _Strike.rgb * pow(saturate(dot(d, _StrikeFrom.xyz)), 14) : 0);
            }
            // The water's own look in a direction, the way the game's see-through things work it out. bare: without the beams of lamps. d in the camera's space. Gives light and the share that gets through.
            void GameWater(float3 d, float dist, out float3 light, out float3 through, bool bare = false)
            {
                float3 at = saturate(mul(_UweCameraToVolumeMatrix, float4(d * settingsSampleDistance, 1)).xyz);
                float s = at.y * _UweVolumeTextureSlices - 0.5, f = frac(s), y = 1 / _UweVolumeTextureSlices; float2 uv = float2(at.x, (s - f + at.z) * y), uv2 = uv + float2(0, y);
                float4 loss = lerp(_UweExtinctionTexture.SampleLevel(linearClampSampler, uv, 0), _UweExtinctionTexture.SampleLevel(linearClampSampler, uv2, 0), f);
                float4 scatter = lerp(_UweScatteringTexture.SampleLevel(linearClampSampler, uv, 0), _UweScatteringTexture.SampleLevel(linearClampSampler, uv2, 0), f);
                float4 glow4 = lerp(_UweEmissiveTexture.SampleLevel(linearClampSampler, uv, 0), _UweEmissiveTexture.SampleLevel(linearClampSampler, uv2, 0), f); float3 glow = glow4.rgb * (bare && _SeaLook.z > 0 ? glow4.a : 1);
                float3 e = max(loss.rgb * _UweExtinctionAndScatteringScale, 1e-6), up = _UweVsWaterPlane.xyz; float l = max(0, dist - loss.a), ln = max(dot(_UweFogVsLightDirection, up), 1e-4);
                float3 sun = e * _UweSunAttenuationFactor / ln, k = -e + dot(d, up) * sun, a = (dot(d * loss.a, up) + _UweVsWaterPlane.w) * sun;
                k = abs(k) < 1e-6 ? 1e-6 : k;
                float phase = _UweFogMiePhaseConst.x * pow(max(_UweFogMiePhaseConst.y - _UweFogMiePhaseConst.z * dot(d, -_UweFogVsLightDirection), 1e-4), -1.5);
                through = exp(-e * l);
                light = max(0, phase * scatter.rgb * _UweExtinctionAndScatteringScale * (_UweFogLightColor.rgb * _UweFogLightColor.w + _UweTopAmbientColor.rgb) * scatter.a * (exp(min(l * k + a, 20)) - exp(min(a, 20))) / k) + max(0, glow * (1 - through) / e);
            }
            float3 WaterFar(float3 d) { float3 l, t; GameWater(mul((float3x3)UNITY_MATRIX_V, d), 300, l, t, true); return l; } // deep water in this direction

            // Light mirrored by countless slopes too small to see (Beckmann).
            float Glitter(float3 n, float3 h, float a2) { float c = max(dot(n, h), 1e-3), c2 = c * c; return exp((c2 - 1) / (c2 * a2)) / (3.14159265 * a2 * c2 * c2); }
            float Eye(float2 uv) { return LinearEyeDepth(tex2Dlod(_CameraDepthTexture, float4(uv, 0, 0)).r); }
            // Which of the parts below are on: the bent view from above, both rays from below, waves that mirror waves; how high the waves get.
            float4 _SeaTrue;
            // The traced picture. part 0: what is mirrored, 1: what is seen through the surface.
            float4 Traced(float3 world, float part)
            {
                float w, h; _SeaMirror.GetDimensions(w, h); float3 p = world - _MirrorEye.xyz; float d = max(dot(p, _MirrorZ.xyz), 0.01);
                float2 at = float2(dot(p, _MirrorX.xyz), dot(p, _MirrorY.xyz)) / d + float2(_MirrorX.w, _MirrorY.w); at = saturate(1 - abs(1 - abs(at))); /* beside the last picture: folded back at its edge, or the last column would be drawn long on every quick turn */ at.y = (clamp(at.y, 1 / h, 1 - 1 / h) + part) * 0.5; return _SeaMirror.SampleLevel(linearClampSampler, at, 0);
            }
            // Light from a point under water, for a way of other than the straight one through it. straight: with the light and the loss our fog gave it on the straight way; bare: without either.
            float3 Rewater(float3 straight, bool bare, float3 at, float metres, out float3 glow)
            {
                float3 l, t; At(at - _WorldSpaceCameraPos, l, t); float high = _WorldSpaceCameraPos.y - at.y, under = _SeaMore.x - at.y, way = max(length(at - _WorldSpaceCameraPos) * saturate(under / max(high, 0.01)), 0.05);
                t = clamp(t, 0.01, 1); float3 now = pow(t, min(metres / way, 4)); glow = l * min((1 - now) / max(1 - t, 1e-3), 4);
                return bare ? straight * now + glow : max(straight - l, 0) * min(now / t, 4) + glow;
            }
            // What lies under the water, along the way the light is really bent. Looks for it in the picture first, which has all the detail. What the picture doesn't show comes from the traced ray.
            float2 On(float3 world) { float4 p = ComputeScreenPos(mul(UNITY_MATRIX_VP, float4(world, 1))); return p.xy / p.w; }
            // Sunbeams were added along the straight way. They are taken out of what is seen there and stay where the eye meets them, as strong as the light in the water on the new way.
            float3 Bent(float3 from, float3 dir, float z, float3 end, float2 near, float3 other, out float shown)
            {
                // a and b: place in the picture and distance along the view, times that distance, at the start and per metre.
                const float reach = 60; float4 q = mul(UNITY_MATRIX_VP, float4(from, 1)); float3 a = float3(ComputeScreenPos(q).xy, q.w); q = mul(UNITY_MATRIX_VP, float4(dir, 0)); float3 b = float3(ComputeScreenPos(q).xy, q.w), c;
                float last = 0, s = 0; bool hit = false, lost = false; float2 at = 0; shown = 1; float4 t = 0; int steps = 6;
                // The traced ray knows about where the way ends. Mostly a few looks around that place are enough.
                if (_SeaMirrorUse.x > 0)
                {
                    t = Traced(from, 1); last = t.a * 0.8; s = t.a * 1.25; c = a + b * last; float2 at2 = c.xy / c.z; bool open = c.z > _ProjectionParams.y && all(at2 == saturate(at2)) && Eye(at2) >= c.z;
                    c = a + b * s; at = c.xy / c.z; hit = open && c.z > _ProjectionParams.y && all(at == saturate(at)) && Eye(at) < c.z; if (hit) steps = 4; else last = s = 0;
                }
                [branch] if (!hit) [loop] for (int k = 1; k <= 9; k++)
                {
                    s = reach * (k / 9.0) * (k / 9.0); c = a + b * s; at = c.xy / c.z; if (c.z < _ProjectionParams.y || any(at != saturate(at))) { lost = true; break; }
                    if (Eye(at) < c.z) { hit = true; break; } last = s;
                }
                if (hit || lost)
                {
                    float lo = last, hi = s; [loop] for (int j = 0; j < steps; j++) { float m = (lo + hi) * 0.5; c = a + b * m; at = c.xy / c.z; if (c.z < _ProjectionParams.y || any(at != saturate(at)) || Eye(at) < c.z) hi = m; else lo = m; }
                    s = hi; c = a + b * s; at = saturate(c.xy / c.z); shown = saturate(2 - abs(Eye(at) - c.z) / (0.12 + 0.02 * c.z)); // or it went behind something that stands in front
                }
                // Off the picture, or hidden: the traced ray knows where it ends. Just past the edge the picture is taken as mirrored there, which keeps its detail; what lies farther out is left to the traced ray's coarse one.
                if (shown < 1 && _SeaMirrorUse.x > 0)
                {
                    c = a + b * t.a; float2 there = c.xy / max(c.z, 1e-3), out_ = max(max(-there, there - 1), 0); float past = max(out_.x, out_.y);
                    if (lost && c.z > _ProjectionParams.y && past < 0.4) { float2 back = 1 - abs(1 - abs(there)); float w = (1 - smoothstep(0.15, 0.4, past)) * saturate(2 - abs(Eye(back) - c.z) / (0.5 + 0.3 * c.z)); if (w > shown) { at = back; s = t.a; shown = w; } }
                }
                float3 seen = tex2Dlod(_RefractionTexture, float4(at, 0, 0)).rgb, glow = 0, glow2 = 0; bool ours = _SeaLook.z > 0; if (ours) seen = Rewater(max(seen - _SeaBeams.SampleLevel(linearClampSampler, at, 0).rgb, 0), false, from + dir * s, s, glow);
                if (shown < 1 && _SeaMirrorUse.x > 0) { other = ours ? Rewater(t.rgb, true, from + dir * t.a, t.a, glow2) : t.rgb; } else glow2 = glow;
                seen = lerp(other, seen, shown); if (!ours) return seen;
                float3 l, t0; At(end, l, t0); const float3 bright = float3(0.2126, 0.7152, 0.0722);
                return seen + _SeaBeams.SampleLevel(linearClampSampler, near, 0).rgb * min(dot(lerp(glow2, glow, shown), bright) / max(dot(l, bright), 1e-5), 1.5);
            }
            float4 _GlowZone; // y: metres of clear water before our fog starts
            float _SeaPicture; // 1 = nothing is traced: what the water mirrors is looked for in the picture
            // What a mirrored or bent ray meets in this picture. a = share that finds nothing there. under: the ray runs through water.
            float4 FromPicture(float3 from, float3 dir, bool under)
            {
                float reach = under ? 30 : 150; float4 q = mul(UNITY_MATRIX_VP, float4(from, 1)); float3 a = float3(ComputeScreenPos(q).xy, q.w); q = mul(UNITY_MATRIX_VP, float4(dir, 0)); float3 b = float3(ComputeScreenPos(q).xy, q.w), c;
                float last = 0, s = 0; bool hit = false; float2 at = 0;
                [loop] for (int k = 1; k <= 14; k++)
                {
                    s = reach * (k / 14.0) * (k / 14.0); c = a + b * s; at = c.xy / c.z; if (c.z < _ProjectionParams.y || any(at != saturate(at))) break;
                    if (Eye(at) < c.z) { hit = true; break; } last = s;
                }
                if (!hit) return float4(0, 0, 0, 1);
                float lo = last, hi = s; [loop] for (int j = 0; j < 6; j++) { float m = (lo + hi) * 0.5; c = a + b * m; at = c.xy / c.z; if (Eye(at) < c.z) hi = m; else lo = m; }
                c = a + b * hi; at = saturate(c.xy / c.z); float2 rim = min(at, 1 - at);
                float share = saturate(2 - abs(Eye(at) - c.z) / (0.15 + 0.03 * c.z)) * saturate(min(rim.x, rim.y) * 12) * saturate(3 - 3 * hi / reach); // not behind something else, and fading out towards the edge of the picture
                float3 seen = tex2Dlod(_RefractionTexture, float4(at, 0, 0)).rgb, glow; if (_SeaLook.z > 0) seen = Rewater(max(seen - _SeaBeams.SampleLevel(linearClampSampler, at, 0).rgb, 0), false, from + dir * hi, under ? hi : 0, glow);
                return float4(seen * share, 1 - share);
            }
            // In rough water the mirrored view often ends at the next wave, not in the sky. a = how surely it does.
            float4 NextWave(float3 from, float3 r, float far, float3 water)
            {
                float top = _SeaMore.x + _SeaTrue.w, reach = r.y > 0 ? min((top - from.y) / max(r.y, 1e-3), 60 * _SeaTrue.w) : 60 * _SeaTrue.w, fade = saturate(2 - far / 150); if (reach <= 0.3 || fade <= 0) return 0;
                float before = 0; [loop] for (int k = 1; k <= 8; k++)
                {
                    float s = 0.25 + far * 0.004 + reach * (k / 8.0) * (k / 8.0); float3 q = from + r * s; float wide = max(0.15, max(far * 0.012, s * 0.06)), under = _SeaMore.x + SeaShift(q.xz, wide).y - q.y; if (under <= 0) { before = s; continue; }
                    float2 slope = 0; [unroll] for (int i = 0; i < 4; i++) slope += _SeaSlope.SampleLevel(trilinearRepeatSampler, float3(q.xz / _SeaSizes[i], i), max(0, log2(wide * 256 / _SeaSizes[i]))).xy;
                    float3 n = normalize(float3(-slope.x, 1, -slope.y)), up = reflect(r, n); up.y = abs(up.y); float mirrored = 0.02 + 0.98 * pow(saturate(1 - abs(dot(n, r))), 5);
                    return float4(lerp(water, Sky(normalize(up), 0.2), mirrored), saturate(under / (0.03 + 0.015 * s)) * fade);
                }
                return 0;
            }

            // How much of the sun reaches a place on the sea past land, bases and ships, from the maps of the fog above the water (AirFog.Shades): how far up towards the sun the first thing stands, 3 km wide in points of 6 m and 256 m wide in points of 0.5 m.
            // The sun is a disc, so the farther away a thing stands, the softer its edge: first how far that is, then as wide a circle of points.
            StructuredBuffer<float> _AirShade; float4 _SunU, _SunV, _SunW, _SunMaps, _SunMid;
            float SunPast(float2 q, float up, int l, float metre, float turn)
            {
                int n = (int)_SunMaps.z; float far = 0, sum = 0; float2 side; sincos(turn * 6.2831853, side.y, side.x);
                [unroll] for (int i = 0; i < 4; i++) { int2 c = floor(q + side * (l ? 9 : 1.5)); side = float2(-side.y, side.x); uint2 a = uint2(c) & (n - 1); far = max(far, _AirShade[l * n * n + a.x + a.y * n] - up); }
                float wide = clamp(far * 0.007, metre * 0.8, 9) / metre;
                [unroll] for (int k = 0; k < 8; k++) { float r = sqrt((k + 0.5) / 8), w = turn * 6.2831853 + k * 2.3999632; int2 c = floor(q + float2(cos(w), sin(w)) * (r * wide)); uint2 a = uint2(c) & (n - 1); sum += saturate(1 - (_AirShade[l * n * n + a.x + a.y * n] - up) / (metre * 2)); }
                return sum / 8;
            }
            float SunOver(float3 p, float3 sunAt, float2 spot)
            {
                if (_SunMaps.w <= 0) return 1; float same = saturate((dot(sunAt, _SunW.xyz) - 0.99) * 200); if (same <= 0) return 1; // the maps look towards another light
                float turn = frac(52.9829189 * frac(dot(floor(spot), float2(0.06711056, 0.00583715)))), up = dot(p, _SunW.xyz), n = _SunMaps.z * 0.5, seen = 1; float2 at = float2(dot(p, _SunU.xyz), dot(p, _SunV.xyz)), q = at / _SunMaps.y, off = abs(q - _SunMid.zw) / n; float near = saturate((1 - max(off.x, off.y)) * 8);
                if (near > 0) seen = SunPast(q, up, 1, _SunMaps.y, turn);
                if (near < 1) { q = at / _SunMaps.x; off = abs(q - _SunMid.xy) / n; float sure = saturate((1 - max(off.x, off.y)) * 8); seen = lerp(sure > 0 ? lerp(1, SunPast(q, up, 0, _SunMaps.x, turn), sure) : 1, seen, near); }
                return lerp(1, seen, same);
            }
            Texture2D _SeaPlaced; float _SeaFirst; // the nearest water in each point of this frame's picture, from pass 1; 1 = there is one
            float4 Frag(V i, bool front : SV_IsFrontFace) : SV_Target
            {
                // Waves behind waves: the patches come in any order, so most hidden water would be worked out in full and then painted over.
                if (_SeaFirst > 0) { float4 near = _SeaPlaced.GatherRed(linearClampSampler, i.screen.xy / i.screen.w); if (all(near > 0) && i.screen.z > max(max(near.x, near.y), max(near.z, near.w)) * 1.05 + 0.5) discard; }
                float hull = Hull(i.world); clip(hull - _SeaInset); if (Walled(i.world, hull, i.screen.z, Eye(i.screen.xy / i.screen.w))) discard; float4 level = 0; // the water at the horizon, and how much of it this point shows
                float3 eye = _WorldSpaceCameraPos - i.world; float far = length(eye); eye /= far;
                SeaSkin s = SeaAt(i.still); float shade = min(CloudShade(i.world) / max(_SkyShare, 0.1), 4); float3 n = s.normal, sunAt = -_UweFogWsLightDirection, sun = _UweFogLightColor.rgb * (shade * SunOver(i.world, sunAt, i.screen.xy / i.screen.w * _ScreenParams.xy));
                bool above = _WorldSpaceCameraPos.y > _SeaMore.x + _SeaMore.y && dot(eye, n) > -0.2 || eye.y > 0;
                float over = LensAbove(_WorldSpaceCameraPos - eye * (far * _ProjectionParams.y / i.screen.z)); if (over != 0) above = over > 0; // half in the water, half out
                float rough = max(s.rough, 0.0008), a2 = 2 * rough;
                float2 uv = i.screen.xy / i.screen.w; float z = i.screen.z, behind = Eye(uv);
                float4 mirror = float4(0, 0, 0, 1);                      // light; share that comes from the sky or the open water
                if (_SeaMirrorUse.x > 0) mirror = Traced(i.world, 0);
                float3 c, alone = 0;
                if (above)
                {
                    float nv = dot(n, eye); if (nv < 0.02) { n = normalize(n + eye * (0.02 - nv)); nv = 0.02; }
                    float3 r = reflect(-eye, n), first = r; r.y = abs(r.y); r = normalize(r);
                    // Rough water mirrors less at flat angles, because nothing is seen edge-on for long (Bruneton).
                    float sigma = sqrt(rough), f0 = (kDense - 1) * (kDense - 1) / ((kDense + 1) * (kDense + 1)), fresnel = f0 + (1 - f0) * pow(saturate(1 - nv), 5 * exp(-2.69 * sigma)) / (1 + 22.7 * pow(sigma, 1.5));
                    [branch] if (_SeaPicture > 0) mirror = FromPicture(i.world, r, false);
                    float3 seen = AirMirror(Sky(r, sigma), i.world - _WorldSpaceCameraPos, r, 1e6, 1);
                    // A thing mirrored far away stands in the picture right above the water, so its distance is there too.
                    if (_AirHaze.z + _AirRain.x + _AirBankSize.y + _AirBankSize.w > 0 && _AirOn.x > 0 && mirror.a < 1)
                    {
                        float3 from = i.world - _WorldSpaceCameraPos; float len = min(Eye(saturate(On(_WorldSpaceCameraPos + r * 5000))) - z, 2000);
                        mirror = lerp(mirror, float4(0, 0, 0, 1), LandEnds(from + r * max(len, 0))); mirror.rgb = AirMirror(mirror.rgb, from, r, len, 1 - mirror.a); // land that has melted into the sky stood there as a dark mirror image
                    }
                    seen = mirror.rgb + mirror.a * seen;
                    // What lies below, shifted by the waves. Only by them: what a flat sea would shift as well is left out, because it lies outside the picture too often.
                    // Never something that stands in front of the water.
                    float deep = clamp(behind - z, 0, 6); float2 to = uv + (On(i.world + refract(-eye, n, 1 / kAbove) * deep) - On(i.world + refract(-eye, float3(0, 1, 0), 1 / kAbove) * deep)) * 0.7;
                    to = lerp(uv, to, saturate(min(min(to.x, 1 - to.x), min(to.y, 1 - to.y)) * 20)); float2 use_ = Eye(to) < z ? uv : to;
                    float3 below = tex2Dlod(_RefractionTexture, float4(use_, 0, 0)).rgb; float shown = 0;
                    if (_SeaTrue.x > 0 && far < 200) { float3 plain = below; below = Bent(i.world, refract(-eye, n, 1 / kAbove), z, -eye * (far * min(max(Eye(use_), z) / z, 1e3)), use_, below, shown); below = lerp(below, plain, smoothstep(130, 200, far)); } // farther out nobody can tell
                    below *= lerp(1, clamp(shade, 0.35, 1.6), 0.6); // the shadow of a cloud on the water
                    // Bubbles just below the surface throw the light back before the water has taken more than its red.
                    [branch] if (_OwnFoam == 1 && s.bubbles > 0.01) { float milk = 1 - exp(-1.1 * _FoamSet.z * _SeaMore.w * s.bubbles); below = lerp(below, (sun * (0.4 * saturate(sunAt.y)) + Sky(float3(0, 1, 0), 1e3) * 0.6) * float3(0.30, 0.62, 0.60), milk * 0.7); }
                    if (_SeaTrue.z > 0) { float4 wave = NextWave(i.world, first, far, below); seen = lerp(seen, wave.rgb, wave.a); if (_SeaLook.w == 11) shown = wave.a; }
                    c = lerp(below, seen, fresnel);
                    alone = _SeaLook.w == 1 ? below : _SeaLook.w == 2 ? Sky(r, sigma) : _SeaLook.w == 3 ? mirror.rgb : _SeaLook.w == 4 ? mirror.a : _SeaLook.w == 5 ? fresnel : _SeaLook.w == 6 ? n * 0.5 + 0.5 : _SeaLook.w == 7 ? rough * 10 : _SeaLook.w >= 10 ? shown : 0;
                    float3 h = normalize(eye + sunAt); float nl = saturate(dot(n, sunAt));
                    c += sun * (_SeaLook.x * nl * Glitter(n, h, a2 + 0.0004) * (0.02 + 0.98 * pow(1 - saturate(dot(eye, h)), 5)) / (4 * max(nv, 0.1)) * 3.14159265);
                    // Light through the crests: strongest when looking towards the sun at a wave's thin top.
                    float crest = saturate((i.world.y - _SeaMore.x) * 1.2 + 0.15), against = pow(saturate(dot(-eye, sunAt)), 4), side = 0.5 - 0.5 * dot(sunAt, n);
                    c += _BackLightTint.rgb * sun * (_SeaLook.y * (1 - fresnel) * (crest * against * side * side * side * 12 + crest * nv * nv * 0.05));
                }
                else
                {
                    n = -n; float nv = dot(n, eye); if (nv < 0.02) { n = normalize(n + eye * (0.02 - nv)); nv = 0.02; }
                    float3 r = reflect(-eye, n); r.y = -abs(r.y); r = normalize(r);
                    // From water into air: past 48.6 degrees nothing gets out. Unseen small waves make that edge soft.
                    float sin2 = kBelow * kBelow * (1 - nv * nv), soft = 0.02 + 3 * sqrt(rough), cosT = sqrt(max(1 - sin2, 0));
                    float rs = (kBelow * nv - cosT) / (kBelow * nv + cosT), rp = (nv - kBelow * cosT) / (nv + kBelow * cosT), fresnel = lerp(saturate(0.5 * (rs * rs + rp * rp)), 1, smoothstep(1 - soft, 1 + soft, sin2));
                    float3 t = sin2 < 0.999 ? refract(-eye, n, kBelow) : normalize(float3(-eye.x, 0.02, -eye.z)); t.y = max(t.y, 0.01); t = normalize(t);
                    // The traced picture holds whichever of the two is the stronger here.
                    bool mirrored = fresnel > 0.5; float4 inside = mirrored ? mirror : float4(0, 0, 0, 1), outside = mirrored ? float4(0, 0, 0, 1) : mirror;
                    if (_SeaTrue.y > 0 && _SeaMirrorUse.x > 0) { inside = mirror; outside = Traced(i.world, 1); } // or both have a ray of their own
                    [branch] if (_SeaPicture > 0) { inside = FromPicture(i.world, r, true); outside = FromPicture(i.world, t, false); }
                    float3 sky = Sky(t, sqrt(rough) * 1.5) + sun * (_SeaLook.x * 0.4 * exp((dot(t, sunAt) - 1) / (0.0012 + 2 * rough)));
                    float3 open = WaterFar(r), beams = 0;
                    if (_SeaLook.z > 0)
                    {
                        // That is the water from the camera on, far down below the seabed for a steep mirror. What is really mirrored is the bright water just under the surface: the glow our fog adds along the last half of the way to it.
                        // Only from where the fog starts: lit things throw light into the clear water before it, which takes nothing, and divided by the little taken just behind it stood as a bright edge in steps.
                        float3 l1, t1, l2, t2, lamps; Even(-eye * far * clamp(_GlowZone.y / far, 0.5, 0.98), l1, t1, lamps); Even(-eye * far * 0.98, l2, t2, lamps); float3 took = t1 - t2; open = lerp(open, min(max(l2 - l1, 0) / max(took, 1e-3), 4) * 0.8, saturate(took * 25));
                        // Towards the horizon the mirror is so flat that it shows the same far water that stands right below the horizon. Anything else draws a line there.
                        // Looked up a little below it: above it the fog's totals go on past the surface, into the air, and come out too blue.
                        float3 l4, t4; Even(normalize(float3(-eye.x, -0.004, -eye.z)) * 5000, l4, t4, lamps); level = float4(l4, smoothstep(0.14, 0.01, abs(eye.y)) * smoothstep(40, 160, far));
                        // A little steeper it still mirrors the water that lies beyond this place, not the water here: near the edge of a green biome that is blue (KI-36).
                        float3 l5, t5; Even(normalize(float3(-eye.x, -0.004, -eye.z)) * far, l5, t5, lamps); open = lerp(open, max(l4 - l5, 0) / max(t5, 0.03), smoothstep(0.35, 0.08, abs(eye.y)));
                        // Beams of lamps go on in the mirror, or the cone ends at the horizon in a straight edge (KI-98). With the eye just below the surface, the mirrored way looks the same from the eye as from the surface, so the grid knows its light: what comes behind the length of the way to the surface.
                        // Deeper, the two ways lie too far apart; there the beam itself stands before the surface.
                        float close = smoothstep(3, 1, _SeaMore.x + _SeaMore.y - _WorldSpaceCameraPos.y); // below the wave, not below the still sea
                        [branch] if (close > 0) { float3 l6, t6, a6, l7, t7, a7; Even(r * far, l6, t6, a6); Even(r * 5000, l7, t7, a7); a7 = max(a7 - a6, 0) * close; beams = a7 / max(t6, 0.03); level.rgb += a7; }
                    }
                    c = lerp((outside.rgb + outside.a * sky) * _UnderWaterSkyBrightness, max(lerp(open, inside.rgb + inside.a * open + beams, _PhoticMirrored), 0), fresnel);
                    [branch] if (_SeaLook.w > 0) { float3 l8 = 0, t8, a8; if (_SeaLook.w == 6) Even(-eye * far, l8, t8, a8); alone = _SeaLook.w == 1 ? inside.a * open * fresnel : _SeaLook.w == 2 ? (outside.rgb + outside.a * sky) * (_UnderWaterSkyBrightness * (1 - fresnel)) : _SeaLook.w == 3 ? inside.rgb * fresnel : _SeaLook.w == 4 ? level.rgb * level.a : _SeaLook.w == 5 ? fresnel : l8; }
                }

                // Foam: where waves have folded over, and where the water touches something.
                float edge = saturate(1 - hull / max(_FoamDistance, 0.1)), shallow = above ? saturate(1 - (behind - z) * max(eye.y, 0.15) / 0.12) : 0;
                float touch = (edge * 0.35 + shallow * 0.3) * (saturate(1 - far / 150) * s.open), foam = saturate((s.fresh + s.old + s.worn) * _SeaMore.w) + touch;
                float2 drift = i.still - _FrothAt.xy, driftX = ddx(drift), driftY = ddy(drift); // its pattern drifts along with it
                [branch] if (_OwnFoam == 1)
                {
                    FoamSkin f = FoamAt(drift, driftX, driftY, s.fresh * _SeaMore.w + touch, s.old * _SeaMore.w, s.worn * _SeaMore.w, sunAt);
                    [branch] if (f.cover > 0.004)
                    {
                        float3 white = f.look * (sun * (saturate(dot(n, sunAt) * 0.6 + 0.3 + f.relief) * 0.75) + Sky(float3(0, 1, 0), 1e3) * (0.9 + 0.7 * f.relief));
                        c = lerp(c, above ? white : white * 0.45, f.cover * (above ? 1 : 0.85)); // from below: light that seeps through
                    }
                }
                else if (foam > 0.01)
                {
                    float pixel = sqrt(length(driftX) * length(driftY)); float2 at = drift * _FoamScale * 0.05; float mask = tex2Dlod(_FoamMaskTexture, float4(at * 2, 0, log2(max(pixel * _FoamScale * 0.1 * 1024, 1)))).r;
                    float look = dot(tex2Dlod(_FoamTexture, float4(at, 0, log2(max(pixel * _FoamScale * 0.05 * 1024, 1)))).rgb, 0.667), cover = lerp(saturate(foam * 0.8), smoothstep(mask - 0.12, mask + 0.12, foam), saturate(1.25 - far / 200)) * look;
                    float3 lit = look * (sun * saturate(dot(n, sunAt) * 0.6 + 0.3) * 0.7 + Sky(float3(0, 1, 0), 1e3) * 0.9);
                    c = lerp(c, above ? lit : lit * 0.25, saturate(cover) * (above ? 0.85 : 0.4));
                }

                if (_SeaLook.w == 8) alone = s.fresh + s.old + s.worn; if (_SeaLook.w == 9) alone = (i.world.y - _SeaMore.x) + 0.5;
                if (_SeaLook.w > 0) return float4(alone, 1);
                if (above && _AirOn.x > 0) c = InAir(c, -eye * far, false); else if (above) c = lerp(_SkyGlow.w > 0 ? SkyHaze(-eye) : _SkyFogColor.rgb, c, exp(-far * _SkyFogDensity));
                else if (_UweFogEnabled != 0)
                {
                    float3 l, t;
                    if (_SeaLook.z > 0) { float3 lamps; Even(-eye * far, l, t, lamps); level.rgb += lamps; l += lamps + _SeaBeams.SampleLevel(linearClampSampler, uv, 0).rgb; } else GameWater(mul((float3x3)UNITY_MATRIX_V, -eye), far, l, t);
                    c = lerp(c * t + l, level.rgb + (level.a > 0 ? _SeaBeams.SampleLevel(linearClampSampler, uv, 0).rgb : 0), level.a);
                }
                return float4(max(c, 0), 1);
            }
            ENDCG
        }
        // 1: where the surface is, for the rays: distance along the view, normal. Half size; what stands in front of the water hides it.
        // The tag keeps Unity from drawing this pass on the screen as well; only our own command does.
        Pass
        {
            Tags { "LightMode" = "PhoticPlace" }
            Cull Off ZWrite On ZTest LEqual
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            sampler2D _CameraDepthTexture;
            float4 Frag(V i) : SV_Target
            {
                float hull = Hull(i.world), behind = LinearEyeDepth(tex2Dlod(_CameraDepthTexture, float4(i.screen.xy / i.screen.w, 0, 0)).r); clip(hull - _SeaInset); clip(behind - i.screen.z); if (Walled(i.world, hull, i.screen.z, behind)) discard;
                return float4(i.screen.z, SeaAt(i.still).normal);
            }
            ENDCG
        }
        // 2: the edge of the water on the lens, when the camera is half in it. Water climbs up the glass a little there and bends the light away.
        Pass
        {
            Tags { "LightMode" = "PhoticPlace" }
            Cull Off ZWrite Off ZTest Always Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex Whole
            #pragma fragment Frag
            #include "Heavens.hlsl"
            float4 _LensCorner, _LensRight, _LensUp; Texture2D _SkyMap; SamplerState linearClampSampler; // lower left corner of the picture right in front of the lens; thickness of the line in metres
            float4 Whole(uint i : SV_VertexID) : SV_Position { return float4(i == 1 ? 3 : -1, i == 2 ? 3 : -1, 0.5, 1); }
            float4 Frag(float4 at : SV_Position) : SV_Target
            {
                float2 uv = at.xy / _ScreenParams.xy; if (_ProjectionParams.x > 0) uv.y = 1 - uv.y;
                float over = LensAbove(_LensCorner.xyz + _LensRight.xyz * uv.x + _LensUp.xyz * uv.y), x = over / _LensCorner.w; if (over == 0 || abs(x) > 3) return 0;
                float3 sky = _SkyMap.SampleLevel(linearClampSampler, 0.5, 6).rgb; float body = exp(-x * x * 1.2), rim = exp(-(x - 1.3) * (x - 1.3) * 9);
                return float4(sky * (0.12 + 0.75 * rim), saturate(body * 0.8 + rim * 0.45));
            }
            ENDCG
        }
        // 3: spray, thrown up where the sea or a wake has just broken. Every drop follows a formula from its number and the time.
        Pass
        {
            Tags { "LightMode" = "PhoticPlace" }
            Cull Off ZWrite Off ZTest Always Blend One OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex Drops
            #pragma fragment Frag
            #include "Drops.hlsl"
            D Drops(uint v : SV_VertexID, uint n : SV_InstanceID)
            {
                D o = (D)0; o.at = float4(2, 2, 2, 1); float3 own = Hash3(float3(n % 977, n / 977, 3)), eye = _WorldSpaceCameraPos; float life = lerp(0.8, 1.5, own.x), t = _Weather.y / life + own.y, slot = floor(t), age = t - slot;
                float3 r = Hash3(float3(n % 1009, slot % 991, 7 + n / 1009)), r2 = Hash3(float3(slot % 983, n % 1013, 21 + n / 1013)); const float box = 60;
                float2 site = eye.xz + (frac(r.xy - eye.xz / box) - 0.5) * box; float foam = Froth(site).x * 1.3; if (_CapsAt.z > 0) foam += _CapsNear.SampleLevel(trilinearRepeatSampler, site * _CapsAt.z, 1).x;
                float power = saturate((foam - 0.3) * 1.6) * (1 - smoothstep(0.35, 0.5, distance(site, eye.xz) / box)); if (power <= r.z) return o;
                bool mist = own.z < 0.45; float s = age * life; float2 wind = -float2(0.765, 0.644) * (mist ? 2.2 : 1.1);
                float3 p = float3(site.x, _SeaMore.x, site.y) + SeaShift(site, 0.3) + float3((r2.x - 0.5) * 1.2 * s, (mist ? 0.7 * s - 0.4 * s * s : (1.2 + 2.6 * r2.y * power) * s - 4.9 * s * s), (r2.z - 0.5) * 1.2 * s) + float3(wind.x, 0, wind.y) * s;
                if (Sheltered(p)) return o; float size = mist ? lerp(0.25, 1.1, age) : lerp(0.008, 0.025, r2.x * r2.x), cover = mist ? 0.13 * power : 0.85;
                return Place(o, v, p, size, 0, cover * _Weather.z * saturate(age * 8) * (1 - age), mist);
            }
            float4 Frag(D i) : SV_Target { return Colour(i); }
            ENDCG
        }
        // 4: rain
        Pass
        {
            Tags { "LightMode" = "PhoticPlace" }
            Cull Off ZWrite Off ZTest Always Blend One OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex Drops
            #pragma fragment Frag
            #include "Drops.hlsl"
            D Drops(uint v : SV_VertexID, uint n : SV_InstanceID)
            {
                D o = (D)0; o.at = float4(2, 2, 2, 1); float3 r = Hash3(float3(n % 1013, n / 1013, 5)), r2 = Hash3(float3(n / 1009, n % 1009, 11)), eye = _WorldSpaceCameraPos; float box = n % 3 == 0 ? 14 : 44;
                float3 fall = float3(-0.765 * 2.4, -8.5 - 2 * r2.x, -0.644 * 2.4); float3 p = (frac(r + (fall * _Weather.y - eye) / box) - 0.5) * box + eye; if (p.y < _SeaMore.x + _SeaMore.y * 0.5 || Sheltered(p - float3(0, 0.22, 0))) return o; // with its lower half
                float edge = saturate((0.5 - max(abs(p.x - eye.x), max(abs(p.y - eye.y), abs(p.z - eye.z))) / box) * 5);
                return Place(o, v, p, 0.0032, fall * 0.04, 0.75 * edge, false); // as long as an eye or a camera smears it
            }
            float4 Frag(D i) : SV_Target { return Colour(i); }
            ENDCG
        }
    }
}
