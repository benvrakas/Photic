// Eyes that throw a lamp's light back towards it, like a cat's (EyeShine.cs). Drawn after the fog and before see-through things. One spot per eye, with the shape of the pupil or of the whole eye and nothing beside it.
// Pixels are matched by position in the picture, as in Illumination.shader.
Shader "Hidden/Photic/EyeShine"
{
    SubShader
    {
        Cull Off ZWrite Off ZTest Always Blend One One ColorMask RGB
        Pass
        {
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"
            #include "WaterGrid.hlsl"
            #include "EyeSpots.hlsl"
            float4 _EyeCorner, _EyeRight, _EyeDown, _EyeX, _EyeY, _EyeZ, _EyeSize; // the camera, see Illumination.View3D; size of the picture, 0, 1 = there is water to look through
            Texture2D _CameraDepthTexture;
            struct V { float4 at : SV_Position; nointerpolation uint eye : TEXCOORD0; };

            V Vert(uint v : SV_VertexID, uint n : SV_InstanceID)
            {
                static const float2 corners[6] = { float2(-1, -1), float2(1, -1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(-1, 1) };
                V o; o.eye = n; float3 p = _EyeAt[n].xyz; float z = dot(p, _EyeZ.xyz); o.at = float4(2, 2, 2, 1); if (z < 0.05) return o;
                float2 uv = float2(dot(p, _EyeX.xyz), dot(p, _EyeY.xyz)) / z + float2(_EyeX.w, _EyeY.w), reach = max(_EyeAt[n].w, _EyeLong[n].w) * 1.25 / z * float2(length(_EyeX.xyz), length(_EyeY.xyz)) + 2.5 / _EyeSize.xy;
                uv += corners[v] * reach; o.at = float4(uv.x * 2 - 1, 1 - uv.y * 2, 0.5, 1); return o;
            }
            float4 Frag(V i) : SV_Target
            {
                float2 uv = i.at.xy / _EyeSize.xy; float3 ray = _EyeCorner.xyz + _EyeRight.xyz * uv.x + _EyeDown.xyz * uv.y; if (dot(ray, _EyeLook[i.eye].xyz) > -0.02) return 0;
                // The point of the eyeball that is seen here.
                float z = LinearEyeDepth(_CameraDepthTexture.Load(int3(i.at.xy, 0)).r); float3 color = EyeSpot(i.eye, ray * z, z * _EyeCount.y, 0.001 * z);
                if (_EyeSize.w > 0 && any(color > 0)) { float3 l, t; At(_EyeAt[i.eye].xyz, l, t); color *= EyeWater(t); }
                return float4(color, 0);
            }
            ENDCG
        }
    }
}
