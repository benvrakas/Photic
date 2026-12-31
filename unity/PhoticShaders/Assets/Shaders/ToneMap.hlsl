// Turns light of any strength into what a screen can show. In: linear light, after exposure. Out: linear, 0 to 1.
// The game simply cuts every colour off at 1, so strong blue light becomes pale blue and then white.
float _PhoticCurve;      // 0 = cut off, as the game does; 1 = Natural; 2 = ACES; 3 = AgX; 4 = Custom
float4 _PhoticCustom;    // Custom: toe (below 0 = faded blacks, above 0 = deep blacks), where bright parts start to be held back, light that becomes white, 1 = colours stay, 0 = they turn white
float _PhoticHighlights; // Natural: 0 = bright parts stay strong until just before white, 2 = they are held back early

// The brightest of the three colours follows the curve and the other two keep their share of it, so colours stay what they are. Only very strong light turns whiter.
float3 Natural(float3 c)
{
    c *= 0.85; float most = max(c.r, max(c.g, c.b)), knee = lerp(0.85, 0.2, saturate(_PhoticHighlights / 2)); const float white = 12;
    if (most <= knee) return c;
    float t = (most - knee) / (1 - knee), end = (white - knee) / (1 - knee), now = knee + (1 - knee) * min(1, t * (1 + t / (end * end)) / (1 + t));
    float over = most - now; float3 heat = c <= knee ? c : knee + (1 - knee) * min(1, (c - knee) / (1 - knee) * (1 + (c - knee) / (1 - knee) / (end * end)) / (1 + (c - knee) / (1 - knee))); // each colour by itself
    // Strong red light turns orange, yellow and then white, as hot things do. Mixed with white like the others it was pink, and lava lost its pattern (KI-90).
    float warm = saturate((c.r - max(c.g, c.b)) / c.r * 2) * saturate(1 - 2 * c.b / max(c.g, 1e-4)); c *= now / most;
    return lerp(lerp(c, now, 1 - 1 / (1 + 0.05 * over)), heat, warm);
}
// Stephen Hill's fit of the film industry's ACES look.
float3 Aces(float3 c)
{
    c = float3(dot(c, float3(0.59719, 0.35458, 0.04823)), dot(c, float3(0.07600, 0.90834, 0.01566)), dot(c, float3(0.02840, 0.13383, 0.83777)));
    c = (c * (c + 0.0245786) - 0.000090537) / (c * (0.983729 * c + 0.4329510) + 0.238081);
    return saturate(float3(dot(c, float3(1.60475, -0.53108, -0.07367)), dot(c, float3(-0.10208, 1.10813, -0.00605)), dot(c, float3(-0.00327, -0.07276, 1.07602))));
}
// Benjamin Wrensch's fit of Troy Sobotka's AgX, with a little more contrast and colour than its flat base look.
float3 AgX(float3 c)
{
    c = float3(dot(c, float3(0.842479062253094, 0.0784335999999992, 0.0792237451477643)), dot(c, float3(0.0423282422610123, 0.878468636469772, 0.0791661274605434)), dot(c, float3(0.0423756549057051, 0.0784336, 0.879142973793104)));
    float3 x = saturate((log2(max(c, 1e-10)) + 12.47393) / 16.5), x2 = x * x, x4 = x2 * x2;
    c = 15.5 * x4 * x2 - 40.14 * x4 * x + 31.96 * x4 - 6.868 * x2 * x + 0.4298 * x2 + 0.1191 * x - 0.00232;
    c = pow(max(c, 0), 1.2); c = lerp(dot(c, float3(0.2126, 0.7152, 0.0722)).xxx, c, 1.25);
    c = float3(dot(c, float3(1.19687900512017, -0.0980208811401368, -0.0990297440797205)), dot(c, float3(-0.0528968517574562, 1.15190312990417, -0.0989611768448433)), dot(c, float3(-0.0529716355144438, -0.0980434501171241, 1.15107367264116)));
    return saturate(pow(max(c, 0), 2.2));
}
// Every part of the curve is the player's choice.
float3 Shoulder(float3 x) { float s = min(_PhoticCustom.y, 0.98), w = max(_PhoticCustom.z, 1.001), end = (w - s) / (1 - s); float3 t = max(x - s, 0) / (1 - s); return x <= s ? x : s + (1 - s) * min(1, t * (1 + t / (end * end)) / (1 + t)); }
float3 Custom(float3 c)
{
    float most = max(max(c.r, max(c.g, c.b)), 1e-5); c = lerp(Shoulder(c), c * (Shoulder(most.xxx).x / most), _PhoticCustom.w);
    float toe = _PhoticCustom.x; if (toe > 0) c *= lerp(1, c / (c + 0.06), toe); else c = lerp(c, 0.045 + c * 0.955, -toe * exp(-c * 6));
    return saturate(c);
}
// HDR: how many times brighter than on an ordinary screen this light may be. 1 in the shadows and middle tones, so the picture stays the same there; what an ordinary screen has to hold back goes on up to the
// brightest the screen can show. All curves and colour settings above work as always, and this comes on top of them. c: the light before the curve.
float _PhoticRoom; // the screen's peak compared with white; 1 = ordinary screen
float Held(float x, float knee, float top) { float t = max(x - knee, 0) / (top - knee), end = (max(12, 4 * top) - knee) / (top - knee); return x <= knee ? x : knee + (top - knee) * min(1, t * (1 + t / (end * end)) / (1 + t)); }
float Gain(float3 c)
{
    if (_PhoticRoom <= 1 || _PhoticCurve < 0.5) return 1;
    bool natural = _PhoticCurve < 1.5; float most = max(0, max(c.r, max(c.g, c.b))) * (natural ? 0.85 : 1), knee = natural ? lerp(0.85, 0.2, saturate(_PhoticHighlights / 2)) : 0.5;
    return Held(most, knee, _PhoticRoom) / max(Held(most, knee, 1), 1e-4);
}
float3 ToneMap(float3 c) { c = max(0, c); return _PhoticCurve < 0.5 ? saturate(c) : _PhoticCurve < 1.5 ? Natural(c) : _PhoticCurve < 2.5 ? Aces(c) : _PhoticCurve < 3.5 ? AgX(c) : Custom(c); }
