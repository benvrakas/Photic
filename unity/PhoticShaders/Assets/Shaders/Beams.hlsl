// Beams of sunlight in the water: how much more or less light than on average the waves send to every point along a view. For VolumeFog.shader, and for Glass.shader where the picture does not show the place. Needs WaterGrid.hlsl.
float4 _RippleAt, _RippleFar, _RippleSun; // middle of the wave map, 0, strength; way of the sunlight, height of the water
Texture2DArray<float> _RippleMap; float _PhoticSteep; // the usual slope of the waves
// As Beams() in native/PhoticNative/cache.hlsli, minus the average.
float One(float2 uv, float layer, float mip, float coarse) { float b = _RippleMap.SampleLevel(linearClampSampler, float3(uv + 0.5, layer), mip); b *= b / (1 + 0.19 * exp2(-mip - coarse)); b *= 13 / (12 + b); return max(-1, (b - 1) * _RippleAt.w); }
float Beam(float3 p, float wide)
{
    float deep = _RippleSun.w - p.y; if (deep <= 0) return 0;
    float2 at = p.xz + _RippleSun.xz * (deep / _RippleSun.y), near = (at - _RippleAt.xy) / 64, edge = saturate(4 * (0.5 - abs(near))); float share = edge.x * edge.y, sum = 0;
    if (share > 0) sum += share * One(near, 3, log2(max(wide, 0.125) * 8), 0);
    if (share < 1 && _RippleFar.z > 0) // the coarser map takes over where the fine one ends
    {
        float2 far = (at - _RippleFar.xy) / _RippleFar.z; edge = saturate(4 * (0.5 - abs(far))); share = (1 - share) * edge.x * edge.y; float points = 512 / _RippleFar.z;
        if (share > 0) sum += share * One(far, 7, log2(max(wide * points, 1)), 3 - log2(points));
    }
    return sum * min(deep, 1) * exp(-max(deep - 25, 0) / 30);
}
// The beams are added up along the whole view, whatever stands in it: how much light there is up to four places on the way. That is smooth from pixel to pixel, so half the size is enough, and each pixel then reads it at its own distance.
// (Added up only as far as the thing in view, at half size, far thin leaves were torn into blocks.)
// Seen from below at a flat angle the surface is a mirror, and the way goes on in it, down again. The beams there are the ones the eye would see as far below the horizon: without them every beam ended where it meets the surface, the far, narrow ones just above the horizon, and a band lay along it.
// Always added up over the same length, and what lies in the mirror counts less the steeper the view: with a length that changes from row to row, the steps drew ripples across the beams.
static const float3 BeamBright = float3(0.2126, 0.7152, 0.0722);
float BeamReach() { return max(70, _RippleFar.z * 0.5); }
// The first three places, as shares of the way in the water. The fourth is everything, what lies in the mirror too.
static const float3 BeamPlaces = float3(0.1, 0.35, 1);
float InMirror(float3 ray) { return ray.y > 0 ? smoothstep(0.5, 0.1, ray.y / length(ray)) : 0; }
// What the sun adds in a slice of the fog. q: from the eye, as the last frame's camera saw it.
float3 SunOn(float3 q, float k) { float3 was = q + _Move.xyz; float2 uv = float2(dot(was, _LastX.xyz), dot(was, _LastY.xyz)) / max(dot(was, _LastZ.xyz), 1e-3) + float2(_LastX.w, _LastY.w); return SunPartAt(float3((uv - 0.5) / _VolumeDepth.w + 0.5, k)); }
// By the water's own curve the beams stood out more from the side than on the way towards the sun, and there two to five times as much as the game's. The user wants it the other way round, a little stronger than the game's (KI-76).
// So half of them from the side, and four fifths towards the sun. All of them at noon: straight down they were hardly stronger than the game's.
float BeamTurn(float3 ray) { float3 sun = -normalize(_RippleSun.xyz); return lerp(lerp(0.5, 0.8, smoothstep(0.2, 0.95, dot(normalize(ray), sun))), 1, smoothstep(0.85, 1, sun.y)); }
// ray: from the eye, one metre along the view. jitter: 0 to 1, where in each step the sample lies.
float4 BeamsBy(float3 ray, int steps, float jitter)
{
    if (_RippleAt.w <= 0 || _RippleSun.y > -0.05) return 0;
    float high = _UweVsWaterPlane.w, from = 0, top = 1e9, reach = BeamReach(), ratio = _VolumeDepth.y / _VolumeDepth.x, mirror = InMirror(ray); // top: how far the surface is
    if (high > 0) { if (ray.y >= 0) return 0; from = high / -ray.y; } else if (ray.y > 0) top = -high / ray.y;
    // The mirror is not flat. A slope of the waves turns what is mirrored by twice as much: up and down by all of that, to the sides less, the flatter the view. A beam that stands at a slant is smeared across its width by both, more with every metre behind the surface;
    // one that comes straight down only by the second. Mirrored as by a flat sea, slanting beams stood above the horizon as sharp angles.
    float smear = 2 * _PhoticSteep * length(ray) * length(float2(length(_RippleSun.xz) / -_RippleSun.y, ray.y / length(ray)));
    float end = log(reach / _VolumeDepth.x) / log(ratio); float4 places = min(reach, top) * float4(BeamPlaces, 1), sum = 0;
    for (int n = 0; n < steps; n++)
    {
        float k = (n + jitter) / steps * end, d = _VolumeDepth.x * pow(ratio, k); float3 q = ray * (from + d); float4 share = step(d, places); float wide = 0.12 + d * 0.006;
        if (d > top) { wide += smear * (d - top); q.y = -2 * high - q.y; k = log(max(dot(q + _Move.xyz, _LastZ.xyz), _VolumeDepth.x) / _VolumeDepth.x) / log(ratio); share = float4(0, 0, 0, mirror); }
        sum += dot(SunOn(q, k), BeamBright) * Beam(_WorldSpaceCameraPos + q, wide) * share;
    }
    // Times 2, so that they show at strength 1 as well as the game's own did. From above one looks along the beams and through the waves: far weaker than from the side.
    return sum * (2 * end * _VolumeDepth.z / steps * lerp(1, 0.3, saturate(high * 2)) * BeamTurn(ray));
}
// The beams up to a place at z, along the view, in colour. by: what BeamsBy() found for this view.
float3 BeamsUpTo(float4 by, float3 ray, float z)
{
    if (_RippleAt.w <= 0) return 0;
    float high = _UweVsWaterPlane.w, from = 0, top = 1e9; if (high > 0) { if (ray.y >= 0) return 0; from = high / -ray.y; } else if (ray.y > 0) top = -high / ray.y;
    float to = min(z, top), wet = min(BeamReach(), top), d = min(to - from, wet), x = d / wet; if (d <= 0) return 0;
    float3 l, t; At(ray * to, l, t);
    // Between two places the light grows fast at first and ever slower, as the fog lets less of it through. On a straight line the beams were up to 16 % too dark in front of near ground.
    const float3 places = BeamPlaces; float2 a = x < places.x ? 0 : x < places.y ? float2(places.x, by.x) : float2(places.y, by.y), b = x < places.x ? float2(places.x, by.x) : x < places.y ? float2(places.y, by.y) : float2(places.z, by.z);
    float lost = max(-log(max(dot(t, BeamBright), 1e-4)), 1e-3) / max(x, 1e-3), sum = lerp(a.y, b.y, saturate((1 - exp(-lost * (x - a.x))) / max(1 - exp(-lost * (b.x - a.x)), 1e-6)));
    float mirror = z > top ? InMirror(ray) : 0; if (z > top) sum = by.w; if (mirror > 0) { float3 l2, t2; At(float3(ray.x, -ray.y, ray.z) * 5000, l2, t2); l = lerp(l, l2, mirror); } // the hue of the water that the mirror shows
    // The bare sun is warmer than the water it lights up, and beams of its colour looked brown. They are lighter water, so they get most of their hue from the fog they stand in.
    float middle = max(d * 0.5, _VolumeDepth.x); float3 own = SunOn(ray * (from + middle), log(middle / _VolumeDepth.x) / log(_VolumeDepth.y / _VolumeDepth.x));
    return sum * lerp(own / max(dot(own, BeamBright), 1e-5), l / max(dot(l, BeamBright), 1e-5), 0.8);
}
