// The sky, shared by everything that shows it: air lit by the sun, the planet and the moon, the clouds' shape.
// Air after Hillaire 2020, "A Scalable and Production Ready Sky and Atmosphere Rendering Technique". Lengths in kilometres, except where metres are named.
#ifndef PHOTIC_HEAVENS
#define PHOTIC_HEAVENS
#define SKYPI 3.14159265
static const float Ground = 6360, Top = 6460;
SamplerState sky_linear_clamp_sampler, sky_linear_repeat_sampler, sky_linear_repeatU_clampV_sampler;

float4 _SkyAir;                             // amount of air, of haze, of ozone; height of the eye
float4 _SkySun, _SkySunPower;               // towards the sun, cosine of its radius; its light above the air
float4 _SkyMoon, _SkyMoonPower;             // the same for the light of the night
float4 _SkyGlow;                            // light of the night sky itself; 1 = this sky is on
Texture2D<float4> _SkyThrough, _SkyMany, _SkyView; // light left on the way out of the air; light scattered many times; the finished sky

// ---- Air ----
void Air(float h, out float3 clear, out float haze, out float3 loss)
{
    clear = float3(5.802, 13.558, 33.1) * 1e-3 * _SkyAir.x * exp(-h / 8); haze = 3.996e-3 * _SkyAir.y * exp(-h / 1.2);
    loss = clear + haze * 1.11 + float3(0.65, 1.881, 0.085) * 1e-3 * _SkyAir.z * max(0, 1 - abs(h - 25) / 15);
}
float ToTop(float h, float mu) { float r = Ground + h, b = r * mu; return max(0, -b + sqrt(max(b * b + (Top - r) * (Top + r), 0))); }
bool Falls(float h, float mu) { float r = Ground + h; return mu < 0 && r * mu * (r * mu) >= h * (2 * Ground + h); }
float ToGround(float h, float mu) { float r = Ground + h, b = r * mu; return h * (2 * Ground + h) / (-b + sqrt(max(b * b - h * (2 * Ground + h), 0))); }
float2 ThroughAt(float h, float mu)
{
    float out_ = sqrt((Top - Ground) * (Top + Ground)), rho = sqrt(max(0, h * (2 * Ground + h))), least = Top - Ground - h;
    return float2((ToTop(h, mu) - least) / (rho + out_ - least), rho / out_);
}
// Share of the light from outside that reaches this height; soft where the ground cuts the sun off.
float3 LightLeft(float h, float mu)
{
    h = max(h, 0); float edge = -sqrt(h * (2 * Ground + h)) / (Ground + h);
    return _SkyThrough.SampleLevel(sky_linear_clamp_sampler, ThroughAt(h, max(mu, edge + 1e-4)), 0).rgb * smoothstep(-0.006, 0.006, mu - edge);
}
float Hg(float g, float c) { float g2 = g * g; return (1 - g2) / (4 * SKYPI * pow(max(1 + g2 - 2 * g * c, 1e-4), 1.5)); }

// ---- The finished sky, by direction ----
float SkyEdge() { float h = _SkyAir.w; return -sqrt(2 * h / Ground); }            // where the sea ends, as an angle
float2 SkyViewAt(float3 d)
{
    float e = asin(clamp(d.y, -1, 1)) - SkyEdge(), v = 0.5 * sqrt(saturate(abs(e) / (SKYPI / 2)));
    return float2(atan2(d.z, d.x) / (2 * SKYPI), e >= 0 ? 0.5 + max(v, 0.5 / 128) : 0.5 - max(v, 0.5 / 128));
}
float3 SkyAt(float3 d) { return _SkyView.SampleLevel(sky_linear_repeatU_clampV_sampler, SkyViewAt(d), 0).rgb; }
/// What far things on the sea fade into.
float3 SkyHaze(float3 d) { d.y = max(d.y, 0.012); return SkyAt(normalize(d)); }

// ---- Clouds ----
Texture3D<float4> _CloudShape, _CloudFine;
float4 _CloudLayer;                         // height of their base, thickness, how much of the sky they cover, how dense they are
float4 _CloudWind;                          // how far the wind has carried them, 1 / size of one, amount of thin high cloud
float4 _CloudShadowAt; Texture2D<float> _CloudShadow; // middle in metres, 1 / its size in metres, strength

