// Dust and bubbles in the water around the camera, drawn right after our fog. Their light comes from the fog's own grid (LightHere in volume.hlsl):
// lamps, sun with shadows and glowing things, at the place of each speck. So dust sparkles in a headlight's beam and is gone in the dark.
Shader "Hidden/Photic/Floating"
{
    CGINCLUDE
    #pragma target 5.0
    #include "UnityCG.cginc"
    #include "BeforeGlass.hlsl"
    Texture3D _LightHere, _SumThrough; SamplerState linearClampSampler; Texture2D _CameraDepthTexture, _Before;
    float4 _VolumeDepth;                    // nearest, farthest, slices, how much wider the grid is
    float4 _Move, _LastX, _LastY, _LastZ;   // the camera the grid was made for: one frame ago
    float4 _Eye, _NowX, _NowY, _NowZ;       // this frame's camera. w of _Eye = 1 when the picture is drawn upside down
    float4 _Screen;                         // size in pixels, pixels per metre at 1 m, height of the water
    float4 _Dust;                           // box, metres kept free in front of the eye, brightness, time
    float4 _Speck;                          // smallest and largest size in metres, number that makes this layer differ, light under which dust gets less than its full strength. Bubbles: w = brightness

    uint Mix(uint a) { a ^= a >> 16; a *= 0x7feb352du; a ^= a >> 15; a *= 0x846ca68bu; return a ^ (a >> 16); }
    float Rand(inout uint s) { s = Mix(s + 0x9e3779b9u); return s * 2.3283064e-10; }
    static const float2 Corners[6] = { float2(-1, -1), float2(1, -1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(-1, 1) };

    // Light at a point given from the camera, after the water between it and the eye. a: 0 inside a base.
    float4 LightAt(float3 p)
    {
        float3 q = p + _Move.xyz; float d = dot(q, _LastZ.xyz);
        if (d < 0.05) return 0;
        float2 uv = (float2(dot(q, _LastX.xyz), dot(q, _LastY.xyz)) / d + float2(_LastX.w, _LastY.w) - 0.5) / _VolumeDepth.w + 0.5;
        if (any(uv < 0) || any(uv > 1)) return 0;
        float k = log(max(d, _VolumeDepth.x) / _VolumeDepth.x) / log(_VolumeDepth.y / _VolumeDepth.x);
        float high = _Eye.y - _Move.y - _Screen.w, kw = k; // from above the sea, see VolumeFog.shader
        if (high > 0) kw = log(max(d * saturate(1 - high / max(-q.y, 1e-3)), _VolumeDepth.x) / _VolumeDepth.x) / log(_VolumeDepth.y / _VolumeDepth.x);
        float3 through = _SumThrough.SampleLevel(linearClampSampler, float3(uv, kw - 0.5 / _VolumeDepth.z), 0).rgb;
        float4 light = _LightHere.SampleLevel(linearClampSampler, float3(uv, min(k, 1 - 0.5 / _VolumeDepth.z) * 0.5), 0); // its second half is for Effects.shader
        return float4(light.rgb * lerp(1, through, saturate(kw * _VolumeDepth.z)), light.a);
    }
    // By day everything is lit; there it should not stand out as much as in the beam of a lamp.
    float3 Calm(float3 c, float k) { return c / (1 + k * max(c.r, max(c.g, c.b))); }
    float4 Clip(float2 uv) { float2 c = uv * 2 - 1; return float4(c.x, _Eye.w > 0 ? -c.y : c.y, 0.5, 1); }
    float2 Seen(float3 p, out float d) { d = dot(p, _NowZ.xyz); return float2(dot(p, _NowX.xyz), dot(p, _NowY.xyz)) / max(d, 1e-4) + float2(_NowX.w, _NowY.w); }
    float Solid(float2 pixel) { return LinearEyeDepth(_CameraDepthTexture.Load(int3(pixel, 0)).r); }
    ENDCG
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        // Dust: every speck follows a formula from its number and the time, in a box that wraps around the camera, so nothing appears or disappears.
        Pass
        {
            Blend One OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            struct V { float4 at : SV_Position; float2 uv : TEXCOORD0; nointerpolation float4 light : TEXCOORD1; nointerpolation float4 shape : TEXCOORD2; float depth : TEXCOORD3; };
            V Vert(uint v : SV_VertexID, uint n : SV_InstanceID)
            {
                V o = (V)0; o.at = float4(2, 2, 2, 1);                    // out of the picture unless something is there to see
                uint s = Mix(n + 1 + (uint)_Speck.z * 100003u);
                float3 home = float3(Rand(s), Rand(s), Rand(s)) * _Dust.x, turn = float3(Rand(s), Rand(s), Rand(s)) * 6.2831853;
                float big = pow(Rand(s), 5), size = lerp(_Speck.x, _Speck.y, big), t = _Dust.w;
                // Slow swirls shared by neighbours, a little wobble of its own, and sinking.
                float3 p = home + float3(sin(t * 0.13 + home.z * 0.9), 0.5 * sin(t * 0.11 + home.x * 0.8), cos(t * 0.12 + home.y * 1.1)) * 0.25 + sin(t * 0.7 + turn) * 0.015 - float3(0, t * 0.012 * (0.5 + big), 0);
                p = (frac((p - _Eye.xyz) / _Dust.x) - 0.5) * _Dust.x;     // from the camera
                float d; float2 uv = Seen(p, d); float far = length(p);
                float edge = saturate((0.5 * _Dust.x - max(abs(p.x), max(abs(p.y), abs(p.z)))) / (0.2 * _Dust.x)), near = saturate((far - _Dust.y) / 0.35);
                if (d < 0.12 || any(abs(uv - 0.5) > 0.55) || edge * near <= 0 || p.y + _Eye.y > _Screen.w - 0.05) return o;
                // Drifting clouds, some thick and some nearly clear, instead of the same amount everywhere.
                float3 w = (p + _Eye.xyz) * 0.55 + t * 0.02; float cloud = saturate(0.5 + 0.55 * (sin(w.x + 1.7 * sin(w.z * 0.6)) * sin(w.y * 1.3 + 1.1 * sin(w.x * 0.7)) + 0.5 * sin(w.z * 1.4 + w.y)));
                edge *= saturate((cloud - Rand(s) * 0.9) * 5 + 0.1);
                float4 light = LightAt(p);
                if (light.a <= 0 || edge <= 0) return o;
                // Silt is a pale brown grey: it takes on the colour of the light only in part.
                light.rgb = lerp(light.rgb, dot(light.rgb, float3(0.3, 0.5, 0.2)), 0.55) * float3(1, 0.93, 0.8);
                // In weak light a speck is no brighter than white dust would be; its extra sparkle comes with the light.
                light.rgb *= 5.5; { float most = max(light.r, max(light.g, light.b)), q = most / (most + _Speck.w + 1e-6); light.rgb *= 0.1 + 0.9 * q * q; }
                // Never smaller than three pixels, with soft edges: a smaller speck becomes fainter instead, or it would look like noise and flicker.
                float wide = 3.8 * d / _Screen.z, drawn = max(size, wide), share = size * size / (drawn * drawn);
                float tumble = 0.55 + 0.45 * sin(t * (0.6 + 1.7 * Rand(s)) + turn.x);  // flakes turn and catch the light
                float a = turn.y + t * 0.15 * (Rand(s) - 0.5), thin = size > wide * 1.5 ? lerp(1, 0.3, Rand(s)) : 1; float2 c = Corners[v];
                float2 q = float2(c.x, c.y * thin); q = float2(q.x * cos(a) - q.y * sin(a), q.x * sin(a) + q.y * cos(a));
                o.uv = c; o.depth = d; o.at = Clip(uv + q * drawn * 0.5 * _Screen.z / d / _Screen.xy);
                o.light = float4(Calm(light.rgb, 0.6) * (_Dust.z * tumble), share * edge * near * light.a);
                o.shape = float4(turn, saturate(size / wide - 1));          // how much of its shape can be made out
                return o;
            }
            float4 Frag(V i) : SV_Target
            {
                float r = length(i.uv), a = atan2(i.uv.y, i.uv.x);
                float ragged = 1 - i.shape.w * (0.25 + 0.14 * sin(a * 2 + i.shape.x) + 0.1 * sin(a * 5 + i.shape.y) + 0.06 * sin(a * 9 + i.shape.z));
                float round3 = saturate(1 - r * r); float cover = lerp(round3 * round3, saturate((ragged - r) * 3.5), i.shape.w) * i.light.a * saturate((Solid(i.at.xy) - i.depth) * 12);
                return float4(i.light.rgb * cover, cover * 0.4 * i.shape.w); // only flakes large enough to see hide what is behind them
            }
            ENDCG
        }
        // Bubbles: balls of air. Up to three quarters of the radius you look through them, as through a lens that makes things small; beyond that the
        // water's inside of the skin mirrors everything (light can't leave water at more than 48.6 degrees), which gives real bubbles their silver rim.
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            struct Bubble { float3 at; float size; float alpha, seed; };
            StructuredBuffer<Bubble> _Bubbles;
            struct V { float4 at : SV_Position; float2 uv : TEXCOORD0; nointerpolation float4 light : TEXCOORD1; nointerpolation float4 middle : TEXCOORD2; float depth : TEXCOORD3; };
            V Vert(uint v : SV_VertexID, uint n : SV_InstanceID)
            {
                V o = (V)0; o.at = float4(2, 2, 2, 1);
                Bubble b = _Bubbles[n]; float3 p = b.at - _Eye.xyz; float d; float2 uv = Seen(p, d);
                if (d < max(0.1, _Dust.y > 1 ? _Dust.y : 0) || b.alpha <= 0 || b.at.y > _Screen.w) return o;
                float4 light = LightAt(p); float t = _Dust.w * 9 + b.seed * 40, wide = 1.6 * d / _Screen.z, drawn = max(b.size, wide);
                // Larger ones are flattened and wobble; small ones are round.
                float soft = saturate(b.size * 14); float2 squash = 1 + soft * float2(0.16 + 0.1 * sin(t), -0.12 + 0.1 * sin(t * 1.27 + 1)); float a = soft * 0.35 * sin(t * 0.71);
                float2 c = Corners[v], q = c * squash; q = float2(q.x * cos(a) - q.y * sin(a), q.x * sin(a) + q.y * cos(a));
                float2 radius = drawn * 0.5 * _Screen.z / d / _Screen.xy;
                o.uv = c; o.at = Clip(uv + q * radius); o.depth = d; o.middle = float4(uv, radius);
                o.light = float4(Calm(light.rgb, 0.8) * _Speck.w, b.alpha * light.a * min(1, b.size * b.size / (drawn * drawn)) * saturate((d - 0.12) * 6)); return o;
            }
            Texture2D _FxBehind; // the picture with the finished glass
            float3 Picture(float2 uv) { uv = saturate(uv); return min(_FxPart.x > 1.5 ? _FxBehind.SampleLevel(linearClampSampler, uv, 0).rgb : _Before.SampleLevel(linearClampSampler, uv, 0).rgb, 20); }
            float4 Frag(V i) : SV_Target
            {
                Split(i.at.xy / _Screen.xy, i.depth); float r = length(i.uv); clip(1 - r);
                float3 n = float3(i.uv, sqrt(max(0, 1 - r * r))); float2 up = normalize(float2(_NowX.y, _NowY.y) * _Screen.xy + 1e-5);
                // Through the middle: the picture behind, made smaller. Towards the rim it bends away faster and faster.
                float bend = 1 + 1.6 * r * r; float3 behind = Picture(i.middle.xy + i.uv * i.middle.zw * bend * 1.5);
                // The mirror shows what lies to the side: far out in the picture, in the direction the skin faces.
                float3 mirror = Picture(i.middle.xy + i.uv * (i.middle.zw * 5 + 0.06));
                float skin = smoothstep(0.68, 0.8, r), faint = 0.03 + 0.2 * r * r;
                float3 c = lerp(behind, mirror * 1.15, max(skin * 0.85, faint));
                float top = saturate(dot(n.xy, up) * 0.5 + 0.5);
                float glint = pow(saturate(dot(n, normalize(float3(up * 0.6 + float2(-0.25, 0), 0.75)))), 140) * 2 + pow(saturate(n.z), 400) * 0.5; // the light above, and a lamp behind you
                c += i.light.rgb * (skin * (0.04 + 0.3 * top * top * top) + 0.01 + glint);
                float cover = saturate((1 - r) * 10) * i.light.a * saturate((Solid(i.at.xy) - i.depth) * 12);
                return float4(c, cover);
            }
            ENDCG
        }
    }
}
