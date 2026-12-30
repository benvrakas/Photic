// Smoke of big fires, the burning Aurora's most of all: the game's meshes with two moving pictures laid on from three sides (FX/WBOIT-fireball-Triplanar-VertexLit), drawn there at a fixed brightness by day and by night.
// Same shapes, but lit: sun with the ship's and the clouds' shadow, sky, fires nearby, and each billow shades the one behind it. EffectLight.cs puts it into the game's materials and takes it out again.
Shader "Hidden/Photic/Smoke"
{
    Properties
    {
        _MyCullVariable ("", Float) = 2  _Color ("", Color) = (1, 1, 1, 1)  _FragColor ("", Color) = (1, 1, 1, 1)  _LightMin ("", Float) = 0  _ColorStrength ("", Vector) = (1, 1, 1, 1)  _ColorStrengthAtNight ("", Vector) = (1, 1, 1, 1)
        _EmissiveTex ("", 2D) = "white" {}  _EmissUV ("", Vector) = (0.1, 0.1, 0.1, 0)  _ScrollSpeed ("", Vector) = (0.1, 0.1, 0.1, 0.1)  _EmissiveTex2 ("", 2D) = "white" {}  _Emiss2UV ("", Vector) = (0.1, 0.1, 0.1, 0)  _ScrollSpeed2 ("", Vector) = (0.1, 0.1, 0.1, 0.1)
        _DeformMap ("", 2D) = "gray" {}  _DeformUV ("", Vector) = (0.1, 0.1, 0.1, 0)  _DeformStrength ("", Float) = 0.2  _DeformSpeed ("", Vector) = (0.1, 0.1, 0, 0)
        _FresnelFade ("", Float) = 0.5  _FresnelPow ("", Float) = 0.5  _InvFade ("", Float) = 0.5
        _FxB ("", Vector) = (0, 0, 0, 0)
    }
    SubShader
    {
        Tags { "ForceNoShadowCasting" = "True" "IgnoreProjector" = "True" "Queue" = "Transparent+101" "RenderType" = "Transparent" }
        Pass
        {
            Tags { "LightMode" = "Vertex" }
            Blend One One, Zero OneMinusSrcAlpha
            ZWrite Off Cull [_MyCullVariable]
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"
            #include "EffectLight.hlsl"
            sampler2D _EmissiveTex, _EmissiveTex2, _DeformMap, _CameraDepthTexture; float4 _EmissUV, _Emiss2UV, _ScrollSpeed, _ScrollSpeed2, _DeformUV, _DeformSpeed, _Color, _ColorStrength, _FxB;
            float _DeformStrength, _FresnelFade, _FresnelPow, _InvFade, _UWE_EditorTime, _WBOIT_WeightToggle, _WBOIT_WeightSharpness;

            struct In { float4 at : POSITION; float3 normal : NORMAL; float4 color : COLOR; };
            struct V { float4 pos : SV_Position; float4 color : COLOR; float4 screen : TEXCOORD0; float3 at : TEXCOORD1; float3 normal : TEXCOORD2; float3 mine : TEXCOORD3; float3 view : TEXCOORD4; };
            V Vert(In i)
            {
                V o; float4 at = mul(unity_ObjectToWorld, float4(i.at.xyz, 1)); o.at = at.xyz; o.pos = mul(UNITY_MATRIX_VP, at); o.screen = ComputeScreenPos(o.pos); o.screen.z = -mul(UNITY_MATRIX_V, at).z; o.color = i.color;
                o.normal = normalize(mul((float3x3)unity_ObjectToWorld, i.normal)); o.mine = i.normal; o.view = normalize(mul(unity_WorldToObject, float4(_WorldSpaceCameraPos, 1)).xyz - i.at.xyz); return o;
            }
            float4 Three(sampler2D map, float3 u, float3 w) { return tex2D(map, u.yz) * w.x + tex2D(map, u.xz) * w.y + tex2D(map, u.yx) * w.z; }
            float4 Billows(float3 at, float3 w, float3 bend, float t) { return Three(_EmissiveTex, at * _EmissUV.xyz + t * _ScrollSpeed.xyz + bend, w) * Three(_EmissiveTex2, at * _Emiss2UV.xyz * 0.3 + t * _ScrollSpeed2.xyz + bend, w); }

            struct Out { float4 none : SV_Target0; float4 sum : SV_Target1; float4 weight : SV_Target2; };
            Out Frag(V i)
            {
                // ---- The game's colour by day ----
                float t = _UWE_EditorTime + _Time.y, edge = pow(max(abs(dot(normalize(i.view), normalize(i.mine))), 1e-5), _FresnelPow) * _FresnelFade;
                edge *= saturate((LinearEyeDepth(tex2Dlod(_CameraDepthTexture, float4(i.screen.xy / i.screen.w, 0, 0)).r) - i.screen.z) * _InvFade);
                float3 w = i.normal * i.normal; w *= w; w /= max(dot(w, 1), 1e-6); float3 bend = _FxB.y > 0 ? Three(_DeformMap, i.at * _DeformUV.xyz + t * _DeformSpeed.xyz, w).xyz * _DeformStrength : 0;
                float4 b = Billows(i.at, w, bend, t), c = lerp(float4(0.1, 0.1, 0.1, 1 + b.a), _Color * _ColorStrength, saturate(b.a * i.color.a + i.color.a)) * b * i.color * _ColorStrength;
                c.rgb = saturate(c.rgb); c.a = saturate(edge * c.a) * i.color.a; clip(c.a - 0.0005);

                // ---- Our light, and the air in front ----
                float3 p = i.at - _WorldSpaceCameraPos, through = 1;
                if (_FxOn.x > 0)
                {
                    // Thicker towards the sun than here: this is the side away from it.
                    float3 n = normalize(i.normal); n *= dot(n, p) > 0 ? -0.9 : 0.9; float b2 = Billows(i.at - _FxSunDir.xyz * (0.06 / max(_EmissUV.y, 1e-3)), w, bend, t).a, shade = clamp(1 + (b.a - b2) * 2, 0.35, 1.6);
                    c.rgb = BehindWater(c.rgb * LightOn(i.at, p, n, 1 - c.a, shade, 0), i.at, p, through);
                }

                // ---- For the game's way to lay see-through things over each other in any order ----
                Out o; o.none = 0; float k = 1 + _WBOIT_WeightToggle * (c.a * clamp(exp2(-i.screen.z * _WBOIT_WeightSharpness * 1.442695), 0.01, 1) - 1);
                o.sum = float4(c.rgb * (c.a * k), c.a); o.weight = float4(k * c.a, 0, 0, 0); return o;
            }
            ENDCG
        }
    }
}
