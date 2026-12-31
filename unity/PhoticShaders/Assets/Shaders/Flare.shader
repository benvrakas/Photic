// Flares in the lens, made from what is really bright in the picture, and dirt on the lens (Flares.cs). Worked out on small pictures; Combine.shader lays the result over the full one.
// A covered source is not in the picture, so it gives no flare. What nears the edge of the screen fades out first, so nothing jumps when it leaves the view.
Shader "Hidden/Photic/Flare"
{
    Properties { _MainTex ("", 2D) = "black" {} }
    CGINCLUDE
        #pragma target 4.0
        #include "UnityCG.cginc"
        Texture2D _MainTex, _Wide, _Before, _Streak, _Star, _Spots; SamplerState sampler_MainTex, linear_clamp_sampler; float4 _MainTex_TexelSize, _Wide_TexelSize;
        float4 _Set, _Go, _Ghost, _GhostTint, _Halo, _StreakTint, _StarTint; float _Aspect;
        struct V { float4 at : SV_POSITION; float2 uv : TEXCOORD0; };
        V Vert(appdata_img v) { V o; o.at = UnityObjectToClipPos(v.vertex); o.uv = v.texcoord; return o; }
        float3 T(Texture2D t, float2 uv) { return t.SampleLevel(linear_clamp_sampler, uv, 0).rgb; }
        float Most(float3 c) { return max(c.r, max(c.g, c.b)); }
        float Hash(float2 p) { float3 q = frac(p.xyx * 0.1031); q += dot(q, q.yzx + 33.33); return frac((q.x + q.y) * q.z); }
        float2 Hash2(float2 p) { float n = Hash(p); return float2(n, Hash(p + n + 7.1)); }
        float Noise(float2 p) { float2 i = floor(p), f = frac(p); f = f * f * (3 - 2 * f); return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), f.x), lerp(Hash(i + float2(0, 1)), Hash(i + 1), f.x), f.y); }
        float Fbm(float2 p) { float s = 0, a = 0.5; for (int i = 0; i < 5; i++) { s += a * Noise(p); p = mul(float2x2(1.6, 1.2, -1.2, 1.6), p) + 3.7; a *= 0.5; } return s; }
    ENDCG
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        // 0: what is brighter than the threshold (_Set.x), at a quarter of the size. _Set.y: exposure
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(V i) : SV_Target
            {
                float2 d = _MainTex_TexelSize.xy; float3 sum = 0; float all = 0;
                for (int k = 0; k < 4; k++)
                {
                    float3 c = max(T(_MainTex, i.uv + d * float2(k & 1 ? 1 : -1, k & 2 ? 1 : -1)), 0) * _Set.y; float m = Most(c); if (!(m < 1e5)) { c = 0; m = 0; }
                    float w = 1 / (1 + m * 0.25); sum += c * w; all += w; // a single glittering point counts for less
                }
                float3 c = sum / all; float m = Most(c), over = max(m - _Set.x, 0); over = over * over / (over + 0.5 * _Set.x + 1e-4); over = 12 * (1 - exp(-over / 12));
                float2 e = saturate(min(i.uv, 1 - i.uv) / float2(0.09, 0.09 * _Aspect)); e = e * e * (3 - 2 * e);
                return float4(c * (over / max(m, 1e-4) * e.x * e.y), 1);
            }
            ENDCG }
        // 1: half the size
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(V i) : SV_Target { float2 d = _MainTex_TexelSize.xy; return float4((T(_MainTex, i.uv + d * float2(-1, -1)) + T(_MainTex, i.uv + d * float2(1, -1)) + T(_MainTex, i.uv + d * float2(-1, 1)) + T(_MainTex, i.uv + d)) * 0.25, 1); }
            ENDCG }
        // 2: only what stands out from its surroundings (_Wide): sun, lamps, glowing things, but no bright sky, sand or surface of the sea. _Set.z: share of the new picture, so that glitter doesn't flicker
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(V i) : SV_Target
            {
                float3 c = T(_MainTex, i.uv), w = 0; for (int k = 0; k < 4; k++) w += T(_Wide, i.uv + _Wide_TexelSize.xy * (float2(k & 1, k >> 1) - 0.5)) * 0.25;
                float m = Most(c); c *= saturate((m - 1.3 * Most(w)) / max(m, 1e-4)); return float4(lerp(T(_Before, i.uv), c, _Set.z), 1);
            }
            ENDCG }
        // 3, 4: the long streak: halved in width only, again and again, and put together again. _Set.x: how far it reaches
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(V i) : SV_Target { float d = _MainTex_TexelSize.x; float3 c = 0; for (int k = -5; k <= 5; k += 2) c += T(_MainTex, i.uv + float2(k * 0.5 * d, 0)); return float4(c / 6, 1); }
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(V i) : SV_Target { float d = _Wide_TexelSize.x * 0.75; return float4(lerp(T(_MainTex, i.uv), T(_Wide, i.uv) * 0.5 + (T(_Wide, i.uv + float2(d, 0)) + T(_Wide, i.uv - float2(d, 0))) * 0.25, _Set.x), 1); }
            ENDCG }
        // 5: one ray of a star, along _Go.xy (in points of this picture); _Go.z: what is left after each step. Rays add up
        Pass { Blend One [_Add] CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(V i) : SV_Target { float2 d = _MainTex_TexelSize.xy * _Go.xy; float3 c = 0; float w = 1, all = 0; for (int k = 0; k < 8; k++) { c += T(_MainTex, i.uv + d * k) * w; all += w; w *= _Go.z; } return float4(c / all * _Go.w, 1); }
            ENDCG }
        // 6: every bright point becomes the shape of the lens's opening, six-sided, a little brighter at its rim. _Set.x: its size
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(V i) : SV_Target
            {
                float3 c = T(_MainTex, i.uv) * 0.6; float all = 0.6;
                for (int r = 1; r <= 5; r++) for (int k = 0; k < r * 6; k++)
                {
                    int side = k / r; float a = side * 1.0471976 + 0.26, b = a + 1.0471976; float2 p = lerp(float2(cos(a), sin(a)), float2(cos(b), sin(b)), (float)(k - side * r) / r) * r / 5; float w = r == 5 ? 1.5 : 0.75; c += T(_MainTex, i.uv + p * _Set.x * float2(1, _Aspect)) * w; all += w;
                }
                c *= 6 / all; return float4(c / (1 + Most(c)), 1); // small and large sources give ghosts of much the same strength
            }
            ENDCG }
        // 7: ghosts (mirror images between the lenses), the ring, streak and star, all in one picture
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float3 Split(float2 uv, float2 mid, float s, float split) { float3 a = float3(s * (1 - split), s, s * (1 + split)); return float3(T(_Spots, mid + uv * a.x).r, T(_Spots, mid + uv * a.y).g, T(_Spots, mid + uv * a.z).b); }
            float4 Frag(V i) : SV_Target
            {
                float2 p = i.uv - 0.5; float3 sum = 0;
                if (_Ghost.x > 0)
                {
                    static const float4 G[9] = { float4(-2.1, 1, 0.55, 0.25), float4(-1.35, 0.5, 0.9, 0.45), float4(-0.85, 0.3, 0.6, 1), float4(-3.4, 1, 0.75, 0.4), float4(-0.55, 0.85, 0.4, 0.3), float4(0.45, 0.35, 0.45, 1), float4(1.7, 0.4, 1, 0.55), float4(-5.2, 0.6, 0.4, 1), float4(2.8, 1, 0.45, 0.6) };
                    static const float W[9] = { 1, 0.5, 0.15, 1.1, 0.06, 0.05, 0.5, 1.3, 0.7 };
                    for (int k = 0; k < 9; k++) { float2 q = p * G[k].x; float edge = saturate(1.15 - 2 * length(q)); sum += Split(p, 0.5, G[k].x, _Ghost.z) * lerp(1, G[k].yzw * 1.4, _GhostTint.a) * (W[k] * edge); }
                    sum *= _Ghost.x * lerp(1, _GhostTint.rgb, _GhostTint.a);
                }
                if (_Halo.x > 0)
                {
                    float2 q = p * float2(_Aspect, 1); float far = length(q); float2 to = -q / max(far, 1e-3); float3 h; [unroll] for (int k = 0; k < 3; k++) h[k] = T(_Spots, i.uv + to * (_Halo.y * (1 + (k - 1) * _Halo.w)) / float2(_Aspect, 1))[k];
                    sum += h * (_Halo.x * smoothstep(0, _Halo.z, far) * smoothstep(1, 0.55, far));
                }
                sum += T(_Streak, i.uv) * _StreakTint.rgb + T(_Star, i.uv) * _StarTint.rgb;
                float m = Most(sum); return float4(sum * (_Set.w * (1 - exp(-m / _Set.w)) / max(m, 1e-4)), 1); // never so much that nothing can be seen any more
            }
            ENDCG }
        // 8: a picture of dirt. _Set.x: 1 worn, 2 smudges, 3 scratches, 4 drops, 5 salt
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 5.0
            float Specks(float2 p, float size, float many) // out of focus grains of dust: pale discs with a clearer rim
            {
                float s = 0; float2 c = floor(p / size); for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++) { float2 g = c + float2(x, y), h = Hash2(g + size * 91); if (Hash(g + 3.3) > many) continue; float r = size * lerp(0.08, 0.42, h.x * h.x), d = length(p - (g + h.yx) * size) / r; s += (smoothstep(1, 0.82, d) * 0.55 + smoothstep(0.3, 0, abs(d - 0.88)) * 0.35) * (0.25 + 0.75 * h.y); }
                return s;
            }
            float Smears(float2 p)
            {
                float2 bend = float2(Fbm(p * 1.3), Fbm(p * 1.3 + 9)) - 0.5; float s = 0;
                for (int k = 0; k < 7; k++) { float2 h = Hash2(k + 0.37), at = float2(h.x * _Aspect, Hash(k + 5.1)); float a = h.y * 6.28, sn = sin(a), cs = cos(a); float2 q = mul(float2x2(cs, sn, -sn, cs), p - at + bend * 0.25); float2 r = float2(0.36, 0.13) * lerp(0.6, 1.3, Hash(k + 2.2)); float in1 = smoothstep(1, 0.25, length(q / r)); s += in1 * (0.6 + 0.4 * Noise(q * float2(7, 90) + k * 7)) * (0.4 + 0.6 * Fbm(q * 11 + k)) * 0.75; }
                return s + smoothstep(0.42, 0.85, Fbm(p * 2.2 + 4)) * 0.3;
            }
            float Lines(float2 p, float many) // straight and gently curved scratches of all lengths
            {
                float s = 0; for (int k = 0; k < (int)many; k++) { float2 h = Hash2(k * 1.31 + 0.7), g = Hash2(k * 2.17 + 4.9); float a = g.x * 6.28, sn = sin(a), cs = cos(a), len = lerp(0.03, 0.45, g.y * g.y * g.y); float2 q = mul(float2x2(cs, sn, -sn, cs), p - float2(h.x * _Aspect, h.y)); q.y += q.x * q.x * (h.x - 0.5) * 1.6; float t = saturate(1 - abs(q.x) / len), wide = lerp(0.0006, 0.0014, h.y); s += smoothstep(wide * 1.7, wide * 0.3, abs(q.y)) * sqrt(t) * (0.35 + 0.65 * Noise(float2(q.x * 60, k))) * lerp(0.25, 1, g.y); }
                return s;
            }
            float Drops(float2 p, float size, float many, float dry) // dry: only the rim is left
            {
                float s = 0; float2 c = floor(p / size); for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++)
                {
                    float2 g = c + float2(x, y), h = Hash2(g + size * 57); if (Hash(g + 8.8) > many * smoothstep(0.3, 0.62, Fbm(g * size * 3.5 + 6))) continue; float2 q = p - (g + Hash2(g + 17.7)) * size; float a = atan2(q.y, q.x), r = size * lerp(0.1, 0.33, h.x) * (1 + 0.1 * sin(a * 2 + h.y * 6) + 0.05 * sin(a * 3 + h.x * 9) + dry * 0.12 * (Noise(float2(a * 4, h.x * 50)) - 0.5)), d = length(q) / r;
                    float wet = smoothstep(1, 0.9, d) * (0.12 + 0.75 * pow(saturate(d), 5) * (0.6 + 0.4 * sin(a + 2.4))) + smoothstep(0.24, 0.1, length(q / r - float2(-0.35, 0.4))) * 0.9, ring = smoothstep(0.14, 0.02, abs(d - 0.93)) * (0.4 + 0.6 * Noise(q * 260 / max(size * 6, 0.3))) + smoothstep(1, 0.6, d) * 0.1; s += lerp(wet, ring, dry) * (0.5 + 0.5 * h.y);
                }
                return s;
            }
            float4 Frag(V i) : SV_Target
            {
                float2 p = i.uv * float2(_Aspect, 1); float s = 0; int kind = (int)_Set.x; float edge = 0.7 + 0.6 * saturate(length((i.uv - 0.5) * 2) * 0.8); // cleaner in the middle, as wiped glass is
                if (kind == 1) s = Specks(p, 0.16, 0.5) * 0.5 + Specks(p + 3, 0.06, 0.45) * 0.45 + Smears(p) * 0.4 + Lines(p, 40) * 0.45;
                else if (kind == 2) s = Smears(p) * 0.95 + Smears(p * 1.4 + 5) * 0.4 + Specks(p, 0.11, 0.2) * 0.25;
                else if (kind == 3) s = Lines(p, 190) * 0.85 + Specks(p, 0.05, 0.3) * 0.2 + Fbm(p * 3) * 0.06;
                else if (kind == 4) s = Drops(p, 0.19, 0.75, 0) + Drops(p + 4, 0.075, 1, 0) * 0.85 + Drops(p + 9, 0.028, 1.1, 0) * 0.7;
                else { float crust = smoothstep(0.48, 0.8, Fbm(p * 3.3 + 2)); s = Drops(p, 0.2, 0.9, 1) * 0.9 + Drops(p + 4, 0.085, 1.1, 1) * 0.8 + crust * (0.12 + 0.75 * smoothstep(0.55, 0.95, Noise(p * 240)) * Noise(p * 60)) + smoothstep(0.965, 1, Noise(p * 330)) * 0.6; }
                return float4(saturate(s * edge).xxx, 1);
            }
            ENDCG }
    }
}
