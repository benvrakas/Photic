// No visible repeats: the same texture, but in patches that are each shifted by another random amount, and blended where they meet. Nothing new is painted, it only never lies the same way twice.
// The patches are six-sided and each has a shift of its own. scene.hlsli has a copy of Corners and Shift for the rays; both must stay alike. The patches come out of the place alone, so colour, bumps and heights always use the same ones.
#ifndef PHOTIC_VARIED
#define PHOTIC_VARIED
static const float kPatch = 1; // size of a patch, in repeats of the texture. Larger than 1, the same thing shows twice within one patch
uint Mixed(uint h) { h = h * 747796405u + 2891336453u; h = ((h >> ((h >> 28) + 4)) ^ h) * 277803737u; return (h >> 22) ^ h; }
float2 Shift(int2 corner) { uint x = Mixed((uint)corner.x + Mixed((uint)corner.y)); return float2(x & 0xffff, x >> 16) / 65536.0; }
// Which corners of a net of equal triangles are near, and how near (they add up to 1). The net is bent a little, so no straight edges show.
void Corners(float2 uv, out float3 w, out int2 a, out int2 b, out int2 c)
{
    float2 q = uv / kPatch; q += 0.06 * sin(q.yx * float2(5.1, 4.7) + float2(1, 2)) + 0.036 * sin(q.yx * float2(11.3, 10.1) + q * float2(3.1, -2.9));
    q = float2(q.x - q.y * 0.57735027, q.y * 1.15470054); int2 i = (int2)floor(q); float2 f = q - floor(q); bool far = f.x + f.y > 1;
    w = far ? float3(f.x + f.y - 1, 1 - f.y, 1 - f.x) : float3(1 - f.x - f.y, f.x, f.y); a = far ? i + 1 : i; b = i + int2(1, 0); c = i + int2(0, 1);
}
struct Two { float2 a, b; float t; }; // the two patches that meet here, and how much of the second
Two Patches(float2 uv, float on)
{
    Two o; o.a = o.b = 0; o.t = 0;
    if (on > 0)
    {
        float3 w; int2 a, b, c; Corners(uv, w, a, b, c);
        if (w.y > w.x) { w = w.yxz; int2 k = a; a = b; b = k; } if (w.z > w.x) { w = w.zyx; int2 k = a; a = c; c = k; } if (w.z > w.y) { w = w.xzy; int2 k = b; b = c; c = k; }
        // Only the two nearest are painted. The second has faded out where a third one takes its place, so two are enough and no seam shows.
        o.a = Shift(a); o.b = Shift(b); o.t = smoothstep(0.3, 0.7, (w.y - w.z) / max(w.x + w.y - 2 * w.z, 1e-5));
    }
    return o;
}
// Two pictures over each other are paler than one. This brings the contrast back.
float Bolder(float t) { return 1 / sqrt(t * t + (1 - t) * (1 - t)); }
#endif
