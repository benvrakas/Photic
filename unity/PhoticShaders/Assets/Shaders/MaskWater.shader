// Water on the diver's mask after coming up (MaskWater.cs). Pass 0 draws how thick each drop is; pass 1 bends the picture by the slope of that: every drop is a small lens that shows the view upside down. The film that runs off first is a formula of place and time.
Shader "Hidden/Photic/MaskWater"
{
    Properties { _MainTex ("", 2D) = "black" {} }
    CGINCLUDE
    #pragma target 5.0
    #include "UnityCG.cginc"
    float4 _MaskSet; // width of the picture in halves of its height; seconds since coming up; strength; seed
    ENDCG
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            BlendOp Max Blend One One
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            struct Drop { float2 at; float size, tail, seed; };
            StructuredBuffer<Drop> _MaskDrops; struct V { float4 pos : SV_Position; float2 uv : TEXCOORD0; nointerpolation float3 own : TEXCOORD1; };
            static const float2 Corners[6] = { float2(-1, -1), float2(1, -1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(-1, 1) };
            V Vert(uint v : SV_VertexID, uint n : SV_InstanceID) { Drop d = _MaskDrops[n]; V o; o.uv = Corners[v] * 1.35; if (o.uv.y > 0) o.uv.y += d.tail; float2 p = d.at + o.uv * d.size; o.pos = float4(p.x / _MaskSet.x, p.y * _ProjectionParams.x, 0.5, 1); o.own = float3(d.size, d.tail, d.seed); return o; }
            float4 Frag(V i) : SV_Target
            {
                // Heavier below than above, as a drop hangs on glass; not quite round.
                float2 q = i.uv; float s = i.own.z * 6.283; float small = saturate(i.own.x / 0.02); q.x *= 1 + 0.18 * q.y * small; float a = atan2(q.y, q.x); float r = dot(q, q) * (1 + small * (0.26 * sin(a * 2 + s) + 0.17 * sin(a * 3 + s * 5) + 0.09 * sin(a * 5 + s * 3))), high = saturate(1 - r);
                // The tail: thin, narrower the older it is, and uneven.
                float t = saturate(q.y / max(i.own.y, 0.01)), w = lerp(0.62, 0.16, t) * (0.85 + 0.15 * sin(q.y * 4 + s)); if (q.y > 0 && i.own.y > 0.05) high = max(high, 0.42 * saturate(1 - q.x * q.x / (w * w)) * saturate((1 - t) * 3)); clip(high - 0.001); return i.own.x * high;
            }
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment Frag
            sampler2D _MainTex, _MaskHeight; float4 _MainTex_TexelSize, _MaskHeight_TexelSize;
            // Smooth noise without a grid to be seen: slopes at random corners, the place itself pushed about first.
            float2 Way(float2 p) { float a = frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453) * 6.2831853; return float2(cos(a), sin(a)); }
            float Noise(float2 p) { p = mul(float2x2(0.80, 0.60, -0.60, 0.80), p) + 0.35 * sin(p.yx * 1.7 + 3); float2 i = floor(p), f = frac(p), u = f * f * f * (f * (f * 6 - 15) + 10); return 0.5 + 0.7 * lerp(lerp(dot(Way(i), f), dot(Way(i + float2(1, 0)), f - float2(1, 0)), u.x), lerp(dot(Way(i + float2(0, 1)), f - float2(0, 1)), dot(Way(i + 1), f - 1), u.x), u.y); }
            // Thick at first, thinner from the top, and in the end only a few tongues are left at the bottom.
            float Film(float2 p)
            {
                float t = _MaskSet.y; if (t > 2.6) return 0; p += _MaskSet.w; float streak = Noise(float2(p.x * 3.1, p.y * 0.35 + t * 0.2)) * 0.7 + Noise(float2(p.x * 9, p.y * 0.8 + t * 0.4)) * 0.3, high = (p.y - _MaskSet.w) * 0.5 + 0.5, wet = 1.25 - t * 0.75 - high * 0.75 + (streak - 0.5) * 0.9; wet = smoothstep(0, 0.22, wet);
                float waves = Noise(float2(p.x * 4, p.y * 1.5 + t * 2.2)) * 0.6 + Noise(float2(p.x * 9 + 7, p.y * 2.6 + t * 3.1)) * 0.3 + Noise(float2(p.x * 23, p.y * 6 + t * 4)) * 0.08; return wet * (0.05 + waves * 0.30) * exp(-t * 0.7);
            }
            float4 Frag(v2f_img i) : SV_Target
            {
                float2 uv = i.uv, high = uv; if (_MainTex_TexelSize.y < 0) high.y = 1 - high.y; float2 p = (uv * 2 - 1) * float2(_MaskSet.x, 1), e = _MaskHeight_TexelSize.xy * 1.2; const float s = 0.006;
                float d = tex2D(_MaskHeight, high).r; float2 slope = float2(tex2D(_MaskHeight, high + float2(e.x, 0)).r - tex2D(_MaskHeight, high - float2(e.x, 0)).r, tex2D(_MaskHeight, high + float2(0, e.y)).r - tex2D(_MaskHeight, high - float2(0, e.y)).r) / (4 * e.y);
                float2 film = float2(Film(p + float2(s, 0)) - Film(p - float2(s, 0)), Film(p + float2(0, s)) - Film(p - float2(0, s))) / (2 * s); float on = saturate(d * 400);
                slope = lerp(film, slope, on); slope *= min(1, 2.4 / max(length(slope), 1e-3)); float steep = length(slope); float2 to = uv + slope * _MaskSet.z * float2(1 / _MaskSet.x, 1) * lerp(0.035, 0.055, on);
                to = 1 - abs(1 - abs(to)); float4 c = tex2D(_MainTex, to); // mirrored at the edge
                c.rgb *= 1 - on * 0.35 * smoothstep(1.2, 2.2, steep) + 0.10 * saturate(steep) * saturate(-slope.y) * on; return c;
            }
            ENDCG
        }
    }
}
