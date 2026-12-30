// The HUD in a made picture. AMD's code only sees the world; this lays the HUD over it, with the world of the made picture behind see-through parts. See SeeThrough.cs. Built into the plugin by tools/build-upscale.cmd.
// The screen's pictures are 8 bits or HDR10. The HUD was mixed with evenly rising light, so they are turned back into that first, by the steps of hdr.hlsl or the game's Gamma option in reverse.
cbuffer K : register(b0) { uint W, H, Hdr; float Gamma, Dark, HudWhite; } // Gamma: 1 / the game's option. Dark: see hdr.hlsl. HudWhite: nits of the HUD's white
Texture2D<float4> Real : register(t0), Bare : register(t1), Black : register(t2), White : register(t3); // the real picture, the one without HUD; the HUD on black and on white, bottom first
RWTexture2D<unorm float4> Made : register(u0);

float3 Light(float3 s)
{
    if (!Hdr) return pow(s <= 0.04045 ? s / 12.92 : pow(abs(s + 0.055) / 1.055, 2.4), 1 / Gamma);
    float3 p = pow(saturate(s), 1 / 78.84375), c = 10000 * pow(max(p - 0.8359375, 0) / (18.8515625 - 18.6875 * p), 1 / 0.1593017578125);
    c = max(0, float3(dot(c, float3(1.660491, -0.587641, -0.072850)), dot(c, float3(-0.124550, 1.132900, -0.008349)), dot(c, float3(-0.018151, -0.100579, 1.118730)))); // BT.2020 colours in BT.709
    float l = dot(c, float3(0.2126, 0.7152, 0.0722));
    if (Dark > 0 && l > 0) { float n = max(l - Dark, l / 5); for (int i = 0; i < 4; i++) { float e = exp(-4 * n / Dark); n -= (n + Dark * (1 - e) - l) / (1 + 4 * e); } c *= max(n, 0) / l; }
    return pow(c / HudWhite, 1 / Gamma);
}
float3 Screen(float3 c)
{
    c = pow(max(c, 0), Gamma); if (!Hdr) { c = saturate(c); return c <= 0.0031308 ? c * 12.92 : 1.055 * pow(c, 1 / 2.4) - 0.055; }
    c *= HudWhite; float l = dot(c, float3(0.2126, 0.7152, 0.0722)); if (Dark > 0 && l > 0) c *= (l + Dark * (1 - exp(-4 * l / Dark))) / l;
    c = max(0, float3(dot(c, float3(0.627404, 0.329283, 0.043313)), dot(c, float3(0.069097, 0.919540, 0.011362)), dot(c, float3(0.016391, 0.088013, 0.895595))));
    float3 p = pow(saturate(c / 10000), 0.1593017578125); return pow((0.8359375 + 18.8515625 * p) / (1 + 18.6875 * p), 78.84375);
}
[numthreads(8, 8, 1)] void Main(uint2 p : SV_DispatchThreadID)
{
    if (p.x >= W || p.y >= H) return; uint2 q = uint2(p.x, H - 1 - p.y); float3 real = Real[p].rgb, bare = Bare[p].rgb, hud = Black[q].rgb, through = saturate(White[q].rgb - hud), world = Light(bare);
    if (all(real == bare)) return;                                          // no HUD here
    // The HUD over the world has to give the real picture. If not, something was drawn on top of everything, such as a menu of a mod: it stands still, with what is behind it.
    float3 made = Made[p].rgb; if (all(made == bare) || any(abs(Screen(hud + through * world) - real) > (Hdr ? 4.0 / 1023 : 3.0 / 255))) { Made[p] = float4(real, 1); return; }
    Made[p] = float4(Screen(Light(real) + through * (Light(made) - world)), 1);
}
