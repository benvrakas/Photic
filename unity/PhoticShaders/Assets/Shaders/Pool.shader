// Water that is not the open sea: moonpools and flooded rooms, in place of the game's own planes (Pools.cs). What it mirrors is added by Glass.shader when rays are traced.
// Pass 0: the surface. Pass 1: the light its ripples gather, on what lies below it and, thrown back, faintly on walls and ceilings above it. The tag keeps Unity from drawing either by itself.
Shader "Hidden/Photic/Pool"
{
    CGINCLUDE
    #pragma target 5.0
    #include "UnityCG.cginc"
    #include "Sea.hlsl"
    Texture2D _PoolBehind, _CameraDepthTexture; SamplerState poolLinearClampSampler; float _PoolBody; float4 _PoolUse; // body: 1 = shallow water of a flooded room, which must still look like water; // x: 1 = the mirror image is traced
    float Eye(float2 uv) { return LinearEyeDepth(_CameraDepthTexture.SampleLevel(poolLinearClampSampler, uv, 0).r); }
    // Rings of what comes up or dives, when the map of wakes lies on this water, and the small ripples of its own.
    float2 Slope(float2 at, float far) { float2 s = StillSlope(at, far); [branch] if (_PoolUse.y > 0) s += WakeSlope(at); return s; }
    ENDCG
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" }
        Pass
        {
            Tags { "LightMode" = "PhoticPlace" }
            Cull Off ZWrite Off ZTest LEqual
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            struct V { float4 at : SV_Position; float3 world : TEXCOORD0; float4 screen : TEXCOORD1; };
            V Vert(float4 p : POSITION) { V o; o.world = mul(unity_ObjectToWorld, p).xyz; o.at = mul(UNITY_MATRIX_VP, float4(o.world, 1)); o.screen = ComputeScreenPos(o.at); o.screen.z = o.at.w; return o; }
            // What a ray meets in the picture; a = how surely.
            float4 Meets(float3 from, float3 dir, float reach)
            {
                float4 q = mul(UNITY_MATRIX_VP, float4(from, 1)); float3 a = float3(ComputeScreenPos(q).xy, q.w); q = mul(UNITY_MATRIX_VP, float4(dir, 0)); float3 b = float3(ComputeScreenPos(q).xy, q.w), c; float last = 0, s = 0; bool hit = false; float2 at = 0;
                [loop] for (int k = 1; k <= 12; k++) { s = reach * (k / 12.0) * (k / 12.0); c = a + b * s; at = c.xy / c.z; if (c.z < _ProjectionParams.y || any(at != saturate(at))) break; if (Eye(at) < c.z) { hit = true; break; } last = s; }
                if (!hit) return 0; float lo = last, hi = s; [loop] for (int j = 0; j < 6; j++) { float m = (lo + hi) * 0.5; c = a + b * m; if (Eye(c.xy / c.z) < c.z) hi = m; else lo = m; }
                c = a + b * hi; at = saturate(c.xy / c.z); float2 rim = min(at, 1 - at);
                return float4(_PoolBehind.SampleLevel(poolLinearClampSampler, at, 0).rgb, saturate(2 - abs(Eye(at) - c.z) / (0.12 + 0.03 * c.z)) * saturate(min(rim.x, rim.y) * 14));
            }
            float4 Frag(V i) : SV_Target
            {
                float3 view = i.world - _WorldSpaceCameraPos; float far = length(view); view /= far; float2 uv = i.screen.xy / i.screen.w; if (Eye(uv) < i.screen.z) discard;
                bool above = view.y < 0; float2 s = Slope(i.world.xz, far); float3 n = normalize(float3(-s.x, 1, -s.y)); if (!above) n = -n; float nv = max(-dot(n, view), 0.02); float3 straight = _PoolBehind.SampleLevel(poolLinearClampSampler, uv, 0).rgb, r = reflect(view, n);
                if (above)
                {
                    float4 seen = Meets(i.world, refract(view, n, 1 / 1.33), 40); float f = 0.02 + 0.98 * pow(1 - nv, 5); float3 c = lerp(straight, seen.rgb, seen.a);
                    // Two metres of really clear water can hardly be seen. The tint is made of the light that is there.
                    float way = clamp(Eye(uv) - i.screen.z, 0, 12) * _PoolBody; c = (c * exp(-way * float3(0.30, 0.07, 0.05)) + dot(c, float3(0.2126, 0.7152, 0.0722)) * float3(0.16, 0.62, 0.72) * (1 - exp(-way * 0.45))) * (1 - f);
                    [branch] if (_PoolUse.x <= 0) { float4 m = Meets(i.world, r, 25); c += lerp(straight, m.rgb, m.a) * f; } return float4(c, 1);
                }
                float sin2 = 1.33 * 1.33 * (1 - nv * nv), cosT = sqrt(max(1 - sin2, 0)), rs = (1.33 * nv - cosT) / (1.33 * nv + cosT), rp = (nv - 1.33 * cosT) / (nv + 1.33 * cosT), f = lerp(saturate(0.5 * (rs * rs + rp * rp)), 1, smoothstep(0.96, 1.04, sin2)); // past 48.6 degrees nothing gets out
                float3 t = sin2 < 0.999 ? refract(view, n, 1.33) : view; float4 seen = Meets(i.world, t, 25), m = Meets(i.world, r, 25); return float4(lerp(lerp(straight, seen.rgb, seen.a), lerp(straight, m.rgb, m.a), f), 1);
            }
            ENDCG
        }
        Pass
        {
            Tags { "LightMode" = "PhoticPlace" }
            Cull Off ZWrite Off ZTest Always Blend DstColor Zero
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            Texture2D _CameraGBufferTexture2; float4 _PoolCorner, _PoolRight, _PoolDown, _PoolBox, _PoolAt; // from picture to world; middle and half width; height, 1 = the sea where it is enclosed, strength
            float4 Vert(uint id : SV_VertexID) : SV_Position { return float4(id == 1 ? 3 : -1, id == 2 ? 3 : -1, 0.5, 1); }
            // How closely the ripples pack the light at a place: the point of the surface it came through, and how much a small patch there has shrunk on the way.
            float Gathered(float2 to, float bend, out float2 q) { q = to; [unroll] for (int i = 0; i < 3; i++) q = to + Slope(q, 0) * bend; const float d = 0.05; float2 s = Slope(q, 0), x = (Slope(q + float2(d, 0), 0) - s) / d * bend, y = (Slope(q + float2(0, d), 0) - s) / d * bend; return min(1 / max(abs((1 - x.x) * (1 - y.y) - x.y * y.x), 0.2), 4); }
            float4 Frag(float4 pos : SV_Position) : SV_Target
            {
                int2 p = pos.xy; float raw = _CameraDepthTexture.Load(int3(p, 0)).r; if (raw <= 0) discard; float3 at = _WorldSpaceCameraPos + (_PoolCorner.xyz + _PoolRight.xyz * (pos.x * _PoolRight.w) + _PoolDown.xyz * (pos.y * _PoolDown.w)) * LinearEyeDepth(raw);
                float high = at.y - _PoolAt.x, h = abs(high); if (high < -10 || high > 6 || h < 0.02) discard; float2 off = abs(at.xz - _PoolBox.xy) - _PoolBox.zw; float out_ = max(max(off.x, off.y), 0); if (out_ > 6) discard;
                float2 q; float light = Gathered(at.xz, high < 0 ? -0.25 * h : 2 * (h + out_), q), much = _PoolAt.z * smoothstep(0, 0.4, h); if (_PoolAt.y > 0) much *= Enclosed(q); if (much <= 0.002) discard;
                if (high < 0) much *= 0.7 * saturate(1.3 - h / 10) * saturate(1 - out_ / 0.5);
                else { float3 n = _CameraGBufferTexture2.Load(int3(p, 0)).xyz * 2 - 1; much *= 0.25 * saturate(0.6 - n.y) * saturate(1 - h / 6) * saturate(1 - out_ / 6); } // the water throws back only a small part, and none onto floors
                return float4((1 + (light - 1) * much).xxx, 1);
            }
            ENDCG
        }
    }
}
