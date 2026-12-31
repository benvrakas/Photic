// How enclosed the sea is around the camera (Calm.cs): 0 = open sea, 1 = deep in a cave. Past the map all is open sea: held on to at its edge, a cave there would draw a calm strip out to the horizon.
#ifndef CALM
#define CALM
Texture2D<float> _Calm; SamplerState calmLinearRepeatSampler; float4 _CalmAt; // camera x and z, 1 / metres of the map, 1 = something near is enclosed
float Enclosed(float2 at) { float much = 0; [branch] if (_CalmAt.w > 0) { float2 off = abs(at - _CalmAt.xy); much = saturate(_Calm.SampleLevel(calmLinearRepeatSampler, at * _CalmAt.z, 0)) * smoothstep(62, 54, max(off.x, off.y)); } return much; }
// Small ripples of water that no wind reaches. Their strength comes and goes in slow patches, and no length fits into another, so nothing repeats.
float4 _PoolSet; // strength of the ripples, seconds, 1 = pools have our surface, 1 = the map of wakes lies on a pool
float2 StillSlope(float2 at, float far)
{
    const float3 way[7] = { float3(0.80, 0.60, 1.3), float3(-0.38, 0.92, 2.1), float3(0.97, -0.26, 3.4), float3(-0.70, -0.71, 5.3), float3(0.10, 0.99, 8.1), float3(0.62, -0.78, 12.7), float3(-0.94, 0.34, 19.1) }; float2 s = 0; float t = _PoolSet.y;
    [unroll] for (int i = 0; i < 7; i++) { float k = way[i].z, patch_ = 0.6 + 0.4 * sin(dot(at, way[(i + 3) % 7].xy) * k * 0.13 + t * 0.21 + i * 2.3); s += way[i].xy * (cos(dot(at, way[i].xy) * k + t * sqrt(9.81 * k) * 0.55 + i * 1.7) * 0.010 * patch_ * saturate(1.5 - far * k * 0.006)); }
    return s * _PoolSet.x;
}
#endif
