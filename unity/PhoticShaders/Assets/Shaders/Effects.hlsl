// The body of Effects.shader, and with FLAT defined also of Flat.shader, which draws some of these things anew (Flat.hlsl).
#include "UnityCG.cginc"
#include "EffectLight.hlsl"
float _UWE_EditorTime, _GlobalSeaLevel;
sampler2D _MainTex, _MainTex2, _DeformMap, _RefractMap, _CameraDepthTexture; float4 _MainTex_ST, _MainTex2_ST, _DeformMap_ST, _RefractMap_ST, _MainTex_Speed, _MainTex2_Speed, _DeformMap_Speed;
float4 _Color, _ColorStrength, _Scale, _Frequency, _Speed; float _Cutoff, _AlphaPow, _DeformStrength, _RefractStrength, _ClipOffset, _ClipFade, _FresnelFade, _FresnelPow, _SurfFade, _SeaLevel, _LocalFloodLevel, _InvFade, _WBOIT_WeightToggle, _WBOIT_WeightSharpness;
float4 _FxA;                                // the material's switches: soft edges, near clip, ends at the sea, ends at the water in a flooded room
float4 _FxB;                                // black is see-through, bent picture, scrolling, second picture
float4 _FxC;                                // power of alpha, bends what is behind, rim, noise of trails
float4 _FxTiles;                            // pictures in the sheet, across and down; 1 = each is a round puff; how much more weak light, for the thinnest wisps

#ifdef FLAT
struct In { float4 at : POSITION; float4 color : COLOR; float4 uv : TEXCOORD0; float4 middle : TEXCOORD1; float4 go : TEXCOORD2; float3 normal : NORMAL; }; // z, w of uv: two numbers of its own; middle, age (0 to 1); speed, size
#else
struct In { float4 at : POSITION; float4 color : COLOR; float2 uv : TEXCOORD0; float3 normal : NORMAL; };
#endif
struct V { float4 pos : SV_Position; float4 color : COLOR; float2 uv : TEXCOORD0; float4 screen : TEXCOORD1; float3 at : TEXCOORD2; float3 normal : TEXCOORD3; float3 view : TEXCOORD4;
#ifdef FLAT
    nointerpolation float4 own : TEXCOORD5; // two numbers of its own, age, size
#endif
};
struct Out { float4 none : SV_Target0; float4 sum : SV_Target1; float4 weight : SV_Target2; };
// For the game's way to lay see-through things over each other in any order.
Out Lay(float4 c, float2 bend, float z)
{
    Out o; o.none = 0; float w = (1 + _WBOIT_WeightToggle * (c.a * clamp(exp2(-z * _WBOIT_WeightSharpness * 1.442695), 0.01, 1) - 1)) * _Front;
    o.sum = float4(c.rgb * (c.a * w), c.a); o.weight = float4(w * c.a, bend, 0); return o;
}
#ifdef FLAT
#include "Flat.hlsl"
#endif

V Vert(In i)
{
    V o;
    if (_FxC.w > 0)
    {
        float3 p = mul(unity_ObjectToWorld, i.at).xyz; float t = (_UWE_EditorTime + _Time.y) * _Speed.x + _Speed.y * 1000;
        float3 r = abs(frac((dot(p, 1) * 0.333333 - t) * _Frequency.xyz + 0.5) * 2 - 1); r = (r * r * (3 - 2 * r) - 0.5) * _Scale.xyz; i.at.xyz += (1 - i.color.a) * mul((float3x3)unity_WorldToObject, r);
    }
    float4 at = mul(unity_ObjectToWorld, float4(i.at.xyz, 1)); o.at = at.xyz; o.pos = mul(UNITY_MATRIX_VP, at); o.screen = ComputeScreenPos(o.pos); float z = mul(UNITY_MATRIX_V, at).z; o.screen.z = -z;
    o.color = i.color; if (_FxA.y > 0) o.color.a *= saturate((-z - _ClipOffset - _ProjectionParams.y) / max(_ClipFade + _ClipOffset, 1e-4));
    o.uv = i.uv.xy; o.normal = i.normal;
#ifdef FLAT
    o.own = float4(i.uv.zw, i.middle.w, i.go.w);
#endif
    o.view = normalize(mul(unity_WorldToObject, float4(_WorldSpaceCameraPos, 1)).xyz - i.at.xyz); return o;
}

