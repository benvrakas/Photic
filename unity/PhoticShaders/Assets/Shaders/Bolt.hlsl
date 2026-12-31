// The bolt itself: Heavens.shader paints it into the sky, VolumeFog.shader brings it through the veil of rain.
uint3 Mix(uint3 v) { v = v * 1664525u + 1013904223u; v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y; v ^= v >> 16; v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y; return v; }
float3 Chance(int3 c) { return Mix(uint3(c + 4096)) * (1 / 4294967296.0); }
// Lightning: a line from the clouds to the sea that jumps aside more and more finely, with two branches.
float4 _Bolt, _BoltAt;                                              // the way there from above, a number for its shape, brightness; kilometres away, kilometres up to the clouds, how much of it comes through rain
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
