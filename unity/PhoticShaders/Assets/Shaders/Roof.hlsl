// What keeps the rain off (Roofs.cs): the highest solid thing at every place around the player, and the boxes of vehicles.
#ifndef ROOF
#define ROOF
Texture2D<float> _Roofs; SamplerState roofLinearRepeatSampler; float _RoofsPerMetre; float4x4 _DryInto[5]; float4 _DryLow[5], _DryHigh[5]; // low w: 1 = there is one
// Whether no rain gets to a place. The highest of the four points around it counts, or a strip along the inside of every wall would be open to the sky.
bool Sheltered(float3 p)
{
    float4 t = _Roofs.GatherRed(roofLinearRepeatSampler, p.xz * _RoofsPerMetre); if (max(max(t.x, t.y), max(t.z, t.w)) > p.y) return true;
    [unroll] for (int i = 0; i < 5; i++) if (_DryLow[i].w > 0) { float3 q = mul(_DryInto[i], float4(p, 1)).xyz; if (all(q > _DryLow[i].xyz) && all(q < _DryHigh[i].xyz)) return true; }
    return false;
}
#endif