Out Frag(V i)
{
    // ---- The game's colour ----
    float4 c = i.color; float t = _UWE_EditorTime + _Time.y;
    if (_FxA.x > 0) c.a *= saturate((LinearEyeDepth(tex2Dlod(_CameraDepthTexture, float4(i.screen.xy / i.screen.w, 0, 0)).r) - i.screen.z) * _InvFade);
    if (_FxA.z + _FxA.w > 0) { float level = _FxA.w > 0 ? _LocalFloodLevel : _SeaLevel + _GlobalSeaLevel; c.a *= saturate(c.a - (i.at.y - level + _SurfFade) / _SurfFade); }
    if (_FxC.z > 0) { float k = abs(dot(normalize(i.view), i.normal)); c.a *= min(1, pow(max(_FresnelFade < 0 ? 1 - k : k, 1e-5), _FresnelPow) * abs(_FresnelFade)); }
    c *= _Color * 2; if (_FxC.x > 0) c.a = pow(max(c.a, 1e-6), _AlphaPow);
#ifdef FLAT
    if (_FlSet.x > 0) return Made(i, c * _ColorStrength);
#endif
    float2 uv = i.uv, ddxUv = ddx(i.uv), ddyUv = ddy(i.uv);
    if (_FxB.y > 0) uv += (tex2Dgrad(_DeformMap, uv * _DeformMap_ST.xy + _DeformMap_ST.zw + _FxB.z * frac(t * _DeformMap_Speed.xy), ddxUv * _DeformMap_ST.xy, ddyUv * _DeformMap_ST.xy).rg - 1) * _DeformStrength;
    c *= tex2Dgrad(_MainTex, uv * _MainTex_ST.xy + _MainTex_ST.zw + _FxB.z * frac(t * _MainTex_Speed.xy), ddxUv * _MainTex_ST.xy, ddyUv * _MainTex_ST.xy);
    if (_FxB.w > 0) c *= tex2Dgrad(_MainTex2, uv * _MainTex2_ST.xy + _MainTex2_ST.zw + _FxB.z * frac(t * _MainTex2_Speed.xy), ddxUv * _MainTex2_ST.xy, ddyUv * _MainTex2_ST.xy);
    c *= _ColorStrength; clip(c.a - _Cutoff); float whole = c.a; if (_FxB.x > 0) c.a *= saturate((c.r + c.g + c.b) / 3); else c = saturate(c); c.a = saturate(c.a); clip(c.a - 0.0005);

    // ---- Our light, and the water or air in front ----
    float3 p = i.at - _WorldSpaceCameraPos, through = 1; float far = length(p);
    if (_FxOn.x > 0)
    {
        float3 n = 0; float puff = 0, shade = 1;
        if (_FxTiles.z > 0)
        {
            // Out from the middle of the puff, in the world: found from how the distance to the middle changes from pixel to pixel, so it is right however the picture is turned.
            float2 q = frac(i.uv * _FxTiles.xy) * 2 - 1; float r = min(dot(q, q), 1); float2 gx = ddxUv * _FxTiles.xy * 2, gy = ddyUv * _FxTiles.xy * 2; float3 px = ddx(i.at), py = ddy(i.at);
            float3 out1 = px * (dot(q, gx) / max(dot(px, px), 1e-12)) + py * (dot(q, gy) / max(dot(py, py), 1e-12)); n = out1 * (sqrt(r) / max(length(out1), 1e-6)) - p / max(far, 1e-3) * sqrt(1 - r); n *= 0.9;
            if (_SmokeLow.w > 0 && i.at.y > _FxSunFade.w)
            {
                // Billows: smoke that is thicker a little towards the sun than here lies in its shade.
                puff = length(px) / max(length(gx), 1e-6); float3 to = -_FxSunDir.xyz; float2 step1 = (ddxUv * (dot(to, px) / max(dot(px, px), 1e-12)) + ddyUv * (dot(to, py) / max(dot(py, py), 1e-12))) * (puff * 0.07);
                float2 u = uv * _MainTex_ST.xy + _MainTex_ST.zw + _FxB.z * frac(t * _MainTex_Speed.xy), dx = ddxUv * _MainTex_ST.xy * 2, dy = ddyUv * _MainTex_ST.xy * 2; float4 a = tex2Dgrad(_MainTex, u, dx, dy), b = tex2Dgrad(_MainTex, u + step1 * _MainTex_ST.xy, dx, dy);
                shade = clamp(1 + (a.a - b.a) * 2.5, 0.4, 1.7);
                float in1; InSmoke(i.at, in1); c.rgb = lerp(c.rgb, sqrt(max(c.rgb, 0)) * 1.1, in1); // the game's colour is that of the finished, nearly black picture; what soot throws back is more, or light and shade would not show on it
            }
        }
        c.rgb *= LightOn(i.at, p, n, 1 - c.a, shade, max(_FxTiles.w, 1), puff); c.rgb = BehindWater(c.rgb, i.at, p, through);
    }
    if (_FxB.x > 0) c.a *= saturate(10 - 0.08 * far);

    float2 bend = 0; if (_FxC.y > 0) { float4 m = tex2D(_RefractMap, i.uv * _RefractMap_ST.xy + _RefractMap_ST.zw); bend = (float2(m.a * m.r, m.g) * 2 - 1) * _RefractStrength * through.g * saturate(whole); }
    return Lay(c, bend, i.screen.z);
}
