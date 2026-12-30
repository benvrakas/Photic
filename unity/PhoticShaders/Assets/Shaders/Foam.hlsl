// What foam looks like. The pattern is worked out at the start of the game (FoamPattern.cs), one tile that is looked up in several sizes at once, so that nothing seems to repeat.
// r: the order in which the water opens up when foam wears away, spread evenly, so foam of 0.3 covers three tenths of the water. a: the square of that; the card's averages of both tell how much of the pattern is too small to see.
// g: bubbles. b: large soft patches, spread evenly too.
Texture2D _FoamLace;
float4 _FoamSet;      // thickness, how much of the water old foam may cover, bubbles below the surface, how much light foam takes away
#define kLace 8.5     // metres of one tile
static const float2 kWind = float2(-0.765, -0.644);
float2 Downwind(float2 v) { return float2(dot(v, kWind), dot(v, float2(-kWind.y, kWind.x))); }
float Covered(float foam, float4 lace) { float soft = max(0.05, sqrt(3 * max(0, lace.a - lace.r * lace.r))); return saturate((foam - lace.r) / (2 * soft) + 0.5) * saturate(foam * 12); }
// More here and less there, but as much on average.
float Patchy(float foam, float patch) { return max(0, foam + foam * saturate(1.1 - foam) * (patch - 0.5) * 1.8); }
// Old foam is a thin net. However much of it there is, dark water stays between.
float OldMuch(float old) { return 0.5 * _FoamSet.y * (1 - exp(-2 * max(old, 0))); }

// at: metres, drifting along with the foam; dx, dy: how far the next pixels are away; worn: old foam in the lane of a hull, not drawn out by the wind; sun: where the sun stands.
struct FoamSkin { float cover, look, relief; }; // share of the water that is covered; how white; lit side or dark side of its bumps
FoamSkin FoamAt(float2 at, float2 dx, float2 dy, float fresh, float old, float worn, float3 sun)
{
    FoamSkin o = (FoamSkin)0; old = OldMuch(old); fresh = 1.4 - (1.4 - min(fresh, 1.4)) * (1 - OldMuch(worn)); if (fresh + old < 0.008) return o;
    float2 p = Downwind(at); dx = Downwind(dx); dy = Downwind(dy); float pixel = sqrt(length(dx) * length(dy)), sharp = log2(max(pixel, 1e-4) * 1024);
    #define SOFT(q, size) _FoamLace.SampleLevel(trilinearRepeatSampler, (q) / (size), max(0, sharp - log2(size)))
    bool close = pixel < 0.04; // the water is seen from above enough there; farther out the pattern would blur without the dear way to look it up
    float patch = SOFT(p, 38).b, white = 0, thick = 0, net = 0, film = 0, bubbles = 0, fine = 0;
    // Close by: single bubbles, and edges that are frayed.
    [branch] if (pixel < 0.02) { float2 d = SOFT(p, 1.3).rg - 0.5; float near = saturate(2 - pixel * 100); bubbles = d.y * near; fine = d.x * near * 0.22; }
    // Thick foam first: closed, with bumps that have a lit and a dark side.
    [branch] if (fresh > 0.008)
    {
        float4 lace; [branch] if (close) lace = SOFT(p, kLace); else lace = _FoamLace.SampleGrad(sampler_SeaSlope, p / kLace, dx / kLace, dy / kLace); float much = Patchy(fresh, patch); white = Covered(much - fine * saturate(much * 4), lace); thick = saturate(saturate((much - lace.r) * 0.8) + 0.5 * (0.6 - lace.r) - fine) * _FoamSet.x;
        [branch] if (pixel < 0.08) { float2 way = Downwind(sun.xz); way *= (0.035 + pixel) / max(length(way), 0.05); o.relief = (SOFT(p + way, kLace).r - lace.r) * 1.3 * _FoamSet.x * saturate(2 - pixel * 25); }
    }
    // The wind draws old foam out into streaks.
    [branch] if (old > 0.015)
    {
        float2 q = (p.yx + 3.7) / float2(8, 27); float4 lace; [branch] if (close) lace = _FoamLace.SampleLevel(trilinearRepeatSampler, q, max(0, sharp - 3.4)); else lace = _FoamLace.SampleGrad(sampler_SeaSlope, q, dx.yx / float2(8, 27), dy.yx / float2(8, 27));
        float much = Patchy(old, 1 - patch) - fine * saturate(old * 4); film = saturate((much - lace.r) * 2.2); net = Covered(much, lace) * (0.4 + 0.5 * film); // thin at its edges, where the water shows through
    }
    o.cover = 1 - (1 - white * 0.97) * (1 - net); o.look = lerp(0.58 + 0.16 * film, 0.72 + 0.36 * thick, white) * (1 + 0.45 * bubbles * (1 - 0.5 * saturate(thick))); o.relief *= white; return o;
}
// The share of the water that foam covers, for the light below it. wide: metres between the points that are asked for.
float FoamOver(float2 at, float fresh, float old, float worn, float wide)
{
    [branch] if (fresh + old + worn < 0.008) return 0;
    float2 p = Downwind(at); old = OldMuch(old); fresh = 1.4 - (1.4 - min(fresh, 1.4)) * (1 - OldMuch(worn)); float patch = _FoamLace.SampleLevel(trilinearRepeatSampler, p / 38, max(0, log2(wide * 1024 / 38))).b;
    return 1 - (1 - Covered(Patchy(fresh, patch), _FoamLace.SampleLevel(trilinearRepeatSampler, p / kLace, max(0, log2(wide * 1024 / kLace)))) * 0.97) * (1 - Covered(Patchy(old, 1 - patch), _FoamLace.SampleLevel(trilinearRepeatSampler, (p.yx + 3.7) / float2(8, 27), max(0, log2(wide * 1024 / 14)))) * 0.75);
}
