// Small drops of water in the air, for the spray and the rain in Sea.shader: soft discs or streaks, lit by the sun and the sky.
Texture2D _SkyMap, _CameraDepthTexture; SamplerState linearClampSampler; float3 _UweFogWsLightDirection; float4 _UweFogLightColor, _Strike, _StrikeFrom; // _Strike: lightning, too short for the picture of the sky
struct D { float4 at : SV_Position; float2 uv : TEXCOORD0; nointerpolation float4 light : TEXCOORD1; float depth : TEXCOORD2; nointerpolation float soft : TEXCOORD3; };
// along: from the tail to the head of a streak, in metres; 0 = round
D Place(D o, uint v, float3 p, float size, float3 along, float cover, bool soft)
{
    static const float2 corner[6] = { float2(-1, -1), float2(1, -1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(-1, 1) };
    float4 a = mul(UNITY_MATRIX_VP, float4(p, 1)); if (a.w < max(_Weather.w, 0.15) || cover <= 0) return o; float2 c = corner[v], pixels = _ScreenParams.xy;
    float perMetre = abs(UNITY_MATRIX_P._m11) * pixels.y * 0.5 / a.w, wide = max(size * perMetre * 0.5, 0.75), share = min(1, size * perMetre * 0.5 / wide); // never thinner than a pixel and a half, but fainter instead
    float2 way = float2(0, 1); float more = wide;
    if (any(along != 0))
    {
        // Each end where it really is: stretched from the middle of the streak, one beside or below the eye reached across the whole picture, also into a cabin.
        float4 from = mul(UNITY_MATRIX_VP, float4(p - along * 0.5, 1)), to = mul(UNITY_MATRIX_VP, float4(p + along * 0.5, 1)); if (min(from.w, to.w) < max(_Weather.w, 0.15)) return o;
        float2 d = (to.xy / to.w - from.xy / from.w) * pixels * 0.5; float l = length(d); if (l > 0.01) way = d / l; more = max(wide - l * 0.5, 0); a = c.y > 0 ? to : from; // at least as long as wide
    }
    float2 off = (float2(way.y, -way.x) * c.x * wide + way * c.y * more) / pixels * 2; o.at = float4(a.xy + off * a.w, a.zw); o.uv = c; o.depth = a.w; o.soft = soft;
    float3 eye = normalize(p - _WorldSpaceCameraPos); float against = pow(saturate(dot(eye, -_UweFogWsLightDirection)), 6); // drops shine when the sun is behind them
    o.light = float4(_SkyMap.SampleLevel(linearClampSampler, 0.5, 5).rgb * 0.8 + _UweFogLightColor.rgb * (0.18 + 0.9 * against) + _Strike.rgb * (0.06 + 0.7 * pow(saturate(dot(eye, _StrikeFrom.xyz)), 6)), cover * share); return o;
}
float4 Colour(D i)
{
    float r = saturate(1 - dot(i.uv, i.uv)), solid = LinearEyeDepth(_CameraDepthTexture.Load(int3(i.at.xy, 0)).r); float a = (i.soft ? r * r : r) * i.light.a * saturate((solid - i.depth) * (i.soft ? 1.5 : 10)); return float4(i.light.rgb * a, a);
}
