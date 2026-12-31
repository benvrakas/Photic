// Water on the outside of canopies, windows and domes: drops and running streams after rain, spray and coming up out of the sea (Wet.cs). Drawn over the finished pane. A drop is a lens that shows the view behind small and upside down, with a dark upper rim and a glint, as on the diver's mask.
Shader "Hidden/Photic/WetGlass"
{
    SubShader
    {
        Pass
        {
            Cull Off ZWrite Off ZTest LEqual Blend 0 SrcAlpha OneMinusSrcAlpha, Zero One Blend 1 One One
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"
            #include "WetHow.hlsl"
            Texture2D _WetBehind, _CameraDepthTexture; SamplerState trilinearClampSampler; // the picture with the finished panes, half as fine and coarser
            float4 _WetPane; // number of the vehicle, below 0 = none; 1 = it moves with the eye or stands still; 1 = the eye is on its inside
            float4 _WetOut; // w = 1: xyz is the way out, 2: xyz is a place inside, 0: only the eye tells
            struct V { float4 at : SV_Position; float3 world : TEXCOORD0, normal : TEXCOORD1; float4 screen : TEXCOORD2; };
            V Vert(appdata_base v) { V o; o.world = mul(unity_ObjectToWorld, float4(v.vertex.xyz, 1)).xyz; o.normal = UnityObjectToWorldNormal(v.normal); o.at = mul(UNITY_MATRIX_VP, float4(o.world, 1)); o.screen = ComputeScreenPos(o.at); o.screen.z = o.at.w; return o; }
            float2 Inside(float2 uv) { return saturate(1 - abs(1 - abs(uv))); } // mirrored at the edge
            float3 Seen(float2 uv, float coarse) { return _WetBehind.SampleLevel(trilinearClampSampler, Inside(uv), coarse).rgb; }
            float4 Frag(V i, out float2 shine : SV_Target1) : SV_Target0
            {
                shine = 0; int who = (int)_WetPane.x; float3 view = i.world - _WorldSpaceCameraPos; float far = length(view); view /= far; float3 n = normalize(i.normal); if (_WetOut.w > 0 ? dot(n, _WetOut.w > 1.5 ? i.world - _WetOut.xyz : _WetOut.xyz) < 0 : (dot(n, view) > 0) != (_WetPane.z > 0.5)) n = -n; // outwards
                float2 uv = i.screen.xy / i.screen.w; float bare = smoothstep(0.03, 0.15, (LinearEyeDepth(_CameraDepthTexture.SampleLevel(trilinearClampSampler, uv, 0).r) / i.screen.z - 1) * far * abs(dot(n, view))); if (bare <= 0) discard; // parts of some panes lie on the frame itself, as in Glass.shader
                float pixel = far * 2 / (unity_CameraProjection._m11 * _ScreenParams.y) / max(abs(dot(n, view)), 0.35); float3 l = i.world; float3x3 into = float3x3(1, 0, 0, 0, 1, 0, 0, 0, 1);
                if (who >= 0) { l = mul(_WetInto[who], float4(i.world, 1)).xyz; into = float3x3(normalize(_WetInto[who][0].xyz), normalize(_WetInto[who][1].xyz), normalize(_WetInto[who][2].xyz)); }
                Water w; if (!Amount(i.world, n, who, l, 0, pixel, w)) discard; Pane o = OnPane(w, l, mul(into, n), pixel, _WetRain.w); float strong = min(_WetSea.z, 1.5) * bare;
                float2 tall = float2(_ScreenParams.y / _ScreenParams.x, 1), q = mul((float3x3)UNITY_MATRIX_V, mul(o.bend, into)).xy, sheet = mul((float3x3)UNITY_MATRIX_V, mul(o.sheet, into)).xy;
                float on = saturate(o.on * strong), thin = smoothstep(0.05, 0.4, w.sheet) * min(strong, 1); if (max(on, thin) < 0.004) discard;
                float edge = o.edge * o.edge; float3 lens = Seen(uv - q * (1 + 0.5 * edge) * 0.28 * tall, 0.5) * (1 - edge * (0.10 + 0.55 * saturate(o.up))); // light from above does not get through its steep upper rim
                float3 sky = max(Seen(uv + float2(0, 0.35), 5), Seen(0.5, 7)); float2 g = float2(dot(o.bend, float3(0.7, 0, 0.7)), o.up) - float2(-0.25, 0.42); lens += sky * exp(-dot(g, g) * 45) * 1.4 * saturate(1.6 - pixel * 300);
                float3 behind = Seen(uv - sheet * 0.05 * tall, 0); float all_ = on + thin * (1 - on); float3 c = (lens * on + behind * thin * (1 - on)) / max(all_, 1e-3); // the sheet lies under the drops
                shine.y = dot(c, float3(0.2126, 0.7152, 0.0722)) * on * _WetPane.y; return float4(max(c, 0), all_);
            }
            ENDCG
        }
    }
}
