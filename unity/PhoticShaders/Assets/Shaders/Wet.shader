// Water on what stands in the air: where waves lapped, on vehicles that came up, and where rain falls (Wet.cs). Changes the game's own surface data before any light is worked out: colour, shine and normals. So lamps, rays and mirror images all see the same wet surface.
// Pass 0 writes the surfaces. Pass 1 draws vehicles into a mask, each with its number. How wet a place is stands in WetHow.hlsl, how that looks in Wet.hlsl; both are shared with the panes (WetGlass.shader).
Shader "Hidden/Photic/Wet"
{
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"
            Texture2D _CameraDepthTexture, _WetColor, _WetShine, _WetNormal; Texture2D<float> _WetWho; float4 _WetRight, _WetDown; // from picture to world, with _WetCorner
            float4 Vert(uint id : SV_VertexID) : SV_Position { return float4(id == 1 ? 3 : -1, id == 2 ? 3 : -1, 0.5, 1); }

            #include "WetHow.hlsl"
            #include "Shine.hlsl"
            struct Out { float4 color : SV_Target0, shine : SV_Target1, normal : SV_Target2; };
            float _WetProbe; // TRIAL(T-162) only to measure, for wet:ground. 1: copies alone, 2: no Dress, 3: bumps not levelled
            Out Frag(float4 pos : SV_Position)
            {
                if (_WetProbe == 1) discard;
                int2 p = pos.xy; float raw = _CameraDepthTexture.Load(int3(p, 0)).r; if (raw <= 0) discard;
                float z = LinearEyeDepth(raw); float2 uv = p + 0.5; float3 way = _WetCorner.xyz + _WetRight.xyz * (uv.x * _WetRight.w) + _WetDown.xyz * (uv.y * _WetEye.w), at = _WetEye.xyz + way * z; float high = at.y - _WetSea.x;
                int who = (int)(_WetWho.Load(int3(p, 0)) * 255 + 0.5) - 1; if (high < -4 || who < 0 && _WetRain.x <= 0.004 && _WetGround.x <= 0.004 && high > _WetCorner.w * 4 + 1.5) discard;
                float4 stored = _WetNormal.Load(int3(p, 0)); if ((uint)(stored.a * 3 + 0.5) & 1) discard; // the game marks what is indoors in the last bits
                if (_WetLow[4].w > 0) { float3 own_ = mul(_WetInto[4], float4(at, 1)).xyz; if (all(own_ > _WetLow[4].xyz) && all(own_ < _WetHigh[4].xyz)) discard; }
                float3 n = normalize(stored.xyz * 2 - 1); float pixel = z * length(_WetDown.xyz) * _WetEye.w; float3 l = at; if (who >= 0) l = mul(_WetInto[who], float4(at, 1)).xyz; // patterns stick to the vehicle

                float gloss; float3 own = UnpackShine(_WetShine.Load(int3(p, 0)), gloss), color = _WetColor.Load(int3(p, 0)).rgb; float most = max(own.r, max(own.g, own.b)); if (most < 0.003) gloss = 0;
                float leaf = who >= 0 ? 0 : smoothstep(1.12, 1.4, color.g / max(max(color.r, color.b), 0.01)); // what is clearly green counts as a plant: nothing in the picture tells it
                float porous = who >= 0 ? 0 : max(1 - smoothstep(0.02, 0.15, most), leaf), much = _WetSea.z; // sand and rock hardly shine by themselves and drink water; paint and metal do not
                Water w; if (!Amount(at, n, who, l, porous, pixel, w)) discard; w.puddle *= 1 - leaf; w.streams *= 1 - leaf; w.soaked *= 1 - 0.55 * leaf; if (_WetProbe == 2) discard; // leaves don't soak, they only shine
                // A film of water levels out the small bumps: the mean of the normals about 2 cm around.
                float3 v = -normalize(way), m = n; float reach = clamp(0.02 / max(pixel, 1e-5), 1, 7); [branch] if (_WetProbe != 3) [unroll] for (int i = 0; i < 4; i++)
                {
                    static const float2 round[4] = { float2(0.9, 0.3), float2(-0.3, 0.9), float2(-0.9, -0.3), float2(0.3, -0.9) };
                    int2 q = p + (int2)floor(round[i] * reach + 0.5); float zq = _CameraDepthTexture.Load(int3(q, 0)).r; if (zq <= 0 || abs(LinearEyeDepth(zq) - z) > 0.02 * z + pixel * reach) continue; float3 o = normalize(_WetNormal.Load(int3(q, 0)).xyz * 2 - 1); if (dot(o, n) > 0.4) m += o;
                }
                m = normalize(lerp(n, normalize(m), saturate(0.8 * w.film * much)));
                float3x3 into = who >= 0 ? float3x3(normalize(_WetInto[who][0].xyz), normalize(_WetInto[who][1].xyz), normalize(_WetInto[who][2].xyz)) : float3x3(1, 0, 0, 0, 1, 0, 0, 0, 1);
                Skin k; k.color = color; k.shine = own; k.gloss = gloss; k.normal = m; Dress(k, w, l, mul(into, n), v, transpose(into), porous, pixel, much, _WetRain.w); if (_WetGround.w <= 0 && porous > 0.5) { k.shine = own; k.gloss = gloss; } // no shine, no rays for mirror images
                Out o; o.color = float4(k.color, 1); // 1: this shine is written as the game's main shader does, which bare ground does not
                o.shine = PackShine(k.shine, k.gloss); o.normal = float4(k.normal * 0.5 + 0.5, stored.a); return o;
            }
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"
            Texture2D _CameraDepthTexture; float _WetNumber;
            struct V { float4 at : SV_Position; float far : TEXCOORD0; };
            V Vert(float4 p : POSITION) { V o; o.at = UnityObjectToClipPos(p.xyz); o.far = -UnityObjectToViewPos(p.xyz).z; return o; }
            float Frag(V i) : SV_Target { float seen = LinearEyeDepth(_CameraDepthTexture.Load(int3(i.at.xy, 0)).r); if (abs(seen - i.far) > 0.002 * i.far + 0.006) discard; return _WetNumber / 255; }
            ENDCG
        }
        // 2: the drops, once.
        Pass
        {
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Frag
            Texture2D _WetDrops; SamplerState trilinearRepeatSampler;
            #include "Wet.hlsl"
            float4 Vert(uint id : SV_VertexID) : SV_Position { return float4(id == 1 ? 3 : -1, id == 2 ? 3 : -1, 0.5, 1); }
            float4 Frag(float4 at : SV_Position) : SV_Target { return PaintDrops(at.xy / 1024); }
            ENDCG
        }
    }
}
