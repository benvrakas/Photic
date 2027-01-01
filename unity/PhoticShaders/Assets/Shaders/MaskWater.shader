// Water on the diver's mask after coming up, and air on it after going under (MaskWater.cs). Water is clear: a drop is a lens that shows the view small and upside down, with a dark upper rim and a glint.
// Drops: pass 0 adds up bulges that flow together (r: bulge, g: the same times the size of the whole drop, ba: times the way from its middle), 2 dries the tracks, 3 lays new track under the running ones, 4 bends the picture by all of it and by the sheet of water that runs off first. Air: pass 1 draws bubbles, 5 bends the picture.
Shader "Hidden/Photic/MaskWater"
{
    Properties { _MainTex ("", 2D) = "black" {} }
    CGINCLUDE
    #pragma target 5.0
    #include "UnityCG.cginc"
    float4 _MaskSet; // width of the picture in halves of its height; seconds since coming up; strength; seed
    float _MaskDry; float3 _MaskLine; // how far a place of the glass is below the water of this picture, in halves of its height: for its x, its y and in the middle
    struct Drop { float2 at; float size, seed; float2 middle; float whole; }; // one bulge of a drop, and the drop. seed: for running drops how wide their track is, 0 for the others
    StructuredBuffer<Drop> _MaskDrops; struct V { float4 pos : SV_Position; float2 uv : TEXCOORD0; nointerpolation float2 own : TEXCOORD1; float2 from : TEXCOORD2; };
    static const float2 Corners[6] = { float2(-1, -1), float2(1, -1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(-1, 1) };
    V Quad(uint v, Drop d, float size) { V o; o.uv = Corners[v]; float2 p = d.at + o.uv * size; o.pos = float4(p.x / _MaskSet.x, p.y * _ProjectionParams.x, 0.5, 1); o.own = float2(d.size, d.seed); o.from = (p - d.middle) / max(d.whole, 1e-4); return o; }
    V Vert(uint v : SV_VertexID, uint n : SV_InstanceID) { Drop d = _MaskDrops[n]; V o = Quad(v, d, d.size); if (d.whole > 0) o.own.y = d.whole; return o; }
    sampler2D _MainTex, _MaskHeight, _MaskTrack, _MaskSmall; float4 _MainTex_TexelSize, _MaskHeight_TexelSize, _MaskTrack_TexelSize;
    float2 Inside(float2 uv) { return 1 - abs(1 - abs(uv)); } // mirrored at the edge
    ENDCG
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            Blend One One
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(V i) : SV_Target { float k = saturate(1 - dot(i.uv, i.uv)); k *= k; return float4(k, k * i.own.y, k * i.from); }
            ENDCG
        }
        Pass
        {
            BlendOp Max Blend One One
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            // A bubble: height, bright skin, cover; large ones are flat.
            float4 Frag(V i) : SV_Target { float2 b = i.uv; b.y *= 1 + 0.35 * saturate(i.own.x / 0.03); b *= 1 + 0.07 * sin(atan2(b.y, b.x) * 2 + i.own.y * 6.3); float rr = dot(b, b); clip(1 - rr); return float4(0, i.own.x * sqrt(1 - rr * 0.98), smoothstep(0.15, 0.85, rr) * smoothstep(1, 0.96, rr) * (0.65 + 0.35 * b.y), saturate((1 - rr) * 6)); }
            ENDCG
        }
        Pass
        {
            BlendOp RevSub Blend One One
            CGPROGRAM
            #pragma vertex All
            #pragma fragment Frag
            float4 All(uint v : SV_VertexID) : SV_Position { return float4(v == 1 ? 3 : -1, v == 2 ? 3 : -1, 0.5, 1); }
            float4 Frag() : SV_Target { return _MaskDry; }
            ENDCG
        }
        Pass
        {
            BlendOp Max Blend One One
            CGPROGRAM
            #pragma vertex Track
            #pragma fragment Frag
            V Track(uint v : SV_VertexID, uint n : SV_InstanceID) { Drop d = _MaskDrops[n]; V o = Quad(v, d, d.seed * 0.9); if (d.seed <= 0) o.pos = float4(2, 2, 2, 1); return o; }
            float4 Frag(V i) : SV_Target { return saturate((1 - dot(i.uv, i.uv)) * 1.5); }
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment Frag
            // Smooth noise without a grid to be seen: slopes at random corners, the place itself pushed about first.
            float2 Way(float2 p) { uint2 n = (uint2)((int2)p + 4096); uint h = n.x * 374761393u + n.y * 668265263u; h = (h ^ (h >> 13)) * 1274126177u; float a = (h ^ (h >> 16)) * (6.2831853 / 4294967296.0); return float2(cos(a), sin(a)); } // whole numbers: the same corner must give the same slope from all sides
            float Noise(float2 p) { p = mul(float2x2(0.80, 0.60, -0.60, 0.80), p) + 0.35 * sin(p.yx * 1.7 + 3); float2 i = floor(p), f = frac(p), u = f * f * f * (f * (f * 6 - 15) + 10); return 0.5 + 0.7 * lerp(lerp(dot(Way(i), f), dot(Way(i + float2(1, 0)), f - float2(1, 0)), u.x), lerp(dot(Way(i + float2(0, 1)), f - float2(0, 1)), dot(Way(i + 1), f - 1), u.x), u.y); }
            // Thin crooked streams, one to a column, some columns dry: they run down and tear into pieces. cells: columns per half height; wide: half their width.
            float Streams(float2 p, float t, float cells, float wide, float seed)
            {
                float c = floor(p.x * cells), k = c * 7.31 + seed, r = Noise(float2(k, 3.7)), y = p.y + t * (0.5 + 0.9 * r); // each at its own speed
                float middle = (r - 0.5) * 0.4 + (Noise(float2(k, y * 1.3)) - 0.5) * 0.75 + (Noise(float2(k + 40, y * 5)) - 0.5) * 0.3, w = wide * lerp(3.4, 1, smoothstep(0.1, 0.8, t)) * (0.5 + 0.9 * Noise(float2(k + 80, y * 6))), d = (p.x * cells - c - 0.5 - middle) / (cells * w); [branch] if (abs(d) >= 1) return 0;
                float dry = 0.5 + t * 0.4 + 1.2 * smoothstep(0.65, 1.05, t) + (Noise(float2(k + 20, 9.1)) - 0.5) * 1.1; return smoothstep(dry, dry + 0.05, Noise(float2(k + 60, y * 1.5)) + (Noise(float2(k + 90, y * 9)) - 0.5) * 0.35) * w * (1 - d * d);
            }
            // The sheet of water: thinner from the top, torn unevenly. It is even, so one sees through it as through a window; only its swollen torn edge and the streams bend the view, in narrow places. x: height, y: 1 where it is.
            float2 Film(float2 p)
            {
                float t = _MaskSet.y, high = p.y * 0.5 + 0.5; p += _MaskSet.w; float thick = 0.95 - t * 1.7 - high * 0.55 - 2 * smoothstep(0.65, 1.05, t) + (Noise(p * float2(1.6, 0.9) + float2(0, t * 0.5)) - 0.5) * 1.1 + (Noise(p * float2(5, 2.2) + float2(0, t * 0.9)) - 0.5) * 0.6 + (Noise(p * float2(17, 9) + float2(0, t)) - 0.5) * 0.16;
                float on = smoothstep(0, 0.07, thick); return float2(on * (0.016 + 0.012 * exp(-max(thick, 0) * 14)) + Streams(p, t, 3.7, 0.018, _MaskSet.w) + Streams(p + float2(0.37, 0), t, 7.3, 0.008, _MaskSet.w + 11), on);
            }
            float4 Frag(v2f_img i) : SV_Target
            {
                float2 uv = i.uv, high = uv; if (_MainTex_TexelSize.y < 0) high.y = 1 - high.y; float2 p = (uv * 2 - 1) * float2(_MaskSet.x, 1), one = float2(1 / _MaskSet.x, 1); float strong = min(_MaskSet.z, 1) * smoothstep(0, -0.03, dot(_MaskLine, float3(p, 1))), film = 0, glint = 0, dark = 0; float2 bend = 0;
                [branch] if (_MaskSet.y < 1.1)
                {
                    const float s = 0.003; float2 here = Film(p), slope = float2(Film(p + float2(s, 0)).x - here.x, Film(p + float2(0, s)).x - here.x) / s; film = here.y; bend = slope * 0.02;
                    float up = (0.55 * (slope.x - slope.y) + 0.63) / sqrt(1 + dot(slope, slope)); glint = smoothstep(0.88, 0.99, up) * smoothstep(0.5, 0.68, Noise(p * float2(38, 26) + float2(0, _MaskSet.y * 2))); dark = 0.2 * smoothstep(0.35, -0.1, up); // slopes that face the light from above, and those that face away
                }
                // A wet track: thin, uneven, no more than a slight bend.
                float2 e = _MaskTrack_TexelSize.xy; float2 track = max(0, float2(tex2D(_MaskTrack, high + float2(e.x, 0)).r, tex2D(_MaskTrack, high + float2(0, e.y)).r)) - max(0, float2(tex2D(_MaskTrack, high - float2(e.x, 0)).r, tex2D(_MaskTrack, high - float2(0, e.y)).r)); bend += track / (4 * e.y) * 0.00035 * (0.6 + 0.8 * Noise(p * 22)) * (1 - film); bend *= min(1, 0.035 / max(length(bend), 1e-4));
                float4 c = tex2D(_MainTex, Inside(uv + bend * strong * one)); [branch] if (glint + dark > 0) c.rgb = c.rgb * (1 - dark * strong) + tex2Dlod(_MaskSmall, float4(Inside(uv + float2(0, 0.42)), 0, 0)).rgb * glint * strong;
                // Dirt on the glass holds the rim of a drop here and there: the outline is pushed about by the place.
                float2 at = high + (float2(Noise(p * 38), Noise(p * 38 + 17)) - 0.5) * 0.006 * one; e = _MaskHeight_TexelSize.xy; float4 f = tex2D(_MaskHeight, at); [branch] if (f.r <= 0.001) return c;
                float bulge = sqrt(f.r), size = f.g / f.r, pixels = size * 0.5 / e.y; float2 q = f.ba / f.r; float edge = 1 - saturate((bulge - 0.32) / 0.42), up = q.y / max(length(q), 0.15); // q: where in the whole drop, so that it is one lens however lumpy; edge: 1 at its outline
                float on = saturate((bulge - 0.32) / max(fwidth(bulge) * 1.5, 0.02) + 0.5) * (1 - film) * strong; q *= 1 + 0.5 * edge * edge;
                float3 lens = tex2Dlod(_MaskSmall, float4(Inside(uv - q * 0.30 * one), 0, 0)).rgb; lens *= 1 - edge * edge * (0.10 + 0.55 * saturate(up)); // light from above does not get through its steep upper rim
                float3 sky = max(tex2Dlod(_MaskSmall, float4(Inside(uv + float2(0, 0.42)), 0, 0)).rgb, max(tex2Dlod(_MaskSmall, float4(0.5, 0.42, 0, 0)).rgb, tex2Dlod(_MaskSmall, float4(0.5, 0.58, 0, 0)).rgb)); float2 g = q - float2(-0.25, 0.40); lens += sky * exp(-dot(g, g) * 70) * 1.3 * saturate(pixels * 0.3 - 0.8);
                c.rgb = lerp(c.rgb, lens, on); return c;
            }
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment Frag
            // A bubble shows the view smaller, upright, and its skin mirrors the brightness above.
            float4 Frag(v2f_img i) : SV_Target
            {
                float2 uv = i.uv, high = uv; if (_MainTex_TexelSize.y < 0) high.y = 1 - high.y; float2 e = _MaskHeight_TexelSize.xy * 1.2; float4 air = tex2D(_MaskHeight, high); [branch] if (air.g <= 0) return tex2D(_MainTex, uv);
                float2 bend = -float2(tex2D(_MaskHeight, high + float2(e.x, 0)).g - tex2D(_MaskHeight, high - float2(e.x, 0)).g, tex2D(_MaskHeight, high + float2(0, e.y)).g - tex2D(_MaskHeight, high - float2(0, e.y)).g) / (4 * e.y); bend *= min(1, 2 / max(length(bend), 1e-3));
                float4 c = tex2D(_MainTex, Inside(uv + bend * float2(1 / _MaskSet.x, 1) * 0.045 * air.a * min(_MaskSet.z, 1))); float3 bright = tex2D(_MainTex, Inside(uv + float2(0, 0.35))).rgb; c.rgb = lerp(c.rgb, max(bright, c.rgb) * 1.7 + 0.06, air.b * 0.85 * saturate(_MaskSet.z)); return c;
            }
            ENDCG
        }
    }
}
