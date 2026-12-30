// The sheen of a scaly skin, on top of a creature that is already drawn (Glitter.cs). Scales lie over each other like roof tiles; each is tilted a little differently and slightly curved, so the light runs over them one by one. The skin's bumps, gloss
// and colour come from the game's own textures. Light and shadow come from the traced light of the same point; the lamps only say from where.
Shader "Hidden/Photic/Glitter"
{
    Properties { _MainTex ("", 2D) = "white" {} _BumpMap ("", 2D) = "bump" {} _SpecTex ("", 2D) = "white" {} }
    SubShader
    {
        Cull Back ZWrite Off ZTest Always Blend One One ColorMask RGB
        Pass
        {
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"
            sampler2D _MainTex, _BumpMap, _SpecTex; Texture2D _CameraDepthTexture; Texture2D<float4> _PhoticSurface, _PhoticLight; float4 _PhoticSize; float _PhoticStep;
            float4 _Scales;   // how many across the texture, along both sides; how far they tilt; how strong the skin's own bumps are
            float4 _Shimmer;  // strength, colour, where in the rainbow it starts, 1 = pale skin (teeth, belly) stays as it is
            float4 _Skip[5];  // places on the texture without scales, such as eyes and fins: middle, size along both sides
            float4 _Fine;     // pixels a scale needs to show by itself, 1 = the traced light holds all light, how clearly single scales show
            float4 _From[5], _Bright[5]; float _Lights; // towards a lamp: place and reach, or direction and 0; its light. The first is the sun

            float3 _Tail;     // the way to the tail in the world
            static const float Wide = 0.78; // half a scale's width, in rows: more than half, so they overlap

            struct In { float4 vertex : POSITION; float3 normal : NORMAL; float4 tangent : TANGENT; float2 uv : TEXCOORD0; };
            struct V { float4 at : SV_Position; float2 uv : TEXCOORD0; float3 world : TEXCOORD1, n : TEXCOORD2, t : TEXCOORD3, b : TEXCOORD4; float far : TEXCOORD5; };
            V Vert(In i)
            {
                V o; o.at = UnityObjectToClipPos(i.vertex.xyz); o.uv = i.uv; o.world = mul(unity_ObjectToWorld, float4(i.vertex.xyz, 1)).xyz; o.far = -UnityObjectToViewPos(i.vertex.xyz).z;
                o.n = UnityObjectToWorldNormal(i.normal); o.t = UnityObjectToWorldDir(i.tangent.xyz); o.b = cross(o.n, o.t) * i.tangent.w * unity_WorldTransformParams.w; return o;
            }
            float4 Rand4(float2 id) { uint2 q = uint2(int2(id) + 40000); uint4 h = q.x * 1597334673u ^ q.y * uint4(3812015801u, 2798796415u, 1979697957u, 3370838171u); h ^= h >> 15; h *= 2246822519u; h ^= h >> 13; return (h >> 8) / 16777216.0; }
            // The scale a point lies on: its number, and where on it. Of those that reach here, the one nearest the head lies on top. tail: the way to the tail, on the texture.
            float2 Scale(float2 p, float2 tail, out float2 on)
            {
                static const float2 around[7] = { float2(0, 0), float2(1, 0), float2(-1, 0), float2(0.5, 0.8660254), float2(-0.5, 0.8660254), float2(0.5, -0.8660254), float2(-0.5, -0.8660254) };
                const float2 r = float2(1, 1.7320508); float2 a = p - r * (floor(p / r) + 0.5), b = p - r * (floor(p / r - 0.5) + 1), o = dot(a, a) < dot(b, b) ? a : b, middle = p - o; on = o; float best = 1e9;
                [unroll] for (int k = 0; k < 7; k++) { float2 q = o - around[k]; float along = dot(around[k], tail); if (dot(q, q) < Wide * Wide && along < best) { best = along; on = q; middle = p - q; } }
                return round(middle * float2(2, 2 / r.y));
            }
            struct Way { float3 half_, light; };
            // single: 1 = scales show one by one, 0 = too far away for that, only their common sheen is left.
            float3 Shine(float2 p, float2 tail, float3 n, float3 t, float3 b, float3 view, Way w[5], float single)
            {
                float2 on; float4 rand = Rand4(Scale(p, tail, on)); float2 lean = ((rand.xy - 0.5) * 2 * _Scales.z + on * 0.12) * single; float3 m = normalize(n + t * lean.x + b * lean.y), sum = 0;
                [loop] for (int i = 0; i < (int)_Lights; i++) { float h = saturate(dot(m, w[i].half_)); sum += w[i].light * (0.3 * pow(h, 20) + lerp(0.2, 0.6, single) * pow(h, 90)); }
                // Thin layers in the scale colour the light, by the angle it is seen at. Every scale is a little different.
                float turn = _Shimmer.z + rand.z * 0.3 * single + (1 - saturate(dot(m, view))) * 1.1; float3 film = 0.5 + 0.5 * cos(6.2831853 * (turn + float3(0, 0.33, 0.67)));
                return sum * lerp(1, film * 1.6, saturate(_Shimmer.y * 0.55)) * lerp(1, (0.5 + rand.w) * (1 - 0.85 * smoothstep(0.78, 1, length(on) / Wide)), single);
            }
            float4 Frag(V i) : SV_Target
            {
                int2 pixel = i.at.xy; float solid = LinearEyeDepth(_CameraDepthTexture.Load(int3(pixel, 0)).r); if (abs(solid - i.far) > 0.004 * i.far + 0.006) discard;
                float2 p = i.uv * _Scales.xy, px = ddx(p), py = ddy(p); float wide = max(length(px), length(py)) * _Fine.x; // above 1: too small to show
                float level = max(log2(max(wide, 1e-4)), 0); if (level > 3) discard;
                [unroll] for (int k = 0; k < 5; k++) { float2 q = (i.uv - _Skip[k].xy) / max(_Skip[k].zw, 1e-4); if (dot(q, q) < 1) discard; }
                float3 base = tex2D(_MainTex, i.uv).rgb; float4 gloss = tex2D(_SpecTex, i.uv); float3 bump = UnpackNormal(tex2D(_BumpMap, i.uv)); bump.xy *= _Scales.w;
                float3 n0 = normalize(i.n), t = normalize(i.t), b = normalize(i.b), n = normalize(t * bump.x + b * bump.y + n0 * bump.z), view = normalize(_WorldSpaceCameraPos - i.world);
                // Where the light comes from, and how much each lamp gives of it.
                Way w[5]; float all = 0; [unroll] for (int j = 0; j < 5; j++)
                {
                    float3 d = _From[j].w != 0 ? _From[j].xyz - i.world : _From[j].xyz; float dd = dot(d, d), fade = 1; if (_From[j].w != 0) { float x = dd / (_From[j].w * _From[j].w), y = min(x / 2.25, 1); fade = (1 - y * y) * (1 - y * y) / (1 + 25 * x); }
                    d *= rsqrt(max(dd, 1e-8)); w[j].half_ = normalize(d + view); w[j].light = j < (int)_Lights ? _Bright[j].rgb * fade * saturate(dot(d, n0)) : 0; all += max(w[j].light.r, max(w[j].light.g, w[j].light.b));
                }
                if (all <= 1e-6) discard;
                if (_Fine.y > 0)
                {
                    // The traced light around here, of the same surface only.
                    float3 sum = 0; float count = 0; int2 c = pixel / _PhoticStep; [unroll] for (int s = 0; s < 9; s++) { int2 q = clamp(c + int2(s % 3 - 1, s / 3 - 1) * 2, 0, int2(_PhoticSize.xy) - 1); if (abs(_PhoticSurface.Load(int3(q, 0)).x - i.far) > 0.03 * i.far + 0.02) continue; sum += min(_PhoticLight.Load(int3(q, 0)).rgb, 50); count++; }
                    if (count == 0) discard; sum /= count; float have = max(sum.r, max(sum.g, sum.b)); [unroll] for (int j2 = 0; j2 < 5; j2++) w[j2].light = sum * (max(w[j2].light.r, max(w[j2].light.g, w[j2].light.b)) / max(all, have));
                }
                float3 c0 = Shine(p, normalize(float2(dot(t, _Tail), dot(b, _Tail)) + 1e-5), n, t, b, view, w, smoothstep(1.2, 0, level) * _Fine.z);
                float pale = min(base.r, min(base.g, base.b)), shiny = saturate(0.25 + 1.5 * dot(gloss.rgb, 0.333)) * (1 - _Shimmer.w * smoothstep(0.25, 0.5, pale)); float3 tint = lerp(1, base / max(max(base.r, max(base.g, base.b)), 0.02), 0.3);
                return float4(min(c0 * tint * (1.3 * _Shimmer.x * shiny * smoothstep(3, 1, level)), 30), 0);
            }
            ENDCG
        }
    }
}
