// Splashes, spray, trails, foam, dust and smoke: the game's particles with its own formula for their colour (UWE/Particles/UBER), but with the light that is really there.
// Under water every pixel looks up lamps, glowing things and the sun's shadow in the grid of our fog, so a cloud is bright where a beam meets it and dark beside it. Above water: sun, sky and nearby fires.
// EffectLight.cs puts this shader into the game's materials and takes it out again. Which of the game's shader switches a material uses comes as numbers, not as versions of this shader.
Shader "Hidden/Photic/Effects"
{
    Properties
    {
        _MyCullVariable ("", Float) = 2  _SrcBlend ("", Float) = 1  _DstBlend ("", Float) = 1  _SrcBlend2 ("", Float) = 0  _DstBlend2 ("", Float) = 10  _Ztest ("", Float) = 4  _ZOffset ("", Float) = 0
        _Color ("", Color) = (1, 1, 1, 1)  _ColorStrength ("", Vector) = (1, 1, 1, 1)  _Cutoff ("", Float) = 0  _AlphaPow ("", Float) = 1
        _MainTex ("", 2D) = "white" {}  _MainTex_Speed ("", Vector) = (0, 0, 0, 0)  _MainTex2 ("", 2D) = "white" {}  _MainTex2_Speed ("", Vector) = (0, 0, 0, 0)
        _DeformStrength ("", Float) = 0  _DeformMap ("", 2D) = "gray" {}  _DeformMap_Speed ("", Vector) = (0, 0, 0, 0)  _RefractStrength ("", Float) = 0  _RefractMap ("", 2D) = "bump" {}
        _ClipOffset ("", Float) = 0  _ClipFade ("", Float) = 1  _FresnelFade ("", Float) = 1  _FresnelPow ("", Float) = 1  _SurfFade ("", Float) = 1  _SeaLevel ("", Float) = 0  _LocalFloodLevel ("", Float) = 0  _InvFade ("", Float) = 1
        _Scale ("", Vector) = (0, 0, 0, 0)  _Frequency ("", Vector) = (0, 0, 0, 0)  _Speed ("", Vector) = (0, 0, 0, 0)
        _WBOIT_WeightToggle ("", Float) = 0  _WBOIT_WeightSharpness ("", Float) = 0
        _FxA ("", Vector) = (0, 0, 0, 0)  _FxB ("", Vector) = (0, 0, 0, 0)  _FxC ("", Vector) = (0, 0, 0, 0)  _FxTiles ("", Vector) = (1, 1, 0, 0)
    }
    SubShader
    {
        Tags { "IgnoreProjector" = "True" "Queue" = "Transparent+101" "RenderType" = "Transparent" }
        Pass
        {
            Tags { "LightMode" = "Vertex" }
            Blend [_SrcBlend] [_DstBlend], [_SrcBlend2] [_DstBlend2]
            ZWrite Off ZTest [_Ztest] Cull [_MyCullVariable] Offset [_ZOffset], [_ZOffset]
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Effects.hlsl"
            ENDCG
        }
    }
}
