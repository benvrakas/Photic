// The game's terrain shaders once more, without real depth: for ground farther away, so that its textures do not show repeats there either. How it is painted is in Ground.hlsl.
Shader "Hidden/Photic/ReliefFar"
{
    Properties
    {
        _Color ("", Color) = (1,1,1,1) _SpecColor ("", Color) = (1,1,1,1) _MainTex ("", 2D) = "white" {} _BumpMap ("", 2D) = "bump" {} _SIGMap ("", 2D) = "black" {} _EmissionScale ("", Float) = 1 _TriplanarScale ("", Float) = 0.1
        _CapColor ("", Color) = (1,1,1,1) _CapSpecColor ("", Color) = (1,1,1,1) _CapTexture ("", 2D) = "white" {} _CapBumpMap ("", 2D) = "bump" {} _CapSIGMap ("", 2D) = "black" {} _CapEmissionScale ("", Float) = 1
        _SideTexture ("", 2D) = "white" {} _SideBumpMap ("", 2D) = "bump" {} _SideSIGMap ("", 2D) = "black" {} _SideEmissionScale ("", Float) = 1 _CapScale ("", Float) = 0.1 _SideScale ("", Float) = 0.1
        _CapBorderBlendRange ("", Float) = 0.1 _CapBorderBlendOffset ("", Float) = 0 _CapBorderBlendAngle ("", Float) = 1 _TriplanarBlendRange ("", Float) = 2 _InnerBorderBlendRange ("", Float) = 0.5 _InnerBorderBlendOffset ("", Float) = 1
        _BorderTint ("", Color) = (1,1,1,1) _BorderBlendRange ("", Float) = 0.5 _BorderBlendOffset ("", Float) = 0 _Gloss ("", Float) = 0.5 _ZWrite ("", Float) = 0 _ColorMask ("", Float) = 14 _BlendSrcFactor ("", Float) = 5 _BlendDstFactor ("", Float) = 10
        _IsOpaque ("", Float) = 0 _AlphaTestValue ("", Float) = 0 _EnableSIG ("", Float) = 0 _Capped ("", Float) = 0
        _FlowTex ("", 2D) = "white" {} _FlowBumpMap ("", 2D) = "bump" {} _FlowSIG ("", 2D) = "white" {} _FlowMap ("", 2D) = "white" {} _NoiseMap ("", 2D) = "black" {} _FlowAmount ("", Float) = 0.5 _Cycle ("", Float) = 1 _Speed ("", Float) = 0.05 _MaskSpeed ("", Float) = 0.05 _FlowScale ("", Float) = 0.4
    }
    CGINCLUDE
    #pragma target 5.0
    #include "UnityCG.cginc"
    #include "UnityStandardUtils.cginc"
    #include "Varied.hlsl"
    float4 _Vary;
    struct In { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; };
    ENDCG
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry+1" }
        Pass
        {
            Name "DEFERRED" Tags { "LightMode" = "Deferred" }
            Blend [_BlendSrcFactor] [_BlendDstFactor] ZWrite [_ZWrite] ColorMask [_ColorMask]
            CGPROGRAM
            #pragma vertex Place
            #pragma fragment Frag
            #pragma multi_compile __ UNITY_HDR_ON
            #pragma multi_compile __ LIGHTPROBE_SH
            #pragma multi_compile __ LOD_FADE_CROSSFADE
            #pragma multi_compile __ UWE_SIG
            #pragma multi_compile __ ALBEDO_ONLY
            #pragma multi_compile_local __ CAPPED FLOWS
            struct V { float4 at : SV_Position; float4 world : TEXCOORD0; float3 normal : TEXCOORD1; float2 uv : TEXCOORD2; float3 sh : TEXCOORD3; };
            V Place(In v)
            {
                V o; o.world = float4(mul(unity_ObjectToWorld, float4(v.vertex.xyz, 1)).xyz, 0); precise float4 clip = mul(UNITY_MATRIX_VP, float4(o.world.xyz, 1)); o.at = clip; o.normal = UnityObjectToWorldNormal(v.normal); o.uv = v.uv; o.sh = 0;
                #ifdef LIGHTPROBE_SH
                o.sh = SHEvalLinearL2(float4(o.normal, 1));
                #endif
                return o;
            }
            #include "Ground.hlsl"
            ENDCG
        }
        Pass
        {
            Name "ShadowCaster" Tags { "LightMode" = "ShadowCaster" }
            CGPROGRAM
            #pragma vertex Cast
            #pragma fragment Frag
            #pragma multi_compile_shadowcaster
            struct V { V2F_SHADOW_CASTER; };
            V Cast(In v) { V o; TRANSFER_SHADOW_CASTER_NORMALOFFSET(o) return o; }
            float4 Frag(V i) : SV_Target { SHADOW_CASTER_FRAGMENT(i) }
            ENDCG
        }
    }
}
