// Stands in for the game's own lamp shader while path tracing. Our picture replaces what the lamps would draw, so they should not cost anything:
// every shape lands outside the picture. The lamps themselves stay on, because glass and other see-through things are still lit by them.
Shader "Hidden/Photic/NoLamps"
{
    CGINCLUDE
    #pragma target 4.5
    #include "UnityCG.cginc"
    float4 Vert(float4 v : POSITION) : SV_Position { return float4(-9, -9, -9, 1); }
    float4 Frag(float4 p : SV_Position) : SV_Target { return 0; }
    ENDCG
    SubShader
    {
        // Unity expects two passes here, with these states: the lamp itself, and one for pictures without HDR.
        Pass { ZWrite Off ZTest Always Cull Off Blend One One CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            ENDCG }
        Pass { ZWrite Off ZTest Always Cull Off Blend One One CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            ENDCG }
    }
}