float CloudCover(float2 x)
{
    float a = _CloudShape.SampleLevel(sky_linear_repeat_sampler, float3(x / 61, 0.13), 0).g, b = _CloudShape.SampleLevel(sky_linear_repeat_sampler, float3(x.yx / 23 + 0.37, 0.71), 0).g;
    return saturate((a * 0.62 + b * 0.38 - 0.5) * (4.2 - 2.9 * _CloudLayer.z) + _CloudLayer.z * 1.12); // banks of cloud with open sky between them
}
// How thick the cloud is at a place: x and z on the ground, y = height. fine: with its frayed edges.
float Cloud(float3 x, bool fine)
{
    float h = (x.y - _CloudLayer.x) / _CloudLayer.y; if (h <= 0 || h >= 1 || _CloudLayer.w <= 0) return 0;
    float3 at = float3(x.x + _CloudWind.x, x.y, x.z + _CloudWind.y); float cover = CloudCover(at.xz); if (cover < 0.02) return 0;
    // Flat below, rounded on top; the more cloud there is around, the higher it towers.
    float tall = lerp(0.25, 1, cover), form = smoothstep(0, 0.06, h) * (1 - smoothstep(tall * 0.3, tall, h));
    // The shape repeats after a few kilometres. Pulled about by slower noise, and mixed with itself at another size and angle, no two places look the same.
    float2 pull = float2(_CloudShape.SampleLevel(sky_linear_repeat_sampler, float3(at.xz / 83, 0.3), 0).g, _CloudShape.SampleLevel(sky_linear_repeat_sampler, float3(at.zx / 97, 0.6), 0).g) - 0.5;
    float3 q = (at + float3(h * 0.35 + pull.x * 7, 0, pull.y * 7)) * _CloudWind.z, q2 = float3(q.x * 0.8 - q.z * 0.6, q.y * 1.1, q.x * 0.6 + q.z * 0.8) * 0.437 + 0.31;
    float d = _CloudShape.SampleLevel(sky_linear_repeat_sampler, q, 0).r * 0.5 + _CloudShape.SampleLevel(sky_linear_repeat_sampler, q2, 0).r * 0.6; d = (d + 0.4 * smoothstep(0.75, 1, _CloudLayer.z) * cover) * form; // at the top of the slider the last gaps close
    d = saturate((d - (1 - cover)) / max(cover, 0.1)); if (d <= 0 || !fine) return d;
    float3 e = q * 5.7 + float3(0, -_CloudWind.x * 0.05, 0); float f = _CloudFine.SampleLevel(sky_linear_repeat_sampler, e, 0).r * 0.5 + _CloudFine.SampleLevel(sky_linear_repeat_sampler, e.zxy * 2.9 + 0.4, 0).r * 0.32 + _CloudFine.SampleLevel(sky_linear_repeat_sampler, e.yzx * 7.7 + 0.1, 0).r * 0.18;
    f = lerp(1 - f, f, saturate(h * 5)); // wisps below, billows above
    return saturate((d - f * 0.95 * (1 - d * 0.8) + 0.07) * 2.2);
}
// Share of the sunlight that the clouds let through to a place, in metres.
float CloudShade(float3 world)
{
    float2 uv = (world.xz - _CloudShadowAt.xy) * _CloudShadowAt.z, edge = saturate(8 * (0.5 - abs(uv)));
    return lerp(1, _CloudShadow.SampleLevel(sky_linear_clamp_sampler, uv + 0.5, 0), _CloudShadowAt.w * edge.x * edge.y);
}

