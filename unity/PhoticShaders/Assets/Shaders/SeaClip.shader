// How far the hull of a base or vehicle is from the sea's surface, drawn from above. The game's own version (Custom/DistanceField/ClipDistanceField),
// with our waves in place of its one pattern.
Shader "Hidden/Photic/SeaClip"
{
    SubShader
    {
        Tags { "DisableBatching" = "True" }
        Pass
        {
            Cull Back ZWrite Off ZTest Always Blend One One BlendOp Min
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile SHAPE_DISTANCE_FIELD SHAPE_BOX
            #include "UnityCG.cginc"
            #include "Sea.hlsl"
            sampler3D _DistanceFieldTexture; float3 _DistanceFieldMin, _DistanceFieldSizeRcp, _ObjectScale; float _DistanceFieldScale;
            struct V { float4 at : SV_Position; float3 world : TEXCOORD0; };
            V Vert(float4 v : POSITION) { V o; o.world = mul(unity_ObjectToWorld, float4(v.xyz, 1)).xyz; o.at = mul(UNITY_MATRIX_VP, float4(o.world, 1)); return o; }
            float4 Frag(V i) : SV_Target
            {
                float3 p = mul(unity_WorldToObject, float4(i.world.x, _SeaMore.x + SeaShift(i.world.xz, 0.5).y, i.world.z, 1)).xyz;
            #if SHAPE_BOX
                float3 q = (abs(p) - 0.5) * _ObjectScale; float d = length(max(q, 0)) + min(0, max(q.x, max(q.y, q.z)));
            #else
                float d = (tex3D(_DistanceFieldTexture, (p - _DistanceFieldMin) * _DistanceFieldSizeRcp).a * 2 - 1) * _DistanceFieldScale;
            #endif
                return float4(d - 10, 0, 0, 0);
            }
            ENDCG
        }
    }
}
