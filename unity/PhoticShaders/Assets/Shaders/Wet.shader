// Water on what stands in the air: where waves lapped, on vehicles that came up, and where rain falls (Wet.cs). Changes the game's own surface data before any light is worked out: colour, shine and normals. So lamps, rays and mirror images all see the same wet surface.
// Pass 0 writes the surfaces. Pass 1 draws vehicles into a mask, each with its number.
Shader "Hidden/Photic/Wet"
{
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            Blend 0 DstColor Zero, One Zero
            Blend 1 One Zero
            Blend 2 One Zero
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"
            Texture2D _CameraDepthTexture, _WetShine, _WetNormal; Texture2D<float> _WetWho, _WetRoof; Texture2D<float2> _WetReach; SamplerState linearRepeatSampler;
            float4 _WetEye, _WetCorner, _WetRight, _WetDown;  // from picture to world; eye w: 1 / height of the picture, corner w: how high waves usually reach
            float4 _WetSea;      // height of the still sea, 1 / metres of the map (0 = none), strength, 1 = there is a sea
            float4 _WetRain;     // how soaked the open world is, 1 = it rains now, 1 / metres of the map of roofs, seconds
            float4x4 _WetInto[5]; float4 _WetLow[5], _WetHigh[5]; // into a vehicle's own space, and its box. The fifth is the one the eye is in, which stays dry
            StructuredBuffer<float> _WetAges;
            float4 Vert(uint id : SV_VertexID) : SV_Position { return float4(id == 1 ? 3 : -1, id == 2 ? 3 : -1, 0.5, 1); }

            float Hash(int3 p) { uint3 q = (uint3)(p + 100000) * uint3(1597334673u, 3812015801u, 2798796415u); uint h = q.x ^ q.y ^ q.z; h ^= h >> 15; h *= 2246822519u; h ^= h >> 13; return (h >> 8) / 16777216.0; }
            float Lump(float3 p) // smooth noise, 0 to 1
            {
                int3 c = floor(p); float3 f = p - c; f = f * f * (3 - 2 * f); float4 x = lerp(float4(Hash(c), Hash(c + int3(0, 1, 0)), Hash(c + int3(0, 0, 1)), Hash(c + int3(0, 1, 1))), float4(Hash(c + int3(1, 0, 0)), Hash(c + int3(1, 1, 0)), Hash(c + int3(1, 0, 1)), Hash(c + int3(1, 1, 1))), f.x);
                float2 y = lerp(x.xz, x.yw, f.y); return lerp(y.x, y.y, f.z);
            }
            float Age(int who, float3 share)
            {
                float3 g = saturate(share) * float3(1, 7, 3); int3 a = min((int3)g, int3(0, 6, 2)); float3 f = g - a; float sum = 0;
                [unroll] for (int i = 0; i < 8; i++) { int3 o = int3(i & 1, i >> 1 & 1, i >> 2), c = a + o; float3 w = lerp(1 - f, f, o); sum += _WetAges[who * 64 + c.x + c.y * 2 + c.z * 16] * w.x * w.y * w.z; }
                return sum;
            }
            float Steps(float gloss) { return (gloss > 0.99 ? 128 : max(gloss * 64, 0.5)) + 2; } // how the game stores shine, see ShineColor in Illumination.shader
            struct Out { float4 color : SV_Target0, shine : SV_Target1, normal : SV_Target2; };
            Out Frag(float4 pos : SV_Position)
            {
                int2 p = pos.xy; float raw = _CameraDepthTexture.Load(int3(p, 0)).r; if (raw <= 0) discard;
                float z = LinearEyeDepth(raw); float2 uv = p + 0.5; float3 way = _WetCorner.xyz + _WetRight.xyz * (uv.x * _WetRight.w) + _WetDown.xyz * (uv.y * _WetEye.w), at = _WetEye.xyz + way * z; float high = at.y - _WetSea.x;
                int who = (int)(_WetWho.Load(int3(p, 0)) * 255 + 0.5) - 1; bool rain = _WetRain.x > 0.004; if (high < -4 || who < 0 && !rain && high > _WetCorner.w * 4 + 1.5) discard;
                float4 stored = _WetNormal.Load(int3(p, 0)); if ((uint)(stored.a * 3 + 0.5) & 1) discard; // the game marks what is indoors in the last bits
                if (_WetLow[4].w > 0) { float3 l = mul(_WetInto[4], float4(at, 1)).xyz; if (all(l > _WetLow[4].xyz) && all(l < _WetHigh[4].xyz)) discard; }
                float3 n = normalize(stored.xyz * 2 - 1); float pixel = z * length(_WetDown.xyz) * _WetEye.w, fine = saturate(1.6 - pixel * 14);

                // How high the sea stands here, and how high it reached lately. Beyond the map as high as waves usually do.
                float2 sea = float2(_WetCorner.w, 0), off = abs(at.xz - _WetEye.xz) * _WetSea.y; float out_ = _WetSea.y > 0 ? smoothstep(0.40, 0.47, max(off.x, off.y)) : 1; if (out_ < 1) sea = lerp(_WetReach.SampleLevel(linearRepeatSampler, at.xz * _WetSea.y, 0), sea, out_);
                float soaked = 0, film = 0, run = 0; float3 l = at; if (who >= 0) l = mul(_WetInto[who], float4(at, 1)).xyz; // patterns stick to the vehicle
                float above = _WetSea.w > 0 ? smoothstep(-0.03, 0.01, high - sea.y) : 1, rough = (Lump(l * 2.7) - 0.5) * 0.16 + (Lump(l * 11) - 0.5) * 0.06 * fine; // below the surface nothing is wet: there is water
                if (above <= 0) discard;
                [branch] if (_WetSea.w > 0)
                {
                    float line_ = (who >= 0 ? sea.y : sea.x) + 0.07 + rough - high; soaked = smoothstep(-0.02, 0.05, line_); film = smoothstep(0, 0.1 + 0.4 * max(0, sea.x - sea.y), line_);
                }
                [branch] if (who >= 0)
                {
                    // Water runs off from the top down, faster in some places than in others; a thin film stays and dries in patches.
                    float3 share = (l - _WetLow[who].xyz) / max(_WetHigh[who].xyz - _WetLow[who].xyz, 0.01); float age = Age(who, share), down = 1 - saturate(share.y);
                    [branch] if (age < 31)
                    {
                        float front = (1 + 8 * down) * (0.6 + 0.8 * Lump(l * float3(7, 0.7, 7))), dries = lerp(15, 30, saturate(0.7 * Lump(l * 2.1) + 0.2 * Lump(l * 7) + 0.25 * down - 0.05));
                        run = 1 - smoothstep(front, front + 3, age); float left = 1 - smoothstep(dries - 8, dries, age); soaked = max(soaked, max(run, left)); film = max(film, max(run, 0.7 * left));
                    }
                }
                [branch] if (rain)
                {
                    float open = 1; float2 away = abs(at.xz - _WetEye.xz) * _WetRain.z; float past = smoothstep(0.40, 0.47, max(away.x, away.y)); // a map of the highest thing at every place
                    if (_WetRain.z > 0) open = max(past, smoothstep(-0.6, -0.2, at.y - _WetRoof.SampleLevel(linearRepeatSampler, at.xz * _WetRain.z, 0)));
                    float d = 0.55 * Lump(l * 1.7 + 7), fell = smoothstep(d, d + 0.45, _WetRain.x) * open * saturate(0.45 + 0.8 * n.y); soaked = max(soaked, fell); film = max(film, fell * (0.6 + 0.4 * _WetRain.y));
                }
                soaked *= above; film *= above; if (soaked < 0.004) discard;

                float4 s = _WetShine.Load(int3(p, 0)); float3 own = s.rgb * 50.2655 / Steps(s.a); float most = max(own.r, max(own.g, own.b)), gloss = most < 0.003 ? 0 : s.a;
                float porous = who >= 0 ? 0 : 1 - smoothstep(0.02, 0.15, most), much = _WetSea.z; // sand and rock hardly shine by themselves and drink water; paint and metal do not
                // A film of water levels out the small bumps: the mean of the normals about 2 cm around.
                float3 v = -normalize(way), m = n; float reach = clamp(0.02 / max(pixel, 1e-5), 1, 7); [unroll] for (int i = 0; i < 8; i++)
                {
                    static const float2 round[8] = { float2(1, 0), float2(-1, 0), float2(0, 1), float2(0, -1), float2(0.5, 0.5), float2(-0.5, 0.5), float2(0.5, -0.5), float2(-0.5, -0.5) };
                    int2 q = p + (int2)floor(round[i] * reach + 0.5); float zq = _CameraDepthTexture.Load(int3(q, 0)).r; if (zq <= 0 || abs(LinearEyeDepth(zq) - z) > 0.02 * z + pixel * reach) continue; float3 o = normalize(_WetNormal.Load(int3(q, 0)).xyz * 2 - 1); if (dot(o, n) > 0.4) m += o;
                }
                m = normalize(lerp(n, normalize(m), saturate(0.8 * film * much)));
                [branch] if (run > 0.01 && fine > 0)
                {
                    // Little streams on their way down the hull.
                    float3 q = float3(l.x * 16, l.y * 3.5 + _WetRain.w * 1.3, l.z * 16); float a = Lump(q), dx = Lump(q + float3(0.35, 0, 0)) - a, dz = Lump(q + float3(0, 0, 0.35)) - a;
                    float3 tilt = normalize(_WetInto[who][0].xyz) * dx + normalize(_WetInto[who][2].xyz) * dz; tilt -= m * dot(tilt, m); m = normalize(m - tilt * (0.55 * run * fine * min(much, 1.5)));
                }
                float amount = saturate(film * much), mirror = min(0.02 + 0.98 * pow(saturate(1 - dot(m, v)), 5), 0.6) * max(1, much); gloss = lerp(gloss, max(gloss, lerp(0.92, 0.78, porous)), amount); own += mirror * (1 - saturate(own)) * amount;
                Out o; float dark = pow(lerp(0.9, 0.55, porous), much); o.color = float4(lerp(1, dark, soaked).xxx, 1); // 1: this shine is written as the game's main shader does, which bare ground does not
                o.shine = float4(own * Steps(gloss) / 50.2655, gloss); o.normal = float4(m * 0.5 + 0.5, stored.a); return o;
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
    }
}
