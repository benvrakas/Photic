// How the ground is painted. For Relief.shader (near, with real depth) and ReliefFar.shader (everything else). Needs V with world, normal, uv and sh.
float4 _Color, _SpecColor, _BorderTint; float _BorderBlendRange, _BorderBlendOffset, _IsOpaque, _TriplanarBlendRange, _InnerBorderBlendRange, _InnerBorderBlendOffset;
float3 Bumped(float4 t, float3 x, float3 y, float3 n) { float2 q = float2(t.a * t.r, t.g) * 2 - 1; return q.x * x + q.y * y + sqrt(1 - min(dot(q, q), 1)) * n; }
// One texture seen from three sides, w = share of each.
struct Sides { Two x, y, z; float3 dx, dy; }; // the patches on each side, and how fast the place changes from pixel to pixel
Sides Lay(float3 p, float3 dx, float3 dy, float3 w) { Sides o; o.x = Patches(p.yz, w.x > 0.004 ? _Vary.x : 0); o.y = Patches(p.xz, w.y > 0.004 ? _Vary.x : 0); o.z = Patches(p.yx, w.z > 0.004 ? _Vary.x : 0); o.dx = dx; o.dy = dy; return o; }
float4 Varied(sampler2D map, float2 uv, Two v, float2 dx, float2 dy)
{
    float4 a = 0, b = 0; [branch] if (v.t < 1) a = tex2Dgrad(map, uv + v.a, dx, dy); [branch] if (v.t > 0) b = tex2Dgrad(map, uv + v.b, dx, dy); if (v.t <= 0) return a; if (v.t >= 1) return b;
    float4 m = tex2Dlod(map, float4(0.5, 0.5, 0, 14)); return clamp(m + (lerp(a, b, v.t) - m) * Bolder(v.t), min(a, b), max(a, b)); // never darker or brighter than both, or cracks turn into black slits
}
float4 FromSides(sampler2D map, float3 p, float3 w, Sides s)
{
    float4 c = 0; [branch] if (w.x > 0.004) c += w.x * Varied(map, p.yz, s.x, s.dx.yz, s.dy.yz); [branch] if (w.y > 0.004) c += w.y * Varied(map, p.xz, s.y, s.dx.xz, s.dy.xz); [branch] if (w.z > 0.004) c += w.z * Varied(map, p.yx, s.z, s.dx.yx, s.dy.yx); return c;
}
float3 Bumps(sampler2D map, float3 p, float3 w, float3 n, Sides v)
{
    float3 s = sign(n), a = s.x * n.zyx * float3(-1, 1, 1), tall = s.y * n.yxz * float3(1, -1, 1), wide = s.y * n.xzy * float3(1, -1, 1), c = s.z * n.zyx;
    float3 b = 0; [branch] if (w.x > 0.004) b += Bumped(Varied(map, p.yz, v.x, v.dx.yz, v.dy.yz), a.yzx, a, n) * w.x; [branch] if (w.y > 0.004) b += Bumped(Varied(map, p.xz, v.y, v.dx.xz, v.dy.xz), tall, wide, n) * w.y;
    [branch] if (w.z > 0.004) b += Bumped(Varied(map, p.yx, v.z, v.dx.yx, v.dy.yx), c.zxy, c, n) * w.z; return normalize(b);
}
#ifdef CAPPED
sampler2D _CapTexture, _SideTexture, _SideBumpMap, _CapBumpMap, _SideSIGMap, _CapSIGMap; float4 _CapColor, _CapSpecColor; float _CapScale, _SideScale, _CapBorderBlendRange, _CapBorderBlendOffset, _CapBorderBlendAngle, _CapEmissionScale, _SideEmissionScale;
#else
sampler2D _MainTex, _BumpMap, _SIGMap; float _TriplanarScale, _EmissionScale;
#endif
#ifdef FLOWS
// Flowing lava, painted as "UWE/Terrain/TriplanarLavaFlow" does, without shifted patches. It is ours only so that it lies in exactly the same place as the other layers over the same triangles. The game's shader
// works the place out with other roundings, and the depth test then chose between rock and lava by chance, triangle by triangle (KI-88).
sampler2D _FlowTex, _FlowBumpMap, _FlowSIG, _FlowMap, _NoiseMap; float _FlowAmount, _Cycle, _Speed, _MaskSpeed, _FlowScale, _UWE_EditorTime;
float4 Three(sampler2D map, float3 p, float3 w) { return tex2D(map, p.xz) * w.y + tex2D(map, p.yz) * w.x + tex2D(map, p.yx) * w.z; }
float3 ThreeBumps(sampler2D map, float3 p, float3 w, float3 n)
{
    float3 s = sign(n), a = s.x * n.zyx * float3(-1, 1, 1), tall = s.y * n.yxz * float3(1, -1, 1), wide = s.y * n.xzy * float3(1, -1, 1), c = s.z * n.zyx;
    return normalize(Bumped(tex2D(map, p.xz), tall, wide, n) * w.y + Bumped(tex2D(map, p.yz), a.yzx, a, n) * w.x + Bumped(tex2D(map, p.yx), c.zxy, c, n) * w.z);
}
void Flow(float3 world, float3 n, out float4 c, out float3 bump, out float3 glow) // glow: share of the crust, glow of the crust, glow of the lava
{
    float3 w = n * n * 1.96; w *= w; w /= dot(w, 1); float time = _UWE_EditorTime + _Time.y; float3 q = float3(world.x, (world.y + time * 1.5) * 0.06, world.z), p = q * _TriplanarScale;
    // Two pictures of the lava take turns: each drifts for a while along the flow map and starts again while only the other is seen.
    float turn = Three(_NoiseMap, p, w).x * 2 + time / _Cycle, one = frac(turn), two = frac(turn + 0.5), k = one > 0.5 ? 2 * (1 - one) : 2 * one; float3 drift = (Three(_FlowMap, p, w).xyz - 0.5) * _Speed, a = p - drift * one, b = p + drift * two;
    float3 lava = lerp(Three(_FlowTex, b, w).rgb, Three(_FlowTex, a, w).rgb, k); c = Three(_MainTex, p, w); float sig = Three(_SIGMap, p, w).y;
    float m = lerp(Three(_NoiseMap, p * _FlowScale + time * _MaskSpeed, w).x, Three(_NoiseMap, (p * _FlowScale - time * _MaskSpeed) * 1.2, w).x, 0.5) * 1.5 - sig; m *= m; float crust = saturate(m * m * m * _FlowAmount);
    c.rgb = lerp(lava, c.rgb * _Color.rgb, crust); glow = float3(crust, sig, lerp(Three(_FlowSIG, b, w).y, Three(_FlowSIG, a, w).y, k));
    bump = lerp(lerp(ThreeBumps(_FlowBumpMap, b, w, n), ThreeBumps(_FlowBumpMap, a + 0.5 * _TriplanarScale, w, n), k), ThreeBumps(_BumpMap, p, w, n), crust);
}
#endif
struct G { float4 a : SV_Target0, b : SV_Target1, c : SV_Target2, d : SV_Target3; };
G Frag(V i)
{
    #ifdef LOD_FADE_CROSSFADE
    UnityApplyDitherCrossFade(i.at.xy);
    #endif
    float3 wx = ddx(i.world.xyz), wy = ddy(i.world.xyz); float3 n = i.normal, bump = n, spec; float4 c; float2 sig = 0; // as in the game, the normal is not made a full one again before it is used
    #ifdef FLOWS
    float3 glow; Flow(i.world.xyz, n, c, bump, glow); spec = 0; i.world.w = 0;
    #elif defined(CAPPED)
    float2 top = i.world.xz * _CapScale; float2 tx = wx.xz * _CapScale, ty = wy.xz * _CapScale; Two v = Patches(top, _Vary.x); float4 t = Varied(_CapTexture, top, v, tx, ty); float side = saturate((clamp(1 - (n.y + _CapBorderBlendOffset) * _CapBorderBlendAngle - t.a, -1, 1) + _CapBorderBlendRange) / (2 * _CapBorderBlendRange));
    float3 s = sign(n), tall = s.y * n.yxz * float3(1, -1, 1), wide = s.y * n.xzy * float3(1, -1, 1); c = t * _CapColor; spec = _CapSpecColor.rgb;
    #ifndef ALBEDO_ONLY
    bump = normalize(Bumped(Varied(_CapBumpMap, top, v, tx, ty), tall, wide, n));
    #ifdef UWE_SIG
    sig = Varied(_CapSIGMap, top, v, tx, ty).rg * float2(1, _CapEmissionScale);
    #endif
    #endif
    if (side > 0)
    {
        float3 w = pow(n * n * 1.96, _TriplanarBlendRange) * _TriplanarBlendRange, p = i.world.xyz * _SideScale; w /= dot(w, 1); Sides q = Lay(p, wx * _SideScale, wy * _SideScale, w); c = lerp(c, FromSides(_SideTexture, p, w, q) * _Color, side); spec = lerp(spec, _SpecColor.rgb, side);
        #ifndef ALBEDO_ONLY
        bump = normalize(lerp(bump, Bumps(_SideBumpMap, p, w, n, q), side));
        #ifdef UWE_SIG
        sig = lerp(sig, FromSides(_SideSIGMap, p, w, q).rg * float2(1, _SideEmissionScale), side);
        #endif
        #endif
    }
    #else
    float3 w = pow(n * n * 1.96, _TriplanarBlendRange) * _TriplanarBlendRange, p = i.world.xyz * _TriplanarScale; w /= dot(w, 1); Sides q = Lay(p, wx * _TriplanarScale, wy * _TriplanarScale, w); c = FromSides(_MainTex, p, w, q); c.rgb *= _Color.rgb; spec = _SpecColor.rgb;
    #ifndef ALBEDO_ONLY
    bump = Bumps(_BumpMap, p, w, n, q);
    #ifdef UWE_SIG
    sig = FromSides(_SIGMap, p, w, q).rg * float2(1, _EmissionScale);
    #endif
    #endif
    #endif
    float weak = 1 - i.uv.x; float r = _InnerBorderBlendRange, o = _InnerBorderBlendOffset; float inner = saturate((c.a - ((1 + r) / (1.01 - o) * (weak - o) - r)) / r); c.rgb = lerp(_BorderTint.rgb, c.rgb, inner) / (1 + max(i.world.w, 0)); // rays only know the flat ground, so this is how light misses the cracks
    G g; r = _BorderBlendRange; o = _BorderBlendOffset; float edge = saturate((c.a - ((1 + r) / (1.01 - o) * (weak - o) - r)) / r); bool solid = _IsOpaque > 0; float alpha = solid ? i.uv.y : edge;
    g.c = float4(bump * 0.5 + 0.5, solid ? 0 : edge); g.a = float4(c.rgb, alpha); g.b = float4(sig.x * spec, alpha); float3 light = sig.y * c.rgb;
    #ifdef FLOWS
    light = lerp(glow.z, glow.y * c.rgb, glow.x) * c.rgb * 4;
    #endif
    #ifdef ALBEDO_ONLY
    g.a.a = c.a; g.b = float4(0, 0, 0, c.a); g.d = float4(0, 0, 0, c.a); return g;
    #endif
    #ifdef LIGHTPROBE_SH
    light += c.rgb * max(0, i.sh + SHEvalLinearL0L1(float4(bump, 1)));
    #endif
    #ifndef UNITY_HDR_ON
    light = exp2(-light);
    #endif
    #if !defined(LIGHTPROBE_SH) && !defined(UWE_SIG) && !defined(FLOWS) && !defined(UNITY_HDR_ON)
    light = 1;
    #endif
    g.d = float4(light, alpha); return g;
}
