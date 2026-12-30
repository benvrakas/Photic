// Last step before the screen: the player's own brightness and colour settings, then dither.
// Adds noise of at most one brightness step just before the picture is rounded to 8 bits, so smooth gradients show no bands.
// The noise is added in screen brightness. The game adds it to linear light instead, which makes it many steps strong in the dark.
Shader "Hidden/Photic/Dither"
{
    Properties { _MainTex ("", 2D) = "black" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass { CGPROGRAM
            #pragma target 4.0
            #pragma vertex vert_img
            #pragma fragment Frag
            #include "UnityCG.cginc"
            #include "ToneMap.hlsl"
            sampler2D _MainTex; Texture2D _PhoticNoise; float4 _PhoticNoiseAt; // two random offsets into the 64x64 noise
            float4 _PhoticGrade; // contrast, saturation, black level, darker edges
            float4 _PhoticTint;  // colour; w = gamma
            float4 _PhoticDark, _PhoticLight; // colour of the shadows and of the bright parts; w = shadow brightness, vibrance
            float4 _PhoticFilm; // grain, sharpening
            float4 _MainTex_TexelSize;
            float _PhoticDither; // 0 = no noise, 1 = ours, 2 = the original game's: added to linear light, the same for all three colours
            sampler2D _PhoticGain; float _PhoticHdr; // HDR: how much brighter each point may get; 0 = ordinary screen, 1 = from that picture, 2 = worked out here
            float3 ToScreen(float3 c) { return c <= 0.0031308 ? c * 12.92 : 1.055 * pow(max(c, 1e-6), 1 / 2.4) - 0.055; }
            float3 ToLinear(float3 c) { return c <= 0.04045 ? c / 12.92 : pow((max(c, 0) + 0.055) / 1.055, 2.4); }
            float Noise(int2 p) // evenly spread -> triangle shaped, between -1 and 1
            {
                float n = _PhoticNoise.Load(int3(p & 63, 0)).a * 2 - 1;
                return (n < 0 ? -1 : 1) * (1 - sqrt(max(0, 1 - abs(n))));
            }
            // Film grain: soft specks of random size, new every frame. The noise above repeats every 64 pixels, which shows as a grid once it is strong enough to be seen.
            float Speck(int2 p, uint seed) { uint h = (uint)p.x * 1664525u + (uint)p.y * 22695477u + seed; h = (h ^ (h >> 16)) * 2654435769u; h = (h ^ (h >> 15)) * 2246822519u; h ^= h >> 13; return (h & 0xffff) / 65535.0 * 2 - 1; }
            float Specks(float2 p, uint seed) { int2 c = floor(p); float2 f = p - c; f = f * f * (3 - 2 * f); return lerp(lerp(Speck(c, seed), Speck(c + int2(1, 0), seed), f.x), lerp(Speck(c + int2(0, 1), seed), Speck(c + 1, seed), f.x), f.y); }
            float Film(float2 at)
            {
                uint seed = (uint)_PhoticNoiseAt.x + (uint)_PhoticNoiseAt.y * 64 + (uint)_PhoticNoiseAt.z * 4096 + (uint)_PhoticNoiseAt.w * 262144; float size = max(1, _MainTex_TexelSize.w / 1440);
                return Specks(at / (1.5 * size), seed) * 0.8 + Specks(float2(at.x + at.y, at.y - at.x) / (3.7 * size), seed + 77) * 0.45;
            }
            float4 Frag(v2f_img i, float4 at : SV_Position) : SV_Target
            {
                float4 c = tex2D(_MainTex, i.uv);
                if (_PhoticFilm.y > 0)
                {
                    float2 d = _MainTex_TexelSize.xy; float3 a = tex2D(_MainTex, i.uv + float2(d.x, 0)).rgb, b = tex2D(_MainTex, i.uv - float2(d.x, 0)).rgb, e = tex2D(_MainTex, i.uv + float2(0, d.y)).rgb, f = tex2D(_MainTex, i.uv - float2(0, d.y)).rgb;
                    float3 lo = min(c.rgb, min(min(a, b), min(e, f))), hi = max(c.rgb, max(max(a, b), max(e, f)));
                    c.rgb = clamp(c.rgb + (c.rgb - (a + b + e + f) * 0.25) * _PhoticFilm.y * 1.5, lo * 0.85, hi * 1.15); // no bright or dark seams along edges
                }
                float gain = _PhoticHdr > 1.5 ? Gain(c.rgb) : _PhoticHdr > 0.5 ? max(1, tex2D(_PhoticGain, i.uv).r) : 1;
                c.rgb = (_PhoticCurve > 0.5 ? ToneMap(c.rgb) : max(0, c.rgb)) * _PhoticTint.rgb;
                c.rgb = max(0, lerp(dot(c.rgb, float3(0.2126, 0.7152, 0.0722)).xxx, c.rgb, _PhoticGrade.y));
                float most = max(c.r, max(c.g, c.b)), least = min(c.r, min(c.g, c.b)), grey = dot(c.rgb, float3(0.2126, 0.7152, 0.0722));
                c.rgb = max(0, lerp(grey.xxx, c.rgb, 1 + _PhoticLight.w * (1 - (most - least) / max(most, 1e-4)))); // weak colours more than strong ones
                float shine = sqrt(saturate(grey)); c.rgb *= lerp(1, _PhoticDark.rgb, (1 - shine) * (1 - shine)) * lerp(1, _PhoticLight.rgb, shine * shine);
                float3 s = saturate((ToScreen(c.rgb) - _PhoticGrade.z) / (1 - _PhoticGrade.z));
                s = pow(max(s, 1e-6), _PhoticTint.w);
                s += _PhoticDark.w * s * (1 - s) * (1 - s);
                // Contrast above 1 is a line that would cut everything below 'cut' to black, and a dark night was one black patch. Up to twice that it runs into black in a curve instead.
                float cut = 0.5 - 0.5 / max(_PhoticGrade.x, 1e-3); s = saturate(cut > 1e-4 ? (s < 2 * cut ? _PhoticGrade.x * s * s / (4 * cut) : (s - cut) * _PhoticGrade.x) : (s - 0.5) * _PhoticGrade.x + 0.5);
                float2 e = (i.uv - 0.5) * 2;
                s *= saturate(1 - _PhoticGrade.w * smoothstep(0.2, 2, dot(e, e)));
                int2 p = int2(at.xy);
                float3 n = float3(Noise(p + int2(_PhoticNoiseAt.xy)), Noise(p + int2(_PhoticNoiseAt.zw)), Noise(p.yx + int2(_PhoticNoiseAt.wx)));
                if (_PhoticFilm.x > 0) s += Film(at.xy) * _PhoticFilm.x * 0.16 * (0.25 + sqrt(saturate(dot(s, 0.3333))) * (1 - 0.6 * saturate(dot(s, 0.3333)))) * saturate(dot(s, 6));
                if (_PhoticHdr > 0) return float4(ToLinear(max(0, s)) * gain, gain); // rounded later, see HdrOutput.cs
                if (_PhoticDither > 1.5) return float4(max(0, ToLinear(s) + n.x * 2 / 255), c.a);
                return float4(ToLinear(max(0, s + n * _PhoticDither / 255)), c.a);
            }
            ENDCG }
    }
}
