// Drops that fly out of a splash and fall back, in place of the game's pictures of many drops (Flat.cs). Every drop follows a formula from its number and its splash's age: thrown up, then falling as fast as real ones do.
Shader "Hidden/Photic/FlatDrops"
{
    SubShader
    {
        Tags { "IgnoreProjector" = "True" "Queue" = "Transparent+101" "RenderType" = "Transparent" }
        Pass
        {
            Tags { "LightMode" = "Vertex" }
            Blend One One, Zero OneMinusSrcAlpha
            ZWrite Off Cull Off
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"
            #include "EffectLight.hlsl"
            struct Splash { float3 at; float size; float3 go; float age; float life, seed, water, cover; };    // now: middle, size, speed; age and life in seconds, below 0 = a jet; height of the water it falls into
            StructuredBuffer<Splash> _Splashes; sampler2D _CameraDepthTexture; float4 _FlStrong, _DropSet; float _WBOIT_WeightToggle, _WBOIT_WeightSharpness; // drops per splash
            struct V { float4 pos : SV_Position; float2 uv : TEXCOORD0; nointerpolation float4 light : TEXCOORD1; float3 screen : TEXCOORD2; nointerpolation float3 up : TEXCOORD3; nointerpolation float3 at : TEXCOORD4; };
            uint Mix(uint a) { a ^= a >> 16; a *= 0x7feb352du; a ^= a >> 15; a *= 0x846ca68bu; return a ^ (a >> 16); }
            float Rand(inout uint s) { s = Mix(s + 0x9e3779b9u); return s * 2.3283064e-10; }
            static const float2 Corners[6] = { float2(-1, -1), float2(1, -1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(-1, 1) };

            V Vert(uint v : SV_VertexID, uint n : SV_InstanceID)
            {
                V o = (V)0; o.pos = float4(2, 2, 2, 1); uint each = (uint)_DropSet.x; Splash b = _Splashes[n / each]; uint s = Mix(n % each + 1 + asuint(b.seed)); if (b.life == 0) return o; float3 p, go; float t, big, gone = 1, open1 = 0.011; // open1: how long the picture is taken
                if (b.life < 0)
                {
                    // A jet under pressure, from a crack: solid at first, then threads, then drops. -life: how long it flies.
                    float flight = -b.life, start = Rand(s); t = (start + b.age / flight - floor(start + b.age / flight)) * flight; if (t > b.age) return o; float speed = length(b.go), turn = Rand(s) * 6.2831853, wide1 = Rand(s) * Rand(s); float3 way1 = b.go / speed, a1 = normalize(cross(way1, abs(way1.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0))), side = a1 * cos(turn) + cross(way1, a1) * sin(turn);
                    go = b.go * lerp(0.94, 1.04, Rand(s)) + side * speed * (0.008 + 0.06 * wide1); p = b.at + side * b.size * 0.4 * wide1 + go * t - float3(0, 4.905 * t * t, 0); go.y -= 9.81 * t; if (p.y < b.water) return o;
                    float torn = saturate(t / (flight * 0.6)); big = lerp(b.size * lerp(0.25, 0.6, Rand(s)), 0.003 + 0.008 * pow(Rand(s), 3), sqrt(torn)); open1 = lerp(0.05, 0.011, torn);
                }
                else
                {
                    float born = Rand(s) * Rand(s) * b.life * 0.6; t = b.age - born; if (t < 0) return o;
                    // Where the splash was when this drop left it, and how it flies on. High enough to cross the picture it stands for.
                    float turn = Rand(s) * 6.2831853, out1 = sqrt(Rand(s)), high = b.size * lerp(0.15, 1.1, Rand(s)); float3 side = float3(cos(turn), 0, sin(turn));
                    p = b.at - b.go * t + side * (out1 * b.size * 0.35); go = float3(b.go.x, max(b.go.y, 0) * 0.5, b.go.z) + side * (out1 * sqrt(high) * 1.3) + float3(0, sqrt(2 * 9.81 * high), 0);
                    float slow = 1 / (1 + 0.25 * t); p += go * t * slow - float3(0, 4.905 * t * t, 0); go = go * slow - float3(0, 9.81 * t, 0); if (p.y < b.water) return o;
                    big = 0.0022 + 0.0075 * pow(Rand(s), 4) * clamp(b.size * 1.6, 0.6, 3); gone = saturate((b.life * 1.15 - b.age) * 5);
                }
                float3 e = p - _WorldSpaceCameraPos; float4 a = mul(UNITY_MATRIX_VP, float4(p, 1)); if (a.w < 0.12) return o;
                // Never thinner than a pixel and a half: farther ones become fainter instead. As long as they move while a picture is taken.
                float perMetre = abs(UNITY_MATRIX_P._m11) * _ScreenParams.y * 0.5 / a.w, wide = max(big * perMetre * 0.5, 0.75), share = saturate(big * perMetre * 0.5 / wide), reach = wide; float2 way = float2(0, 1);
                float4 q = mul(UNITY_MATRIX_VP, float4(p + go * open1, 1)); if (q.w > 0.1) { float2 d = (q.xy / q.w - a.xy / a.w) * _ScreenParams.xy * 0.5; float l = length(d); if (l > 0.01) { way = d / l; reach = wide + l * 0.5; share *= b.life < 0 ? pow(wide / reach, 0.3) : sqrt(wide / reach); } }
                float2 c = Corners[v]; o.pos = float4(a.xy + (float2(way.y, -way.x) * c.x * wide + way * c.y * reach) / _ScreenParams.xy * 2 * a.w, a.zw); o.uv = c; o.screen = float3(0, 0, a.w); o.at = p;
                float3 upInView = mul((float3x3)UNITY_MATRIX_V, float3(0, 1, 0)); o.up = float3(dot(upInView.xy, float2(way.y, -way.x)), dot(upInView.xy, way), saturate(wide - 1.5));
                float3 light = LightOn(p, e, 0, 0.5, 1, 1); float against = pow(saturate(dot(normalize(e), -_FxSunDir.xyz)), 6); if (p.y > _FxSunFade.w) light += _FxSunColor.rgb * SunInAir(e) * (0.1 + 1.2 * against);
                o.light = float4(light, share * share * gone * b.cover * _FlStrong.x * saturate((a.w - 0.12) * 5)); return o;
            }
            struct Out { float4 none : SV_Target0; float4 sum : SV_Target1; float4 weight : SV_Target2; };
            Out Frag(V i)
            {
                float r2 = dot(i.uv, i.uv); clip(1 - r2); float z = sqrt(1 - r2), high = dot(i.uv, i.up.xy);
                // A drop shows the world upside down: bright sky low in it, the dark ground above, and a point of light. Too small to see that: just pale.
                float inside = lerp(0.35, 1.5, smoothstep(0.5, -0.7, high)) + 5 * pow(saturate(1 - length(i.uv - i.up.xy * 0.45) * 2.4), 3); float3 c = i.light.rgb * lerp(1, inside, i.up.z); float a = lerp(z, lerp(0.55, 0.95, r2) * saturate((1 - r2) * 5), i.up.z) * i.light.a;
                float2 uv = i.pos.xy / _ScreenParams.xy; a = saturate(a * saturate((LinearEyeDepth(tex2Dlod(_CameraDepthTexture, float4(uv, 0, 0)).r) - i.screen.z) * 20)); clip(a - 0.002);
                float3 through; if (_FxOn.x > 0) c = BehindWater(c, i.at, i.at - _WorldSpaceCameraPos, through); float w = 1 + _WBOIT_WeightToggle * (a * clamp(exp2(-i.screen.z * _WBOIT_WeightSharpness * 1.442695), 0.01, 1) - 1);
                Out o; o.none = 0; o.sum = float4(c * (a * w), a); o.weight = float4(w * a, (i.uv * i.up.z * a * 0.01), 0); return o;
            }
            ENDCG
        }
    }
}
