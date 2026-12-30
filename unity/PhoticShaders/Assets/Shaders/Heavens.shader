// The sky behind everything, in place of the game's "uSky/uSkyBox": air, sun, planet, moon, stars and the clouds (Heavens.compute).
Shader "Hidden/Photic/Heavens"
{
    SubShader
    {
        Tags { "Queue" = "Background" "RenderType" = "Background" "PreviewType" = "Skybox" }
        Cull Off ZWrite Off
        Pass
        {
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"
            #include "Heavens.hlsl"
            Texture2D _CloudPicture, _SkyMap; float4 _CloudX, _CloudY, _CloudZ; // the camera they were made for: from the world to the picture. z.w = 1 when there is one
            float4 _StarLook, _StarPole, _SunLook;                              // brightness, band of the galaxy, twinkling, time; what they turn around, by how much; light of the sun's face, its colour near the horizon

            struct V { float4 at : SV_Position; float3 d : TEXCOORD0; };
            V Vert(float4 p : POSITION) { V o; o.at = UnityObjectToClipPos(p); o.d = mul((float3x3)unity_ObjectToWorld, p.xyz); return o; }

            uint3 Mix(uint3 v) { v = v * 1664525u + 1013904223u; v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y; v ^= v >> 16; v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y; return v; }
            float3 Chance(int3 c) { return Mix(uint3(c + 4096)) * (1 / 4294967296.0); }
            float3 Turned(float3 d) { float3 k = _StarPole.xyz; float s, c; sincos(_StarPole.w, s, c); return d * c + cross(k, d) * s + k * dot(k, d) * (1 - c); }
            float3 StarColor(float t) { return t < 0.5 ? lerp(float3(1, 0.62, 0.38), float3(1, 0.93, 0.84), t * 2) : lerp(float3(1, 0.96, 0.92), float3(0.62, 0.75, 1), t * 2 - 1); }
            // Stars sit in the cells of a grid on a cube. Never smaller than a pixel, but dimmer instead, or they would flicker.
            float3 StarLayer(float3 d, float n, float share, float power, float pixel)
            {
                float3 a = abs(d); int face = a.x > a.y && a.x > a.z ? 0 : a.y > a.z ? 1 : 2; float m = max(a.x, max(a.y, a.z)); float2 uv = (face == 0 ? d.yz : face == 1 ? d.xz : d.xy) / m; face = face * 2 + ((face == 0 ? d.x : face == 1 ? d.y : d.z) > 0);
                float2 g = (uv * 0.5 + 0.5) * n; int2 c = floor(g); float3 r = Chance(int3(c, face * 101 + (int)n)); if (r.z > share) return 0; float3 q = Chance(int3(c, face * 101 + (int)n + 7001));
                float2 to = (g - c - (0.2 + 0.6 * r.xy)) * 2 / n; float len = length(to) / (m * 1.0 + 0.0) * 1, real = 0.0006 + 0.0009 * pow(q.x, 9), size = max(real, pixel * 0.75), glow = exp(-len * len / (size * size)) * min(1, real * real / (size * size) * 2);
                float bright = power * pow(q.x, 7) + power * 0.03, blink = 1 - _StarLook.z * (0.5 + 0.5 * sin(_StarLook.w * (3 + 5 * q.y) + q.z * 40)) * 0.6;
                return StarColor(q.y) * (bright * glow * blink);
            }
            float3 Stars(float3 d, float pixel)
            {
                float3 s = StarLayer(d, 24, 0.5, 9, pixel) + StarLayer(d, 70, 0.55, 3, pixel) + StarLayer(d, 190, 0.6, 0.8, pixel);
                // The band of the galaxy: a glow of stars too faint to see, with lanes of dust in front.
                float3 pole = normalize(float3(0.45, 0.6, -0.66)); float b = dot(d, pole), wide = _CloudShape.SampleLevel(sky_linear_repeat_sampler, d * 0.35, 0).g, fine = _CloudShape.SampleLevel(sky_linear_repeat_sampler, d * 1.1 + 0.2, 0).g, dust = _CloudShape.SampleLevel(sky_linear_repeat_sampler, d * float3(0.8, 0.8, 0.8) + 0.6, 0).g;
                float middle = saturate(dot(d, normalize(cross(pole, float3(0.2, 1, 0.3)))) * 0.5 + 0.5), band = exp(-pow((b + (wide - 0.5) * 0.16) / lerp(0.13, 0.26, middle), 2)), lane = smoothstep(0.42, 0.62, dust + 0.16 * exp(-b * b / 0.004)) * exp(-b * b / 0.03);
                float3 tone = lerp(float3(0.45, 0.6, 1), float3(1, 0.78, 0.6), middle * band); float glow = band * (0.35 + 1.3 * fine * fine) * (1 - 0.82 * lane) * lerp(0.6, 1.5, middle);
                s += _StarLook.y * (tone * glow * 0.075 + StarLayer(d.yzx, 380, 0.8, 0.7, pixel) * band * (1 - 0.7 * lane));
                float cloud = smoothstep(0.5, 0.85, wide) * smoothstep(0.35, 0.75, fine); s += _StarLook.y * cloud * lerp(float3(0.55, 0.12, 0.3), float3(0.1, 0.3, 0.5), dust) * 0.035; // faint coloured gas
                return s;
            }

            // Lightning: a line from the clouds to the sea that jumps aside more and more finely, with two branches.
            float4 _Bolt, _BoltAt;                                              // the way there from above, a number for its shape, brightness; kilometres away, kilometres up to the clouds
            float Aside(float y, float seed) { float sum = 0, a = 0.16, f = 2.2; [unroll] for (int i = 0; i < 6; i++) { float t = y * f + seed * (i + 1.7), k = floor(t); sum += a * (lerp(Chance(int3(k, i, 5)).x, Chance(int3(k + 1, i, 5)).x, t - k) - 0.5); a *= 0.52; f *= 2.3; } return sum; }
            float3 BoltAt(float3 d, float pixel)
            {
                float f = dot(d.xz, _Bolt.xy); if (_Bolt.w <= 0 || f < 0.3) return 0; float y = d.y / f * _BoltAt.x, x = dot(d.xz, float2(-_Bolt.y, _Bolt.x)) / f * _BoltAt.x, top = _BoltAt.y; if (y < 0 || abs(x) > 1.5) return 0;
                float wide = max(0.0035, pixel * _BoltAt.x * 0.8), bright = 0, thin = 0.0035 / wide;
                [unroll] for (int i = 0; i < 3; i++)
                {
                    float from = i == 0 ? top * 1.2 : top * (0.75 - 0.3 * i + 0.2 * frac(_Bolt.z * (i + 0.37))), end = i == 0 ? 0 : from * 0.35; if (y > from || y < end) continue;
                    float at = Aside(y, _Bolt.z) + (i == 0 ? 0 : (i == 1 ? 1 : -1) * (from - y) * 0.55 + Aside(y, _Bolt.z + 31 * i) - Aside(from, _Bolt.z + 31 * i)), away = abs(x - at) / wide, power = i == 0 ? 1 : 0.35 * (y - end) / (from - end);
                    bright += power * (22 * thin * exp(-away * away) + 0.35 * exp(-abs(x - at) * 22));
                }
                return float3(0.8, 0.86, 1) * (bright * _Bolt.w * (1 - smoothstep(top * 0.93, top * 1.08, y)));
            }
            float4 Frag(V i) : SV_Target
            {
                float3 d = normalize(i.d); float pixel = max(length(ddx(d)), length(ddy(d))), cover, e = asin(clamp(d.y, -1, 1)) - SkyEdge(); float3 c = SkyAt(d), n, left = LightLeft(_SkyAir.w, d.y);
                if (e > -pixel)
                {
                    float4 planet = Planet(d, pixel), moon = Moon(d, pixel); float hidden = max(planet.a, moon.a), dark = saturate(1 - dot(c, float3(0.2, 0.7, 0.1)) * 45);
                    float3 add = planet.rgb + moon.rgb * (1 - planet.a); if (dark > 0 && hidden < 1 && _StarLook.x > 0) add += Stars(Turned(d), pixel) * (_StarLook.x * dark * dark * (1 - hidden));
                    float size = sqrt(max(2 - 2 * _SkySun.w, 1e-8));
                    if (Globe(d, _SkySun.xyz, size, pixel, n, cover)) { float mu = saturate(-dot(n, d)); add += _SkySunPower.rgb * _SunLook.rgb * (cover * (1 - hidden) * lerp(0.35, 1, pow(max(mu, 1e-3), 0.6))); }
                    c += left * add * saturate(e / pixel + 0.5);
                }
                float4 cloud = float4(0, 0, 0, 1);
                if (_CloudZ.w > 0) { float z = dot(d, _CloudZ.xyz); float2 uv = float2(dot(d, _CloudX.xyz), dot(d, _CloudY.xyz)) / max(z, 1e-3) + float2(_CloudX.w, _CloudY.w); cloud = _CloudPicture.SampleLevel(sky_linear_clamp_sampler, uv, 0); c = c * cloud.a + cloud.rgb; }
                else if (_CloudX.w > 0) { float y = max(d.y, 0); c = _SkyMap.SampleLevel(sky_linear_clamp_sampler, d.xz / (1 + y) * 0.454546 + 0.5, 0).rgb; }
                return float4(c + BoltAt(d, pixel), 1); // in front of the clouds: it comes down below them
            }
            ENDCG
        }
    }
}
