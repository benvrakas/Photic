// What a wet surface looks like, for Wet.shader. Patterns are in metres in the thing's own space, so they stick to it.
float4 Hash4(int2 p, uint k) { uint2 q = (uint2)(p + 100000); uint4 h = (q.x * 1597334673u ^ q.y * 3812015801u ^ k * 2798796415u) * uint4(1u, 1979697957u, 3370838171u, 2654435769u); h ^= h >> 15; h *= 2246822519u; h ^= h >> 13; h *= 3266489917u; h ^= h >> 16; return (h >> 8) / 16777216.0; }
Texture3D<float> _WetNoise; float Lump(float3 p) { float3 c = floor(p), f = p - c; return _WetNoise.SampleLevel(trilinearRepeatSampler, (c + f * f * (3 - 2 * f) + 0.5) / 64, 0); } // smooth noise, 0 to 1; from a picture of 64 x 64 x 64 chance numbers
float Line(float x, float own) { float c = floor(x), f = x - c; f = f * f * (3 - 2 * f); return lerp(Hash4(int2(c, 0), (uint)own).x, Hash4(int2(c + 1, 0), (uint)own).x, f); }
// Shapes of water. xy: how the surface of the water leans, along p; z: how much water, 0 to 1.
// Thin streams that wind down a wall. Every column has one at most, in pieces with round ends that slide down; thicker and thinner on the way. much: share of the columns that have one.
float3 Streams(float2 p, float wide, float much, float t, uint own)
{
    float x = p.x / wide; int c = floor(x); float4 h = Hash4(int2(c, 7), own); float there = smoothstep(0, 0.15, much * 1.15 - h.x); if (there <= 0) return 0;
    float y = p.y / wide, middle = 0.5 + 0.16 * sin(y * (0.55 + 0.4 * h.y) + h.z * 6.28) + 0.07 * sin(y * 1.9 + h.w * 6.28); uint line_ = own * 131 + (uint)(c + 50000) * 7;
    float along = y * 0.14 + t * (0.4 + 0.6 * h.z); int part = floor(along); float4 e = Hash4(int2(c, part), own + 5); along -= part; float left = min(along - 0.03 - 0.2 * e.y, 0.97 - 0.35 * e.z - along) / 0.14; if (e.x > 0.8 || left <= 0) return 0; // left: how far it is to the end of the piece
    float r = there * (0.05 + 0.06 * h.w) * (0.6 + 0.8 * Line(y * 0.9 + t * (1.2 + 2 * h.z), line_)); float cap = 1 - saturate(left / max(r, 1e-4)); r *= sqrt(1 - cap * cap); float d = (x - c - middle) / max(r, 1e-4), up = saturate(1 - d * d); return float3(up > 0 ? d : 0, 0, sqrt(up)) * there;
}
// Drops on hulls and glass, painted once as a square whose edges fit together (Wet.shader, pass 2). As the drops on the diver's mask (MaskWater.shader): one to three bulges that add up, so the outline is lumpy and there is no tail, and one lens however lumpy.
// rg: where in the whole drop, b: how high the bulge is, a: how large the drop is.
#define kDropTile 0.35 // metres
float4 PaintDrops(float2 uv)
{
    float sum = 0, size = 0; float2 from = 0; const float3 cells = float3(14, 34, 76), many = float3(0.42, 0.55, 0.6), large = float3(1, 0.5, 0.2);
    [loop] for (int g = 0; g < 3; g++)
    {
        float2 q = uv * cells[g]; int2 c = floor(q);
        [loop] for (int k = 0; k < 9; k++)
        {
            int2 t = c + int2(k % 3, k / 3) - 1, wrap = t - (int)cells[g] * (int2)floor((t + 0.5) / cells[g]); float4 h = Hash4(wrap, g * 8 + 1), b = Hash4(wrap, g * 8 + 2); float2 place = (wrap + 0.5) / cells[g]; // in clusters, with bare places between them
            float dense = 0.5 + 0.5 * sin(6.2831853 * (place.x * 2 + 0.3 * sin(6.2831853 * place.y))) * sin(6.2831853 * (place.y * 3 + 0.2 * sin(6.2831853 * place.x * 2))); if (h.z > many[g] * (0.35 + 0.9 * dense)) continue;
            float2 middle = 0.3 + 0.4 * h.xy; float r = lerp(0.18, 0.42, h.w * h.w), rank = large[g] * (0.6 + 0.4 * r / 0.42);
            [loop] for (int j = 0; j < 3; j++)
            {
                float4 e = Hash4(wrap * 3 + j, g * 8 + 3); if (j && e.w > 0.65) continue; float s, o; sincos(e.x * 6.2831853, s, o); float2 off = j ? float2(o, s * 1.2) * r * (0.35 + 0.35 * e.y) : 0; float own = r * (j ? 0.45 + 0.35 * e.z : 1);
                float2 d = (q - t - middle - off) / own; float up = saturate(1 - dot(d, d)); up *= up; sum += up; size += up * rank; from += up * (q - t - middle) / r;
            }
        }
    }
    if (sum <= 0) return float4(0.5, 0.5, 0, 0); float bulge = sqrt(sum); return float4(saturate(0.5 + 0.5 * from / sum * saturate(bulge * 4)), saturate(bulge / 1.25), size / sum);
}
struct Drop { float2 lean; float on, edge; }; // lean: which way the surface of the water leans, along p, 1 at the rim; edge: 1 at the outline
// much: 1 = all of them; drying they shrink, the small ones go first. pixel: metres per pixel.
Drop DropsOn(float2 p, float size, float much, float pixel)
{
    Drop o = (Drop)0; if (much <= 0.01) return o; float tile = kDropTile * size, lod = log2(max(pixel / tile * 1024, 1)) - 0.4; float4 s = _WetDrops.SampleLevel(trilinearRepeatSampler, p / tile, lod);
    float bulge = s.b * 1.25, from = lerp(1.35 - 0.75 * s.a, 0.32, saturate(much)); o.on = saturate((bulge - from) / (0.05 + 0.22 * saturate(lod)) + 0.5) * saturate(much * 6) * step(0.01, s.b); o.lean = (s.rg * 2 - 1) * o.on; o.edge = 1 - saturate((bulge - from) / 0.42); return o;
}
Drop AllDrops(float2 p, float much, float pixel, uint own) // two sizes of the same picture, turned against each other, so that nothing seems to repeat
{
    Drop a = DropsOn(p + own * 0.137, 1, much, pixel), b = DropsOn(mul(float2x2(0.8, 0.6, -0.6, 0.8), p) + own * 0.291, 2.3, much * 0.85, pixel); b.lean = mul(b.lean, float2x2(0.8, 0.6, -0.6, 0.8)); if (b.on >= a.on) return b; return a;
}
// Rings of raindrops in puddles.
float2 Rings(float2 at, float t, float hard)
{
    float2 sum = 0; [unroll] for (int l = 0; l < 2; l++)
    {
        float2 q = at / (0.27 + 0.16 * l) + l * 17.3; int2 c = floor(q); float4 own = Hash4(c, l + 51); float when = t * (1.2 + 0.5 * own.z) + own.x * 7, slot = floor(when), age = when - slot; float4 r = Hash4(c, (uint)slot * 2 + 61 + l); if (r.z > hard * 1.2) continue;
        float2 d = frac(q) - 0.5 - (r.xy - 0.5) * 0.4; float far = length(d), x = (far - age * 0.36) * 34; sum += d / max(far, 1e-3) * (cos(x) * exp(-x * x * 0.12) * (1 - age) * (1 - age) * smoothstep(0.5, 0.4, far));
    }
    return sum;
}
struct Water { float soaked, film, streams, beads, band, puddle, rings, sheet; }; // how much water the surface drank, how much stands on it, share covered by running streams, by drops; where it runs so thick that paint looks darker: the band of the waves, sheets of rain; 1 = a puddle; how hard it rains into it; a closed sheet of water, just after coming up
struct Skin { float3 color, shine, normal; float gloss; };
// l, n: place and normal of the surface in the thing's own space; out_: from there to the world. porous: 1 = sand and rock, 0 = paint and metal. pixel: metres per pixel.
void Dress(inout Skin s, Water w, float3 l, float3 n, float3 view, float3x3 out_, float porous, float pixel, float much, float t)
{
    float3 lean = 0; float wet = 0, lit = 0, smooth_ = 1 - porous;
    [branch] if ((w.streams + w.beads) * smooth_ > 0.01)
    {
        // From three sides, each as far as the surface faces it: on walls water runs, on level ground it stands in drops.
        float3 side = pow(abs(n), 4); side /= side.x + side.y + side.z; float far = saturate(pixel * 60 - 0.35), near = saturate(1.5 - pixel * 110) * smooth_, steep = saturate(2.6 - 2.8 * abs(n.y)); float2 wall = pow(abs(n.xz), 4); wall /= max(wall.x + wall.y, 1e-6);
        [unroll] for (int k = 0; k < 3; k++)
        {
            float share = lerp(side[k], k == 0 ? wall.x : k == 2 ? wall.y : 0, steep * saturate(w.streams)); if (share < 0.05) continue; float2 p = k == 0 ? l.zy : k == 1 ? l.xz : l.xy; float3 a = 0;
            if (k != 1 && w.streams > 0.01) { a = Streams(p, 0.075, w.streams * 0.75, t, 11 + k) * (1 - far); float3 b = Streams(p, 0.31, w.streams * 0.7, t * 0.5, 21 + k); a = a.z > b.z * 0.7 ? a : b * float3(1, 1, 0.7); a *= steep * smooth_; }
            if (w.beads > 0.01 && near > 0) { Drop d = AllDrops(p, w.beads, pixel, 3 + k); float high = d.on * sqrt(saturate(1 - 0.8 * d.edge)) * near; if (high > a.z) a = float3(d.lean * near, high); }
            lean += (k == 0 ? float3(0, a.y, a.x) : k == 1 ? float3(a.x, 0, a.y) : float3(a.x, a.y, 0)) * share; wet += a.z * share;
            // Light from above gathers at the lower edge of a drop, its upper edge is dark, with the sky mirrored just below.
            lit += (k == 1 ? 0.3 * a.x : 0.75 * a.y + 0.45 * abs(a.x)) * step(0.01, a.z) * share;
        }
        wet *= smooth_;
    }
    float3 leans = mul(out_, lean) * smooth_; leans -= s.normal * dot(leans, s.normal); s.normal = normalize(s.normal + leans * 0.75 * min(much, 1.5));
    // Water in the pores of sand and rock keeps light inside: darker and richer in colour. On paint only the film counts, and most where it runs thick: the sky mirrored in it would make up for less.
    float3 drunk = max(0.68 * pow(max(s.color, 1e-3), 0.6), 0.25), coat = lerp(1, 0.66, w.film) * lerp(1, 0.6, w.band); s.color *= pow(lerp(1, lerp(coat, drunk, porous), w.soaked), much);
    s.color *= 1 - saturate(wet) * saturate(0.16 + 0.5 * lit) * min(much, 1.6);
    // Down steep rock water runs in thin, uneven sheets that glitter over its bumps.
    float sheet = 0; [branch] if (porous > 0.01 && w.streams > 0.01 && abs(n.y) < 0.85 && pixel < 0.06)
    {
        float3 q = float3(l.x * 2.6, l.y * 0.55 + t * 0.35, l.z * 2.6); sheet = smoothstep(0.46, 0.68, 0.7 * Lump(q) + 0.3 * Lump(l * float3(9, 3, 9) + float3(0, t * 1.6, 0))) * saturate(w.streams * 2) * porous * saturate(3.4 - 4 * abs(n.y)) * saturate(2 - pixel * 33);
        float3 r = float3(l.x * 34, l.y * 13 + t * 9, l.z * 34); s.normal = normalize(s.normal + float3(0, (Lump(r) - 0.5) * 0.7 * sheet * saturate(1.5 - pixel * 100), 0));
    }
    float amount = saturate(max(w.film, wet) * much), mirror = min(0.03 + 0.97 * pow(saturate(1 - dot(s.normal, view)), 5), lerp(0.6, 0.65, porous)) + (0.03 * w.film + 0.05 * w.band) * smooth_ + 0.22 * wet * saturate(0.35 + lit) * smooth_;
    mirror += 0.10 * sheet; float wide = lerp(0.94, 0.86 + 0.08 * sheet, porous);
    // Dry ground has no shine, and every point with some costs a ray for its mirror image (5 ms for a picture full of wet rock). So wet ground shines only where enough is mirrored to be seen.
    if (porous > 0.5) { amount *= smoothstep(0.05, 0.13, mirror); s.gloss = amount > 0.02 ? max(s.gloss, wide) : s.gloss; if (amount <= 0.02) amount = 0; } else s.gloss = lerp(s.gloss, max(s.gloss, wide), amount);
    s.shine += mirror * max(1, much) * (1 - saturate(s.shine)) * amount;
    [branch] if (w.puddle > 0.004)
    {
        // Still water on the ground: level whatever lies below, the ground seen dark through it, the sky mirrored more the flatter one looks.
        float deep = saturate(w.puddle * min(much, 1)); float2 r = w.rings > 0 && pixel < 0.02 ? Rings(l.xz, t, w.rings) * saturate(2 - pixel * 100) * 0.8 : 0; float3 level = normalize(float3(-r.x, 1, -r.y));
        s.color *= lerp(1, 0.6, deep); s.normal = normalize(lerp(s.normal, level, deep)); s.gloss = lerp(s.gloss, 0.985, deep); s.shine = lerp(s.shine, 0.02 + 0.98 * pow(saturate(1 - dot(s.normal, view)), 5), deep);
    }
}
// Water on a pane. bend: which way its surface leans, in the pane's own space, 1 at the rim of a drop; on: how much of the view it replaces; edge: 1 at its outline; sheet: water that covers the glass without drops, a slight bend only.
struct Pane { float3 bend, sheet; float on, edge, up; };
Pane OnPane(Water w, float3 l, float3 n, float pixel, float t)
{
    Pane o = (Pane)0; float3 side = pow(abs(n), 4); side /= side.x + side.y + side.z; float2 wall = pow(abs(n.xz), 4); wall /= max(wall.x + wall.y, 1e-6); float steep = saturate(2.6 - 2.8 * abs(n.y)), far = saturate(pixel * 60 - 0.35), near = saturate(1.6 - pixel * 90), best = 0;
    [unroll] for (int k = 0; k < 3; k++)
    {
        float share = lerp(side[k], k == 0 ? wall.x : k == 2 ? wall.y : 0, steep); if (share < 0.3) continue; share = saturate(share * 5 - 1.5); float2 p = k == 0 ? l.zy : k == 1 ? l.xz : l.xy; float2 lean = 0; float on = 0, edge = 0; // from one side only, or drops would lie on drops
        if (k != 1 && steep * w.streams > 0.01)
        {
            float3 a = Streams(p, 0.10, w.streams * 0.75, t, 71 + k) * (1 - far), b = Streams(p, 0.21, w.streams * 0.6, t * 0.7, 81 + k); if (b.z > a.z) a = b;
            on = saturate(a.z * 2.5) * steep; edge = saturate(a.x * a.x); lean = float2(a.x, 0) * steep;
        }
        // A stream takes the drops in its way along, so there are none under it.
        if (w.beads > 0.01 && near > 0) { Drop d = AllDrops(p, w.beads * lerp(1, 0.55, saturate(w.streams)), pixel, 7 + k); d.on *= near * (1 - on); if (d.on > on) { on = d.on; lean = d.lean; edge = d.edge; } }
        if (on * share <= best) continue; best = o.on = on * share; o.edge = edge; o.up = lean.y; o.bend = k == 0 ? float3(0, lean.y, lean.x) : k == 1 ? float3(lean.x, 0, lean.y) : float3(lean.x, lean.y, 0);
    }
    [branch] if (w.sheet > 0.05) // in rain there is none: it bent the frames behind a dome into wobbly lines
    {
        float3 q = float3(l.x * 9, l.y * 4 + t * 2.2, l.z * 9); float here = Lump(q); o.sheet = float3(Lump(q + float3(0.4, 0, 0)) - here, (Lump(q + float3(0, 0.4, 0)) - here) * 0.6, Lump(q + float3(0, 0, 0.4)) - here) * w.sheet;
    }
    return o;
}
