// The light that splashes, trails, dust (Effects.shader) and the smoke of big fires (Smoke.shader) get, per pixel. Set by EffectLight.cs.
// For the whole picture, under names of their own, because every such material reads them.
#define _SumLight _FxSumLight
#define _SumThrough _FxSumThrough
#define _VolumeDepth _FxDepth
#define _Move _FxMove
#define _LastX _FxLastX
#define _LastY _FxLastY
#define _LastZ _FxLastZ
#include "WaterGrid.hlsl"
#include "Heavens.hlsl"
#include "Air.hlsl"
Texture3D<float> _AirCells;                 // share of the sun that gets past ships, land and clouds, above the water (Air.compute)
Texture3D _FxLight;                         // the fog's light at a place (LightHere in volume.hlsl). Its second half: lamps, glow and bounced light in units of surfaces, share of the sun
float4 _FxOn;                               // 1 = the grid can be used; brightness
float4 _FxSunDir, _FxSunWet, _FxSunColor, _FxSunFade, _FxCast; // as in scene.hlsli. Cast: how the water's colour grows with distance and with the sun's way down
float4 _FxSky;                              // light of the whole sky
float4 _FxFire[16], _FxFireColor[16];        // big fires above the water: middle, size; colour
float _SkyFogDensity; float4 _SkyFogColor;
Texture3D _SmokeGrid; float4 _SmokeLow, _SmokeSize; // great columns of smoke (SmokeShade.cs): share of sun, sky and firelight that gets through, and what is seen of a place; the box: corner, w = 1: there is one; 1 / size
static float _Front = 1;                    // share of a place that the smoke before it leaves visible; for the order of puffs that is not kept otherwise
// w: 1 inside the box, falling to 0 at its edge.
float4 InSmoke(float3 at, out float inside)
{
    inside = 0; if (_SmokeLow.w <= 0) return 1; float3 q = (at - _SmokeLow.xyz) * _SmokeSize.xyz, e = min(q, 1 - q); inside = saturate(min(e.x, min(e.y, e.z)) * 24 + 0.5);
    return inside > 0 ? lerp(1, _SmokeGrid.SampleLevel(linearClampSampler, saturate(q), 0), inside) : 1;
}

// Lamps, glow and bounced light at a place counted from the eye, and the share of the sun that gets there.
float4 InGrid(float3 p)
{
    p += _Move.xyz; float d = max(dot(p, _LastZ.xyz), 0.05); float2 uv = (float2(dot(p, _LastX.xyz), dot(p, _LastY.xyz)) / d + float2(_LastX.w, _LastY.w) - 0.5) / _VolumeDepth.w + 0.5;
    float k = log(max(d, _VolumeDepth.x) / _VolumeDepth.x) / log(_VolumeDepth.y / _VolumeDepth.x), half1 = 0.5 / _VolumeDepth.z;
    return _FxLight.SampleLevel(linearClampSampler, float3(saturate(uv), 0.5 + 0.5 * clamp(k, half1, 1 - half1)), 0);
}
float SunInAir(float3 p)
{
    if (_AirOn.x <= 0 || _AirOn.w <= 0) return 1; float d = max(dot(p, _AirZ.xyz), 1e-3); float3 at = float3(float2(dot(p, _AirX.xyz), dot(p, _AirY.xyz)) / d + float2(_AirX.w, _AirY.w), log(max(d, _AirOn.y) / _AirOn.y) / _AirOn.z);
    return saturate(_AirCells.SampleLevel(linearClampSampler, saturate(at), 0) / max(_AirLook.x, 0.15)); // the clouds that dim the whole day are in the colour of the sun already
}
float3 SunHere(float3 at, float far)
{
    if (at.y >= _FxSunFade.w) return _FxSunColor.rgb; if (_FxSunDir.y >= -0.001) return 0;
    float way = (_FxSunFade.w - at.y) / -_FxSunWet.y, least = min(_FxSunFade.r, min(_FxSunFade.g, _FxSunFade.b));
    return _FxSunColor.rgb * _FxSunWet.w * exp(-way * lerp(_FxSunFade.rgb, least, exp(-far * _FxCast.x - way * _FxCast.y)));
}
float3 Taken(float3 light, float raise)
{
    // Water and dust are pale: they take on the light's colour in part. Close to a lamp the picture would only turn white.
    light = lerp(light, dot(light, float3(0.3, 0.5, 0.2)), 0.25) * 1.5; float most = max(light.r, max(light.g, light.b));
    // Wisps are thin: in weak light they could not be made out at all. They get more of it there, up to four times as much near darkness, and nothing where there is no light.
    light *= (raise > 0 ? clamp(raise * sqrt(0.6 / max(most, 1e-4)), 1, 4 * raise) : 1) * _FxOn.y; most = max(light.r, max(light.g, light.b));
    return most > 0.8 ? light * ((0.8 + 0.5 * (1 - exp((0.8 - most) / 0.5))) / most) : light;
}
// n: which way the puff bulges here, length 0 for flat things. thin: 1 where one looks through. shade: share of the sun left by the cloud itself. raise: 1 for wisps, which need more of weak light, 0 for smoke, above 1 for the thinnest.
float3 LightOn(float3 at, float3 p, float3 n, float thin, float shade, float raise, float puff = 0)
{
    // puff: radius of a round puff. The column's own shadow is looked up where the puff bulges to, not on its flat picture.
    float inside = 0; float4 column = puff > 0 ? InSmoke(at + n * puff * 0.5, inside) : 1; shade *= column.x; raise *= 1 - inside; _Front = max(column.w, 0.02);
    float far = length(p); bool wet = at.y < _FxSunFade.w; float3 q = p; q.y -= max(0, at.y - (_FxSunFade.w - 0.4)); // the grid ends at the sea: just above it, light is as just below
    float4 here = InGrid(q); if (!wet) { here.a = SunInAir(p); here.rgb *= saturate(1 - (at.y - _FxSunFade.w) / 8); }
    float3 to = -(wet ? _FxSunWet.xyz : _FxSunDir.xyz); float w = 0.5 + 0.5 * dot(n, to), through = pow(saturate(dot(p / max(far, 1e-3), to)), 6) * (0.5 + 1.5 * inside) * thin;
    float3 light = here.rgb + SunHere(at, far) * here.a * shade * (0.12 + 0.88 * w * w + through);
    if (!wet)
    {
        light += _FxSky.rgb * lerp(1, shade, 0.4 * (1 - inside)) * ((0.65 + 0.35 * n.y) * lerp(0.35, 1, max(here.a, inside)) * (0.2 + 0.8 * column.y)); // what keeps the sun away hides much of the sky as well
        for (int i = 0; i < 16; i++) { float3 d = _FxFire[i].xyz - at; float dd = dot(d, d), r = _FxFire[i].w * _FxFire[i].w; light += _FxFireColor[i].rgb * (r / (r + dd) * column.z) * (0.5 + 0.5 * dot(n, d) / sqrt(max(dd, 1e-4))); }
    }
    return Taken(light, raise);
}
// The water or the air in front. through: what the water lets through.
float3 BehindWater(float3 c, float3 at, float3 p, out float3 through)
{
    through = 1; float eye = _WorldSpaceCameraPos.y - _FxSunFade.w;
    if (eye <= 0 || at.y < _FxSunFade.w) { float3 light; At(p, light, through); c = c * through + light; }
    else if (_AirOn.x > 0) c = InAir(c, p, false);
    else c = lerp(_SkyFogColor.rgb, c, exp(-length(p) * _SkyFogDensity));
    return c;
}