// ---- What stands in the sky ----
Texture2D _PlanetPicture; float4 _PlanetAt, _PlanetLook, _MoonLook; // direction, sine of its radius; brightness, strength of its own air, roughness, share of the sun's light that is not lifted for the dusk; the moon's direction and radius
float3 PlanetSkin(float3 n, float lod)
{
    float2 uv = float2(atan2(n.y, n.x), acos(clamp(n.z, -1, 1))) / SKYPI; // laid round the globe as the game does it, so that it is the same world
    return lerp(_PlanetPicture.SampleLevel(sky_linear_repeat_sampler, uv, lod).rgb, _PlanetPicture.SampleLevel(sky_linear_repeat_sampler, n.xy, lod).rgb, pow(0.5 * abs(n.z) + 0.5, 10));
}
// A globe, far away. a = share of the pixel it covers. pixel: size of a pixel as an angle.
bool Globe(float3 d, float3 to, float size, float pixel, out float3 n, out float cover)
{
    float c = dot(d, to); float3 off = d - to * c; float s = length(off) / size; n = to; cover = c > 0 ? saturate((1 - s) * size / max(pixel, 1e-5) + 0.5) : 0; if (cover <= 0) return false;
    s = min(s, 0.9999); n = normalize(off / max(length(off), 1e-6) * s - to * sqrt(1 - s * s)); return true;
}
// The thin air around the planet with the sun behind it. It passes light on nearly straight, so each piece of the edge is as bright as it is near to the sun: a bright bow where the sun went in, an even thread in the middle, then a bow on the other side.
// Close to the ground the way through it is longest and only red gets through. s: distance from its middle, 1 = the edge.
float3 Ring(float3 d, float s, float size, float pixel)
{
    float tall = 0.0035, wide = max(tall, 0.8 * pixel / size), up = (s - 1) / wide; if (up > 12 || up < -4) return 0; // never thinner than a pixel, but dimmer instead
    float thick = exp(-max(up, 0)); float3 left = exp(-float3(0.3, 1.1, 2.6) * thick); float away = length(d - _SkySun.xyz) / size;
    float bow = 4 * pow(1 + away * away / 0.09, -1.5) + 18 * exp(-away * away / 0.006) + 0.32 / (1 + away * away * 1.6);
    return left * (thick * smoothstep(-1.5, 0.5, up) * bow * tall / wide * 2.4);
}
float4 Planet(float3 d, float pixel)
{
    float3 n, to = _PlanetAt.xyz, sun = _SkySun.xyz; float cover, size = _PlanetAt.w, at = dot(d, to);
    float behind = smoothstep(0.35, 0.8, dot(to, sun));                      // the sun stands behind it: then only the ring is lit
    float3 rim = float3(1, 0.45, 0.2), light = 0;
    if (Globe(d, to, size, pixel, n, cover))
    {
        float lod = max(0, log2(650 * pixel / size)), lit = dot(n, sun), edge = 1 - saturate(-dot(n, d)); float3 skin = PlanetSkin(n, lod);
        // Its picture has no heights, so light and dark stand in for them.
        float3 side = normalize(cross(n, abs(n.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0))), up = cross(side, n); const float e = 0.004; const float3 lum = float3(0.4, 0.4, 0.2);
        float here = dot(skin, lum); float2 slope = float2(dot(PlanetSkin(normalize(n + side * e), lod), lum) - here, dot(PlanetSkin(normalize(n + up * e), lod), lum) - here) * (_PlanetLook.z * 1.5);
        float bumped = dot(normalize(n - side * slope.x - up * slope.y), sun);
        float day = saturate(bumped) * smoothstep(-0.05, 0.15, lit) + 0.004;
        light = skin * (2.6 * day) + rim * (_PlanetLook.y * pow(edge, 4) * saturate(lit * 0.8 + 0.25) * 0.28 * (1 - behind));
    }
    float s = length(d - to * at) / size, halo = at > 0 ? exp(-max(0, s - 1) * 26) : 0; // the thin air that sticks out past its edge
    float3 at2 = normalize(d - to * at + 1e-6); light = light * cover + (1 - cover) * rim * (_PlanetLook.y * halo * saturate(dot(at2, sun) * 0.8 + 0.2) * 0.12 * (1 - behind));
    if (behind > 0 && at > 0) light += Ring(d, s, size, pixel) * (_PlanetLook.y * behind);
    return float4(light * _SkySunPower.rgb * (_PlanetLook.x * _PlanetLook.w / SKYPI), cover);
}
float Craters(float3 n, float size, float seed)
{
    float3 p = n * size + seed; int3 c = floor(p); float3 f = p - c; float h = 0;
    [unroll] for (int z = -1; z < 2; z++) [unroll] for (int y = -1; y < 2; y++) [unroll] for (int x = -1; x < 2; x++)
    {
        float3 k = c + int3(x, y, z), r = frac(sin(float3(dot(k, float3(127.1, 311.7, 74.7)), dot(k, float3(269.5, 183.3, 246.1)), dot(k, float3(113.5, 271.9, 124.6)))) * 43758.5453);
        float wide = 0.16 + 0.34 * r.x * r.y, far = length(int3(x, y, z) + r - f) / wide; h += (smoothstep(0, 1, far) - 1) * step(far, 1) * wide + wide * 0.5 * exp(-pow((far - 1) * 5, 2));
    }
    return h;
}
float MoonHigh(float3 n) { return Craters(n, 2.6, 7.3) + Craters(n, 6.1, 3.1) * 0.5 + Craters(n, 14.3, 11.7) * 0.25; }
float4 Moon(float3 d, float pixel)
{
    float3 n; float cover; if (_MoonLook.w <= 0 || !Globe(d, _MoonLook.xyz, _MoonLook.w, pixel, n, cover)) return 0;
    // Craters: bowls with a raised rim, at three sizes, on a ground coloured by the same picture as the planet, without its red.
    float h = MoonHigh(n); const float e = 0.006; float3 side = normalize(cross(n, abs(n.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0))), up = cross(side, n);
    float2 slope = float2(MoonHigh(normalize(n + side * e)), MoonHigh(normalize(n + up * e))) - h; float3 b = normalize(n - (side * slope.x + up * slope.y) * 9);
    float skin = dot(PlanetSkin(n.yzx, max(0, log2(650 * pixel / _MoonLook.w))), float3(0.5, 0.4, 0.1)), day = saturate(dot(b, _SkySun.xyz)) * smoothstep(-0.03, 0.1, dot(n, _SkySun.xyz));
    return float4(_SkySunPower.rgb * float3(1, 0.93, 0.92) * ((0.12 + 1.6 * skin + 0.25 * h) * (day + 0.004) * _PlanetLook.w / SKYPI) * cover, cover);
}
#endif
