// To the screen in HDR10. See hdr.h. Built into the plugin by tools/build-upscale.cmd.
cbuffer K : register(b0) { uint W, H; float White, Peak; uint Seed, Flags; float Gamma, Dark; uint Pattern; } // White: nits of the value 1. Dark: how far, in nits, the darkest parts are raised; black stays black. Pattern: what the player adjusts by, 1 for the peak, 2 for the dark. Flags: 1 = the game's own 8-bit picture, 2 = also the picture without HUD, 4 = keep a copy of the plain picture, 8 = only what was drawn onto the plain picture since
Texture2D<float4> Picture : register(t0), Bare : register(t1), Plain : register(t2);
RWTexture2D<unorm float4> Out : register(u0), OutBare : register(u1), Kept : register(u2);

float3 Pq(float3 nits) { float3 p = pow(saturate(nits / 10000), 0.1593017578125); return pow((0.8359375 + 18.8515625 * p) / (1 + 18.6875 * p), 78.84375); }
// Triangle shaped noise of one step of 10 bits, new every frame. The same for both pictures, or frame generation takes the difference for HUD.
float Hash(uint h) { h = (h ^ (h >> 16)) * 2654435769u; h = (h ^ (h >> 15)) * 2246822519u; h ^= h >> 13; return (h & 0xffffff) / 16777216.0; }
float3 Noise(uint2 p) { uint h = p.x * 1664525u + p.y * 22695477u + Seed * 1013904223u; return float3(Hash(h) + Hash(h + 1), Hash(h + 2) + Hash(h + 3), Hash(h + 4) + Hash(h + 5)) - 1; }
float Raised(float nits) { return Dark > 0 ? nits + Dark * (1 - exp(-4 * nits / Dark)) : nits; }
float4 Encode(float3 c, uint2 p)
{
    if (Dark > 0) { float l = max(dot(c, float3(0.2126, 0.7152, 0.0722)) * White, 1e-6); c *= Raised(l) / l; }
    c = max(0, float3(dot(c, float3(0.627404, 0.329283, 0.043313)), dot(c, float3(0.069097, 0.919540, 0.011362)), dot(c, float3(0.016391, 0.088013, 0.895595)))); // BT.709 colours in BT.2020
    return float4(saturate(Pq(min(c * White, Peak)) + (dot(c, 1) > 0 ? Noise(p) / 1023 : 0)), 1);
}
float3 Bent(float3 c) { return Gamma == 1 ? c : pow(max(c, 1e-7), Gamma); }
[numthreads(8, 8, 1)] void Main(uint2 p : SV_DispatchThreadID)
{
    if (p.x >= W || p.y >= H) return;
    if (Pattern && (Flags & 1))
    {
        // Two squares left of the settings window. Peak: the outer one asks for more than any screen can do, the inner one for the chosen peak; where they look the same, that is the peak. Dark: something very dark on black.
        float2 d = abs(float2(p) - float2(0.3 * W, 0.5 * H)) / H; float m = max(d.x, d.y);
        if (m < 0.14) { Out[p] = float4(Pq((Pattern == 1 ? (m < 0.07 ? Peak : 10000) : m < 0.07 ? Raised(0.05) : 0).xxx), 1); return; }
    }
    if ((Flags & 8) && all(Picture[p].rgb == Bare[p].rgb)) return; // menus of mods are drawn after everything else, straight onto the game's screen buffer
    if (Flags & 1) { float3 s = Picture[p].rgb; float4 o = Encode(s <= 0.04045 ? s / 12.92 : pow(abs(s + 0.055) / 1.055, 2.4), p); Out[p] = o; if (!(Flags & 8)) OutBare[p] = o; return; }
    uint2 q = uint2(p.x, H - 1 - p.y); Out[p] = Encode(Bent(Picture[q].rgb), p); if (Flags & 2) OutBare[p] = Encode(Bent(Bare[q].rgb), p); if (Flags & 4) Kept[p] = Plain[p];
}
