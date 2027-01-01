// Water on the outside of canopies, windows and domes (pass 0): drops and running streams after rain, spray and coming up out of the sea (Wet.cs). Drawn over the finished pane. A drop is a lens that shows the view behind small and upside down, with a dark upper rim and a glint, as on the diver's mask.
// The window of the vehicle the player steers has larger drops that run and answer to how it moves (WetWindow.cs): pass 1 adds up their bulges as they are seen (r: bulge, g: times the size of the drop, ba: times the way from its middle), 2 dries the ways they took, 3 lays new ones.
Shader "Hidden/Photic/WetGlass"
{
    CGINCLUDE
    #pragma target 5.0
    #include "UnityCG.cginc"
    struct Running { float2 at; float size, seed; float2 go; float bulges, spare; }; StructuredBuffer<Running> _WetRunning; // in units of the pane; go: how fast it runs; bulges: how many it has, 1 to kBulges
    static const uint kBulges = 6;
    float4 _WetMap; // from an angle to the map, 1 / points of the map, how much dries in this picture, radians in one unit of the pane
    float4x4 _WetAhead; float4 _WetSeat; // from the world into the directions of the vehicle, its seat
    static const float2 Corners[6] = { float2(-1, -1), float2(1, -1), float2(1, 1), float2(-1, -1), float2(1, 1), float2(-1, 1) };
    struct R { float4 at : SV_Position; float2 uv : TEXCOORD0, from : TEXCOORD1; nointerpolation float whole : TEXCOORD2; };
    ENDCG
    SubShader
    {
        Pass
        {
            Cull Off ZWrite Off ZTest LEqual Blend 0 SrcAlpha OneMinusSrcAlpha, Zero One Blend 1 One One
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "WetHow.hlsl"
            Texture2D _WetWindow; Texture2D<float> _WetTrack; // the larger drops as they are seen, their ways
            float4 _WetGlass; // how soaked this pane is from rain, how much faster than a hull it dries
            Texture2D _WetBehind, _CameraDepthTexture; SamplerState trilinearClampSampler; // the picture with the finished panes, half as fine and coarser
            float4 _WetPane; // number of the vehicle, below 0 = none; 1 = it moves with the eye or stands still; 1 = the eye is on its inside; 1 = the player steers it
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
                bool steered = _WetPane.w > 0.5; OfPane = float3(who >= 0 ? 2 : 1, _WetGlass.xy); Water w; if (!Amount(i.world, n, who, l, 0, pixel, w) && !(steered && w.above > 0)) discard; if (steered) w.streams = 0;
                Pane o = OnPane(w, l, mul(into, n), pixel, _WetRain.w, steered ? 0.3 : 1); float strong = min(_WetSea.z, 1.5) * bare;
                float2 tall = float2(_ScreenParams.y / _ScreenParams.x, 1), q = mul((float3x3)UNITY_MATRIX_V, mul(o.bend, into)).xy, sheet = 0, light = float2(dot(o.bend, float3(0.7, 0, 0.7)), o.up); float film = 0;
                [branch] if (steered)
                {
                    float3 d = mul((float3x3)_WetAhead, normalize(i.world - _WetSeat.xyz)); float2 m = 0.5 + float2(0.5, -0.5) * d.xy / max(length(d.xy), 1e-5) * acos(clamp(d.z, -1, 1)) * _WetMap.x, e = float2(_WetMap.y, 0); float there = w.above;
                    // Where a drop has run, the specks are gone and a thin film bends the view a little.
                    float ran = max(0, _WetTrack.SampleLevel(trilinearClampSampler, m, 0)); [branch] if (ran > 0.01) { o.on *= 1 - saturate(ran * 2); sheet = float2(max(0, _WetTrack.SampleLevel(trilinearClampSampler, m + e.xy, 0)) - max(0, _WetTrack.SampleLevel(trilinearClampSampler, m - e.xy, 0)), max(0, _WetTrack.SampleLevel(trilinearClampSampler, m - e.yx, 0)) - max(0, _WetTrack.SampleLevel(trilinearClampSampler, m + e.yx, 0))) * 0.25; film = saturate(ran * 2) * there; }
                    // Dirt on the glass holds the rim of a drop here and there: the outline is pushed about by the place.
                    float4 f = _WetWindow.SampleLevel(trilinearClampSampler, i.at.xy / _ScreenParams.xy + (float2(Lump(l * 90), Lump(l * 90 + 17)) - 0.5) * 0.005 * tall, 0);
                    [branch] if (f.r > 0.001)
                    {
                        float bulge = sqrt(f.r), size = f.g / f.r, one = 2 / (unity_CameraProjection._m11 * _ScreenParams.y), on = saturate((bulge - 0.32) / max(2.5 * one / size, 0.02) + 0.5) * there;
                        if (on > o.on) { o.on = on; q = f.ba / f.r; o.edge = 1 - saturate((bulge - 0.32) / 0.42); o.up = q.y / max(length(q), 0.15) * saturate(length(q) * 2); light = q; }
                    }
                }
                float on = saturate(o.on * strong), thin = smoothstep(0.05, 0.4, film) * min(strong, 1); if (max(on, thin) < 0.004) discard;
                float edge = o.edge * o.edge; float3 lens = Seen(uv - q * (1 + 0.5 * edge) * 0.28 * tall, 0.5) * (1 - edge * (0.10 + 0.55 * saturate(o.up))); // light from above does not get through its steep upper rim
                float3 sky = max(Seen(uv + float2(0, 0.35), 5), Seen(0.5, 7)); float2 g = light - float2(-0.25, 0.42); lens += sky * exp(-dot(g, g) * 45) * 1.4 * saturate(1.6 - pixel * 300);
                float3 behind = Seen(uv - sheet * 0.05 * tall, 0); float all_ = on + thin * (1 - on); float3 c = (lens * on + behind * thin * (1 - on)) / max(all_, 1e-3); // the film lies under the drops
                shine.y = dot(c, float3(0.2126, 0.7152, 0.0722)) * on * _WetPane.y; return float4(max(c, 0), all_);
            }
            ENDCG
        }
        Pass
        {
            Cull Off ZWrite Off ZTest Always Blend One One
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            R Vert(uint v : SV_VertexID, uint n : SV_InstanceID)
            {
                Running d = _WetRunning[n / kBulges]; uint k = n % kBulges; R o = (R)0; o.at = float4(2, 2, 2, 1); if (k >= (uint)(d.bulges + 0.5)) return o;
                // The k-th bulge: where it is, in sizes of the drop, and how large, as Drop.Bulge. A running drop is longer than wide.
                float s = (((uint)(d.seed * 0.64) & 63) + 0.5) * 1.5625, turn = s * 7.3 + k * 2.4; float3 b = k == 0 ? float3(0, 0, 0.95) : float3(float2(cos(turn), sin(turn)) * (0.40 + 0.32 * abs(sin(s * 3.1 + k * 5.7))), 0.50 + 0.30 * abs(sin(s * 1.7 + k * 3.3)));
                float fast = length(d.go), longer = 1 + min(0.9, fast * 2); float2 along = fast > 0.02 ? d.go / fast : float2(0, -1), off = (float2(-along.y, along.x) * (b.x / sqrt(longer)) + along * (b.y * longer)) * d.size;
                // From the pane into the world. out_: one unit away from the middle of the view ahead, side: around it.
                float far = max(length(d.at), 1e-4), angle = far * _WetMap.w, si = sin(angle), co = cos(angle); float2 q = d.at / far, round_ = float2(-q.y, q.x); float3x3 back = (float3x3)_WetAhead; float3 middle = _WetSeat.xyz + mul(float3(q * si, co), back), at = middle + mul(float3(q * co, -si), back) * (_WetMap.w * dot(off, q)) + mul(float3(round_, 0), back) * (si / far * dot(off, round_));
                o.uv = Corners[v]; float whole = d.size * _WetMap.w; float3 way = at - _WorldSpaceCameraPos; float away = length(way); way /= away; float3 r = normalize(cross(UNITY_MATRIX_V[1].xyz, way)), u = cross(way, r), p = at + (r * o.uv.x + u * o.uv.y) * (whole * b.z * away);
                o.at = mul(UNITY_MATRIX_VP, float4(p, 1)); o.from = float2(dot(p - middle, r), dot(p - middle, u)) / max(whole * away, 1e-5); o.whole = whole; return o;
            }
            float4 Frag(R i) : SV_Target { float k = saturate(1 - dot(i.uv, i.uv)); k *= k; return float4(k, k * i.whole, k * i.from); }
            ENDCG
        }
        Pass
        {
            Cull Off ZWrite Off ZTest Always BlendOp RevSub Blend One One
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Vert(uint v : SV_VertexID) : SV_Position { return float4(v == 1 ? 3 : -1, v == 2 ? 3 : -1, 0.5, 1); }
            float4 Frag() : SV_Target { return _WetMap.z; }
            ENDCG
        }
        Pass
        {
            Cull Off ZWrite Off ZTest Always BlendOp Max Blend One One
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            R Vert(uint v : SV_VertexID, uint n : SV_InstanceID) { Running d = _WetRunning[n]; R o; o.uv = Corners[v]; o.from = 0; o.whole = 0; float reach = _WetMap.x * _WetMap.w; o.at = length(d.go) > 0.05 ? float4((d.at + o.uv * d.size) * reach, 0.5, 1) : float4(2, 2, 2, 1); return o; }
            float4 Frag(R i) : SV_Target { return saturate((1 - dot(i.uv, i.uv)) * 1.5); }
            ENDCG
        }
    }
}
