// Looks up our water fog, worked out for the last frame's camera (native/PhoticNative/volume.hlsl), at any point of the picture.
Texture3D _SumLight, _SumThrough; SamplerState linearClampSampler;
float4 _VolumeDepth, _UweVsWaterPlane, _Move, _LastX, _LastY, _LastZ; // depth: nearest, farthest, slices, how much wider the grid is

// The light's grid is twice as deep: its second half holds what the sun adds in each slice.
float4 SumLightAt(float3 at) { at.z = min(at.z, 1 - 0.5 / _VolumeDepth.z) * 0.5; return _SumLight.SampleLevel(linearClampSampler, at, 0); }
float3 SunPartAt(float3 at) { at.z = 0.5 + clamp(at.z, 0.5 / _VolumeDepth.z, 1 - 0.5 / _VolumeDepth.z) * 0.5; return _SumLight.SampleLevel(linearClampSampler, at, 0).rgb; }

float4 _FarHaze; float Haze(float d) { d = max(d - _FarHaze.x, 0); return _FarHaze.y * d * d * d; } // as in volume.hlsl
static float _Dusty, _ByLamps; // what At() found: how much dust lies on the way; how bright the part of the light is that comes from beams of lamps
// p: from the camera, in the world. The totals stand for the FAR side of each slice, hence the half slice. Before the first slice nothing has been added yet.
void At(float3 p, out float3 light, out float3 through)
{
    p += _Move.xyz;
    float far = length(p), d = max(dot(p, _LastZ.xyz), max(far * 0.05, 1e-3)), end = _VolumeDepth.y;
    float2 uv = float2(dot(p, _LastX.xyz), dot(p, _LastY.xyz)) / d + float2(_LastX.w, _LastY.w);
    uv = (uv - 0.5) / _VolumeDepth.w + 0.5;
    // Beside the grid, which only a view through bent glass reaches: the fog at its edge, over the same length of way.
    if (any(uv != saturate(uv))) { uv = saturate(uv); float2 side = (uv - 0.5) * _VolumeDepth.w / float2(length(_LastX.xyz), length(_LastY.xyz)); d = max(far / sqrt(1 + dot(side, side)), 1e-3); }
    // Seen from above the sea, the grid's totals count from where the view meets the water.
    float each = far / d, high = _UweVsWaterPlane.w - _Move.y; if (high > 0) d *= saturate(1 - high / max(-p.y, 1e-3));
    float k = log(max(d, _VolumeDepth.x) / _VolumeDepth.x) / log(end / _VolumeDepth.x) * _VolumeDepth.z, first = saturate(k);
    float3 at = float3(uv, (k - 0.5) / _VolumeDepth.z);
    float4 sum = SumLightAt(at) * first; light = sum.rgb; _ByLamps = sum.a;
    float4 all = _SumThrough.SampleLevel(linearClampSampler, at, 0); through = lerp(1, all.rgb, first); _Dusty = all.a * first;
    if (d > end)
    {
        // Behind the last slice the water goes on as it was there.
        float before = end * pow(end / _VolumeDepth.x, -4 / _VolumeDepth.z); at.z = (_VolumeDepth.z - 4.5) / _VolumeDepth.z;
        float3 l = SumLightAt(at).rgb, t = _SumThrough.SampleLevel(linearClampSampler, at, 0).rgb;
        float3 more = pow(saturate(through / max(t, 1e-7)), (min(d, 5000) - end) / (end - before));
        // It keeps the haze it had there, but the haze goes on thickening.
        if (_FarHaze.y > 0) { float a = far - (d - end) * each, on = min(d, 5000) - end, had = Haze(a); more *= exp(-(1 - smoothstep(0.25, 0.5, p.y / max(far, 1e-3))) * max(Haze(a + on * each) - had - (had - Haze(a - (end - before) * each)) / (end - before) * on, 0)); }
        // Light for each share of light lost. A view that leaves the water loses nothing in the last slices, and what is left there are rounding errors: divided by each other they were red, green or blue bars at the horizon (KI-95), as the haze makes them count in full.
        // So a hundredth of the whole way counts as well, which decides where the last slices say nothing.
        light += (max(light - l, 0) + 0.01 * light) / (max(t - through, 0) + 0.01 * (1 - through) + 0.005) * through * (1 - more);
        through *= more;
    }
}
// The fog up to a place, without the beams of lamps. What the water mirrored by the surface looks like is taken from the fog in other directions and on parts of the way (Sea.shader, Glass.shader). The even light of the water can be,
// but a lamp's beam stays where it is: it lights the clear water near the eye, too, and divided by the little that such water takes, it stood as a bright edge in the mirror (KI-85); from the horizon's row it was drawn up behind far plants (KI-87).
void Even(float3 p, out float3 light, out float3 through, out float3 lamps) { At(p, light, through); lamps = light * saturate(_ByLamps / max(dot(light, float3(0.2126, 0.7152, 0.0722)), 1e-6)); light -= lamps; }
