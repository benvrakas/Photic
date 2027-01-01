// Puts our water fog on the picture, in place of the game's. The fog was worked out for the last frame's camera (native/PhoticNative/volume.hlsl),
// so every point is looked up where that camera saw it.
Shader "Hidden/Photic/VolumeFog"
{
    Properties { _MainTex ("", 2D) = "black" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex, _CameraDepthTexture, _CameraGBufferTexture2;
            #include "WaterGrid.hlsl"
            #include "Heavens.hlsl"
            #include "Air.hlsl"
            #include "Bolt.hlsl"
            #include "Sea.hlsl"
            #include "Beams.hlsl"
            float4 _SkyFogColor, _Corner, _Right, _Down;
            Texture2D _Glow; float4 _GlowZone; // glowing surfaces; the game's clear zone in metres, 0, 1 = use this
            float _SlopeBefore; float _PhoticPaint; // tests: a surface this much brighter
            float _Inside, _SpaceTransition, _SkyFogDensity, _UweFogEnabled; Texture2D _BeamsBy;

            // Between waves the sea draws back from ground that lies below its middle height. 1 = under water, 0 = laid bare. p: seen from above, far: metres to it.
            float Wet(float3 p, float far)
            {
                float under = _SeaMore.x - p.y; if (_SeaMore.x < -9000 || under > 5) return 1; if (far > 500) return saturate(under / 3 - 0.5); // far off the waves aren't known here, but what is seen just below the calm sea stands in a trough
                float wide = max(0.04, far * 0.012); float2 q = p.xz; [unroll] for (int i = 0; i < 3; i++) q = p.xz - SeaShift(q, wide).xz; return saturate((SeaShift(q, wide).y + under) / 0.04);
            }
            // The faint haze of a room above the sea, from the light in its cells of the grid (Rooms.cs). p: what is seen, from the eye. In rooms below the sea the fog itself holds it.
            Texture3D _LightHere; float _RoomHaze;
            float3 InRoom(float3 p)
            {
                float far = length(p), end = min(far, 30); float3 sum = 0;
                [unroll] for (int n = 0; n < 10; n++)
                {
                    float3 q = p * (end * (n + 0.5) / 10 / far) + _Move.xyz; float d = max(dot(q, _LastZ.xyz), 1e-3); float2 uv = (float2(dot(q, _LastX.xyz), dot(q, _LastY.xyz)) / d + float2(_LastX.w, _LastY.w) - 0.5) / _VolumeDepth.w + 0.5;
                    float4 here = _LightHere.SampleLevel(linearClampSampler, float3(uv, min(log(max(d, _VolumeDepth.x) / _VolumeDepth.x) / log(_VolumeDepth.y / _VolumeDepth.x), 1 - 0.5 / _VolumeDepth.z) * 0.5), 0); sum += here.rgb * (1 - here.a); // a: water
                }
                return sum * (end / 10 * _RoomHaze);
            }
            float4 frag(v2f_img i, float4 at : SV_Position) : SV_Target
            {
                float3 c = tex2D(_MainTex, i.uv).rgb + _PhoticPaint, was = c;
                if (_UweFogEnabled == 0) return float4(c, 1);
                float raw = tex2D(_CameraDepthTexture, i.uv).r;
                bool sky = raw == 0;
                float z = sky ? 5000 : LinearEyeDepth(raw); // open water has no end. Ending it at the camera's far limit drew a line along the horizon, below the sea's surface that goes on
                float3 ray = _Corner.xyz + _Right.xyz * i.uv.x + _Down.xyz * i.uv.y;                         // in the world, 1 long towards the middle
                float3 seen = float3((i.uv * 2 - 1 - float2(unity_CameraProjection._13, unity_CameraProjection._23)) / float2(unity_CameraProjection._11, unity_CameraProjection._22), -1);
                float away = length(ray), slope = _SlopeBefore > 0 ? dot(seen, _UweVsWaterPlane.xyz) : ray.y /* TRIAL(T-171) */, high = _UweVsWaterPlane.w; // height above the water: the camera's, and its change per metre

                // Cut the path where it crosses the surface, per pixel. The grid is far too coarse to draw that line itself.
                // With the lens half in the water, every pixel starts either in the air or in the water, whatever is true for the middle of the camera.
                float over = LensAbove(_WorldSpaceCameraPos + ray * _ProjectionParams.y); if (over > 0) high = max(high, 1e-4); else if (over < 0) high = min(high, -1e-4);
                float from = 0, to = z, cross = abs(slope) > 1e-5 ? -high / slope : -1;
                if (high > 0) from = cross > 0 ? cross : 1e9;
                else if (cross > 0) to = min(to, cross);
                // The game marks each pixel as outdoors or indoors in the last two bits of the normal picture. _Inside is 0 where the rooms are known: then the water's fog itself has none in them, and only the haze and rain above the sea ask here.
                float mark = frac(tex2D(_CameraGBufferTexture2, i.uv).a * 1.5); bool room = _RoomHaze >= 0 && mark >= 0.25;
                // Haze over the part in the air, exactly as the game does it.
                float air = high > 0 ? min(z, from) : max(0, z - to);
                if (_AirOn.x > 0 && high > 0) {
                    if (from >= to && !room) c = HazeBefore(c, ray * z, sky);
                    // The bolt is far brighter than anything the drops light up, so it comes through the veil that hides the clouds.
                    [branch] if (sky && _Bolt.w > 0 && _AirRain.x > 0) { float3 d = ray / away; float took = RainTook(d.y, 1, _AirMore.x, true); c += BoltAt(d, length(_Right.xyz) / (_ScreenParams.x * away)) * max(0, _BoltAt.z * exp(-0.1 * took) - exp(-took)); }
                } // our own haze; over water the sea's surface brings it along, and mist comes later (Mist.shader)
                else if (!sky && !room && air > 0) c = lerp(_SkyGlow.w > 0 ? SkyHaze(ray / away) : _SkyFogColor.rgb, c, exp(-air * away * _SkyFogDensity));
                if (from < to)
                {
                    float3 l, t, dry = c; At(ray * to, l, t);
                    // Give what glows back what a smaller clear zone would take from it.
                    if (_GlowZone.z > 0 && !sky)
                    {
                        float w, h; _Glow.GetDimensions(w, h);
                        // The fog itself knows what the stretch of the game's clear zone took: the water differs from place to place, so nothing measured at the camera will do.
                        float3 l0, t0; At(ray * (from + min(to - from, _GlowZone.x / away)), l0, t0);
                        // Only what the water took. Dust and silt were in it too, so glowing plants stood in a thick cloud as if there were none.
                        t0 = min(1, t0 / max(exp(-_Dusty * float3(0.93, 1, 1.12)), 1e-7));
                        c += min(was, _Glow.Load(int3(i.uv * float2(w, h), 0)).rgb) * (min(1 / max(t0, 1e-3), 100) - 1);
                    }
                    float3 beams = BeamsUpTo(_BeamsBy.SampleLevel(linearClampSampler, i.uv, 0), ray, LinearEyeDepth(raw));
                    c = max(0, c * t + l + beams);
                    if (high > 0 && !sky)
                    { // what stands in the trough of a wave is in the air: without haze and veil it was a dark dash at the foot of far hulls
                        float w = Wet(_WorldSpaceCameraPos + ray * z, z * away); [branch] if (w < 1 && _AirOn.x > 0 && !room) dry = HazeBefore(dry, ray * z, false); c = lerp(dry, c, w);
                    }
                }
                [branch] if (_RoomHaze > 0 && high > 0) c += InRoom(ray * z);
                // From inside a base only outdoor pixels get fog.
                return float4(lerp(c, was, saturate((mark < 0.25 ? 0 : _Inside) + _SpaceTransition)), 1);
            }
            ENDCG
        }

        // 1: sunbeams by distance, at half size. Each pixel of a block of 4 x 4 takes its samples at other distances, and pass 2 blends the block, so together they are 640 samples. 3: at the distance of what is seen, half size, for the sea and the glass.
        Pass
        {
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            #include "WaterGrid.hlsl"
            #include "Beams.hlsl"
            float4 _Corner, _Right, _Down;
            float4 frag(v2f_img i, float4 at : SV_Position) : SV_Target
            {
                static const float turn[16] = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 }; uint2 b = (uint2)at.xy & 3;
                return BeamsBy(_Corner.xyz + _Right.xyz * i.uv.x + _Down.xyz * i.uv.y, 40, (turn[b.x + b.y * 4] + 0.5) / 16);
            }
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            Texture2D _MainTex; float4 _MainTex_TexelSize;
            float4 frag(v2f_img i, float4 at : SV_Position) : SV_Target
            {
                int2 p = int2(at.xy), last = int2(_MainTex_TexelSize.zw) - 1; float4 sum = 0; for (int y = -2; y < 2; y++) for (int x = -2; x < 2; x++) sum += _MainTex.Load(int3(clamp(p + int2(x, y), 0, last), 0)); return sum / 16;
            }
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            #include "WaterGrid.hlsl"
            #include "Beams.hlsl"
            Texture2D _MainTex; sampler2D _CameraDepthTexture; float4 _Corner, _Right, _Down;
            float4 frag(v2f_img i, float4 at : SV_Position) : SV_Target
            {
                float z = LinearEyeDepth(tex2D(_CameraDepthTexture, i.uv).r); return float4(BeamsUpTo(_MainTex.Load(int3(at.xy, 0)), _Corner.xyz + _Right.xyz * i.uv.x + _Down.xyz * i.uv.y, z), z);
            }
            ENDCG
        }
    }
}
