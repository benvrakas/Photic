// Puts the mist and the light of lamps in the air on the picture (Air.hlsl), after the game's see-through things that lie on hulls and rocks: soot, rust, dirt. Their own shaders know the haze only, so with the mist drawn before them they stood out of it dark and sharp.
// Drawn as the last of the queue "Transparent" but for the sea and what is nearer than 3 m (AirFog.cs). The sea paints over it and brings its own, so the mist also lies on whatever a trough between waves lays bare.
Shader "Hidden/Photic/Mist"
{
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" }
        Pass
        {
            Cull Off ZWrite Off ZTest Always Blend One SrcAlpha
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex Whole
            #pragma fragment Frag
            #include "UnityCG.cginc"
            sampler2D _CameraDepthTexture, _CameraGBufferTexture2; float _Inside, _SpaceTransition, _SlopeBefore;
            #include "Heavens.hlsl"
            #include "Air.hlsl"
            #include "Sea.hlsl"
            float4 Whole(uint i : SV_VertexID) : SV_Position { return float4(i == 1 ? 3 : -1, i == 2 ? 3 : -1, 0.5, 1); }
            float4 Frag(float4 at : SV_Position) : SV_Target
            {
                const float4 none = float4(0, 0, 0, 1); if (_AirOn.x <= 0 || _AirHaze.z <= 0 && _AirMore.y <= 0) return none;
                float2 uv = at.xy / _ScreenParams.xy; if (_ProjectionParams.x > 0) uv.y = 1 - uv.y;
                float raw = tex2Dlod(_CameraDepthTexture, float4(uv, 0, 0)).r, z = LinearEyeDepth(raw); bool sky = raw == 0;
                float3 ray = mul((float3x3)unity_CameraToWorld, float3((uv * 2 - 1 + (_SlopeBefore > 0 ? -1 : 1) /* TRIAL(T-171) */ * float2(unity_CameraProjection._13, unity_CameraProjection._23)) / float2(unity_CameraProjection._11, unity_CameraProjection._22), 1));
                if (sky ? normalize(ray).y < -0.002 : _AirMore.x + ray.y * z < -2) return none; // deep behind the sea
                float over = LensAbove(_WorldSpaceCameraPos + ray * _ProjectionParams.y); if (over < 0) return none; // the lens is half in the water
                // Deeper than a metre that asks nothing. The sea hides the mist above the horizon, but two rows at it stay open, and there it was a bright line (KI-67).
                if (over == 0 && _WorldSpaceCameraPos.y < _SeaMore.x + _SeaMore.y) return none;
                float4 mist = MistBefore(ray * z, sky); float mark = _Inside > 0 ? frac(tex2Dlod(_CameraGBufferTexture2, float4(uv, 0, 0)).a * 1.5) : 0;
                return lerp(mist, none, saturate((mark < 0.25 ? 0 : _Inside) + _SpaceTransition)); // as in VolumeFog.shader
            }
            ENDCG
        }
    }
}
