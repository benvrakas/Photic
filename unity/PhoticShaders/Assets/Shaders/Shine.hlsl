// How shine and gloss lie in the game's surface data. Its main shader stores the shine colour times (g + 2) / 50.3 and the gloss as g / 64, where g, from 2 to 256, says how sharp highlights are.
// Eight bits a channel end at 1, so from g = 64 on it is lost how sharp a surface is, and strong shine is cut off, channel by channel. Half of the alien buildings lies beyond that.
// While our light is on, Glossy.cs makes the game store less: 2 * (g / 2)^x in place of g, and y times the shine. Here both are put right again.
// Gloss is g / 64 everywhere else, so up to 4.
float4 _PhoticGloss; // x, y as above; x = 0: stored in the game's own way. The shiniest things are then taken to be twice as sharp as it can tell
float3 UnpackShine(float4 s, out float gloss)
{
    float g = max(s.a * 64, 0.5);
    if (_PhoticGloss.x > 0) { gloss = s.a > 0 ? min(exp2(1 + (log2(g) - 1) / _PhoticGloss.x) / 64, 4) : 0; return s.rgb * 50.2655 / ((g + 2) * _PhoticGloss.y); }
    gloss = s.a > 0.99 ? 2 : s.a; return s.rgb * 50.2655 / ((s.a > 0.99 ? 128 : g) + 2);
}
float4 PackShine(float3 shine, float gloss)
{
    float g = max(gloss * 64, 0.5), y = 1; if (_PhoticGloss.x > 0) { g = exp2(1 + _PhoticGloss.x * (log2(g) - 1)); y = _PhoticGloss.y; }
    return float4(shine * (g + 2) * y / 50.2655, min(g / 64, 1));
}
