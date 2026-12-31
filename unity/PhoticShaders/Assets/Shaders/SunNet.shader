// Our net of light under the waves for sunlight that the game's own lamp has drawn, where nothing is traced (SunNet.cs). The lamp's own moving picture is off meanwhile. It has lit everything evenly;
// this adds what the waves gather there and takes away what they spread, so nothing counts twice.
Shader "Hidden/Photic/SunNet"
{
    CGINCLUDE
    #include "UnityCG.cginc"
    #pragma target 4.5
    float4 Vert(uint id : SV_VertexID) : SV_Position { return float4(id == 1 ? 3 : -1, id == 2 ? 3 : -1, 0, 1); }
    Texture2D<float> _CameraDepthTexture; Texture2D<float4> _CameraGBufferTexture0, _CameraGBufferTexture2; Texture2D<float> _SunMask; Texture2DArray<float> _Net; SamplerState trilinearRepeatSampler, trilinearClampSampler;
    float4 _NetEye, _NetCorner, _NetRight, _NetDown; // from picture to world; w of the first: height of the water
    float4 _NetDeep; // as netX in cache.hlsli
    float4 _NetAt, _NetFar, _NetWet, _NetSun, _NetColor, _NetFade; // as Ripple, RippleFar, SunWet, SunDir, SunColor, SunFade in cache.hlsli; w of _NetSun: colour cast with depth, of _NetColor: with distance
    float Layers(float2 uv, float k, float first, float mip) { return lerp(_Net.SampleLevel(trilinearClampSampler, float3(uv, first + floor(k)), mip), _Net.SampleLevel(trilinearClampSampler, float3(uv, first + min(floor(k) + 1, 3)), mip), frac(k)); }
    float Knots(float a) { return a > 1 ? 1 + (a - 1) / (1 + (a - 1) / 2.5) : a; }
    // The same as Ripple() in cache.hlsli, less 1.
    float Ripple(float3 p, float deep, float wide)
    {
        float2 at = p.xz + _NetWet.xz * (deep / _NetWet.y), near = (at - _NetAt.xy) / 64, far = (at - _NetFar.xy) / max(_NetFar.z, 1), a = saturate(8 * (0.5 - abs(near))), b = saturate(8 * (0.5 - abs(far))); near += 0.5; far += 0.5;
        float x = a.x * a.y, y = _NetFar.z > 0 ? (1 - x) * b.x * b.y : 0, k = clamp(log(max(deep, 1e-3)) + 0.6, 0, 3), sum = 0;
        if (x > 0) sum += x * (Knots(Layers(near, k, 0, log2(max(wide, 0.125) * 8))) - 1);
        if (y > 0) sum += y * (Knots(Layers(far, k, 4, log2(max(wide * 512 / max(_NetFar.z, 1), 1)))) - 1);
        sum *= _NetAt.z * min(deep, 1) * exp(-max(deep - 20, 0) / (25 * _NetFar.w));
        if (_NetDeep.z > 0 && deep > 25)
        {
            float2 low = (at - _NetDeep.xy) / 256, c = saturate(8 * (0.5 - abs(low))); if (c.x * c.y > 0) sum += (_Net.SampleLevel(trilinearClampSampler, float3(low + 0.5, 8), log2(max(wide * 2, 1))) - 1) * c.x * c.y * _NetDeep.z * smoothstep(25, 50, deep) * exp(-max(deep - 50, 0) / (90 * _NetFar.w));
        }
        return sum;
    }
    // For tests: the net, the shadow, how the ground lies to the sun, the depth.
    float4 Parts(float4 at : SV_Position) : SV_Target
    {
        int3 id = int3(at.xy, 0); float raw = _CameraDepthTexture.Load(id); if (raw <= 0) discard; float z = LinearEyeDepth(raw); float3 p = _NetEye.xyz + (_NetCorner.xyz + _NetRight.xyz * (at.x / _ScreenParams.x) + _NetDown.xyz * (at.y / _ScreenParams.y)) * z; float deep = _NetEye.w - p.y; if (deep <= 0) discard;
        return float4(Ripple(p, deep, max(0.125, z * _NetRight.w)), _SunMask.Load(id), -dot(_NetSun.xyz, normalize(_CameraGBufferTexture2.Load(id).xyz * 2 - 1)), deep);
    }
    float4 Frag(float4 at : SV_Position) : SV_Target
    {
        int3 id = int3(at.xy, 0); float raw = _CameraDepthTexture.Load(id); if (raw <= 0) discard; float z = LinearEyeDepth(raw);
        float3 way = _NetCorner.xyz + _NetRight.xyz * (at.x / _ScreenParams.x) + _NetDown.xyz * (at.y / _ScreenParams.y), p = _NetEye.xyz + way * z; float deep = _NetEye.w - p.y; if (deep <= 0) discard;
        float down = -dot(_NetSun.xyz, normalize(_CameraGBufferTexture2.Load(id).xyz * 2 - 1)), shade = _SunMask.Load(id); if (down * shade <= 0) discard;
        // How much of the sun gets down there: SunLeft() in cache.hlsli.
        float far = deep / -_NetWet.y, least = min(_NetFade.r, min(_NetFade.g, _NetFade.b)); float3 left = exp(-far * lerp(_NetFade.rgb, least, exp(-distance(p, _NetEye.xyz) * _NetColor.w - far * _NetSun.w)));
        return float4(_CameraGBufferTexture0.Load(id).rgb * _NetColor.rgb * left * (down * shade * max(Ripple(p, deep, max(0.125, z * _NetRight.w)), -0.8)), 0);
    }
    ENDCG
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            Blend One One
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            ENDCG
        }
        // 1: the lamp's shadows as this camera sees them, kept for the pass above
        Pass
        {
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Mask
            Texture2D<float4> _MainTex;
            float Mask(float4 at : SV_Position) : SV_Target { return _MainTex.Load(int3(at.xy, 0)).r; }
            ENDCG
        }
        // 2: for tests: the net, the shadow, how the ground lies to the sun, the depth
        Pass
        {
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Parts
            ENDCG
        }
    }
}
