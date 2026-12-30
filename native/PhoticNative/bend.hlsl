// Bends an animated shape: moves every corner with its bones, as Unity does for the picture. The result is in the space of the shape at rest, so the
// object keeps its own position in the scene and everything known about the shape at rest still fits.
cbuffer Shape : register(b0) { uint count, posAt, posStride, posFormat, skinStride, weightAt, weightFormat, weights, boneAt, boneFormat, bones, boneCount; };
struct Bone { float4 x, y, z; };
StructuredBuffer<Bone> Bones : register(t0);
RWByteAddressBuffer Rest : register(u0);
RWByteAddressBuffer Skin : register(u1);
RWByteAddressBuffer Bent : register(u2);

// Formats use Unity's VertexAttributeFormat numbers: 0 float, 1 half, 2/3 8 bits, 4/5 16 bits as shares; 6/7 8 bits, 8/9 16 bits, 10/11 32 bits as whole numbers.
uint Size(uint f) { return f == 0 || f >= 10 ? 4 : f == 2 || f == 3 || f == 6 || f == 7 ? 1 : 2; }
uint Raw(RWByteAddressBuffer b, uint at, uint size) { uint w = b.Load(at & ~3u) >> ((at & 3) * 8); return size == 4 ? w : size == 2 ? w & 0xffff : w & 0xff; }
float Number(RWByteAddressBuffer b, uint at, uint f)
{
    uint r = Raw(b, at, Size(f));
    if (f == 0) return asfloat(r);
    if (f == 1) return f16tof32(r);
    if (f == 2) return r / 255.0;
    if (f == 3) return max(float(int(r << 24) >> 24) / 127.0, -1);
    if (f == 4) return r / 65535.0;
    return max(float(int(r << 16) >> 16) / 32767.0, -1);
}

[numthreads(64, 1, 1)]
void Bend(uint3 id : SV_DispatchThreadID)
{
    uint v = id.x; if (v >= count) return;
    uint at = posAt + v * posStride, size = Size(posFormat), skin = v * skinStride;
    float4 p = float4(Number(Rest, at, posFormat), Number(Rest, at + size, posFormat), Number(Rest, at + size * 2, posFormat), 1);
    float3 sum = 0; float all = 0;
    for (uint i = 0; i < max(bones, 1); i++)
    {
        float w = weights == 0 ? (i == 0 ? 1 : 0) : i < weights ? Number(Skin, skin + weightAt + i * Size(weightFormat), weightFormat) : 0;
        if (w <= 0) continue;
        uint b = Raw(Skin, skin + boneAt + i * Size(boneFormat), Size(boneFormat)); if (b >= boneCount) continue;
        Bone m = Bones[b]; sum += w * float3(dot(m.x, p), dot(m.y, p), dot(m.z, p)); all += w;
    }
    Bent.Store3(v * 12, asuint(all > 0 ? sum / all : p.xyz));
}
