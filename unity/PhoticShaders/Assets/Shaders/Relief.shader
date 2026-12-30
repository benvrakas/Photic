// The game's terrain shaders with real depth: triangles near the camera are split and moved to the height of the ground texture (Relief.compute). Follows "UWE/Terrain/Triplanar" and
// "UWE/Terrain/Triplanar with Capping". Several layers of ground lie on each other in the same triangles. Each corner knows how strong every one of them is there, so all layers move
// by the same height.
Shader "Hidden/Photic/Relief"
{
    Properties
    {
        _Color ("", Color) = (1,1,1,1) _SpecColor ("", Color) = (1,1,1,1) _MainTex ("", 2D) = "white" {} _BumpMap ("", 2D) = "bump" {} _SIGMap ("", 2D) = "black" {} _EmissionScale ("", Float) = 1 _TriplanarScale ("", Float) = 0.1
        _CapColor ("", Color) = (1,1,1,1) _CapSpecColor ("", Color) = (1,1,1,1) _CapTexture ("", 2D) = "white" {} _CapBumpMap ("", 2D) = "bump" {} _CapSIGMap ("", 2D) = "black" {} _CapEmissionScale ("", Float) = 1
        _SideTexture ("", 2D) = "white" {} _SideBumpMap ("", 2D) = "bump" {} _SideSIGMap ("", 2D) = "black" {} _SideEmissionScale ("", Float) = 1 _CapScale ("", Float) = 0.1 _SideScale ("", Float) = 0.1
        _CapBorderBlendRange ("", Float) = 0.1 _CapBorderBlendOffset ("", Float) = 0 _CapBorderBlendAngle ("", Float) = 1 _TriplanarBlendRange ("", Float) = 2 _InnerBorderBlendRange ("", Float) = 0.5 _InnerBorderBlendOffset ("", Float) = 1
        _BorderTint ("", Color) = (1,1,1,1) _BorderBlendRange ("", Float) = 0.5 _BorderBlendOffset ("", Float) = 0 _Gloss ("", Float) = 0.5 _ZWrite ("", Float) = 0 _ColorMask ("", Float) = 14 _BlendSrcFactor ("", Float) = 5 _BlendDstFactor ("", Float) = 10
        _IsOpaque ("", Float) = 0 _AlphaTestValue ("", Float) = 0 _EnableSIG ("", Float) = 0 _Capped ("", Float) = 0
        _FlowTex ("", 2D) = "white" {} _FlowBumpMap ("", 2D) = "bump" {} _FlowSIG ("", 2D) = "white" {} _FlowMap ("", 2D) = "white" {} _NoiseMap ("", 2D) = "black" {} _FlowAmount ("", Float) = 0.5 _Cycle ("", Float) = 1 _Speed ("", Float) = 0.05 _MaskSpeed ("", Float) = 0.05 _FlowScale ("", Float) = 0.4
    }
    CGINCLUDE
    #pragma target 5.0
    #include "UnityCG.cginc"
    #include "UnityStandardUtils.cginc"
    #include "Varied.hlsl"
    float4 _Vary; // x: 1 = break up repeating textures
    // ---- the shared height ----
    struct Kind { float4 map, cap; }; // which height map for the sides and for the top (below 0 = none), their sizes; how the top begins (range, offset, angle), sharpness between the sides. map.x = -2: something that flows, everything stays flat there
    StructuredBuffer<Kind> _ReliefKinds; Texture2DArray<float> _ReliefHeights; SamplerState trilinearRepeatSampler;
    float4 _Relief;  // depth (1 = as the bump map says), most it moves in metres, from where it fades and where it ends in metres from the camera
    float _ReliefDark; // how dark cracks are
    float4 _ReliefEye; // the main camera: shadows must move the same way; w = triangles per radian
    float Height(float map, float2 uv, float scale, float lod)
    {
        if (map < 0) return 0; uv *= scale; float l = max(lod + log2(max(256 * scale, 1e-4)), 0); Two v = Patches(uv, _Vary.x); float h = 0;
        if (v.t < 1) h += (1 - v.t) * _ReliefHeights.SampleLevel(trilinearRepeatSampler, float3(uv + v.a, map), l);
        if (v.t > 0) h += v.t * _ReliefHeights.SampleLevel(trilinearRepeatSampler, float3(uv + v.b, map), l);
        return h * Bolder(v.t) / max(scale, 1e-3);
    }
    float KindHeight(Kind k, float3 p, float3 n, float lod, out bool flows)
    {
        flows = k.map.x < -1.5; if (flows) return 0; float side = 1, h = 0; if (k.map.w > 0) side = saturate((clamp(1 - (n.y + k.cap.y) * k.cap.z - 0.5, -1, 1) + k.cap.x) / max(2 * k.cap.x, 1e-3));
        if (side > 0.01) { float3 w = pow(n * n * 1.96, max(k.cap.w, 0.5)); w /= dot(w, 1); if (w.x > 0.02) h += w.x * Height(k.map.x, p.yz, k.map.z, lod); if (w.y > 0.02) h += w.y * Height(k.map.x, p.xz, k.map.z, lod); if (w.z > 0.02) h += w.z * Height(k.map.x, p.yx, k.map.z, lod); h *= side; }
        if (side < 0.99) h += (1 - side) * Height(k.map.y, p.xz, k.map.w, lod); return h;
    }
    // kinds: up to seven kinds of ground at this corner, 16 bits each: number, and strength in 240ths; 0 = no more. The last 16 bits: which way it moves, if not along its normal (Relief.Rim).
    struct In { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; uint4 kinds : TEXCOORD1; };
    uint Entry(uint4 kinds, uint k) { return (kinds[k >> 1] >> ((k & 1) * 16)) & 0xffff; }
    float Strength(uint4 kinds, uint id) { [loop] for (uint k = 0; k < 7; k++) { uint x = Entry(kinds, k); if (x == 0) break; if ((x & 255) == id) return (x >> 8) / 240.0; } return 0; }
    struct Corner { float4 world : INTERNALTESSPOS; float4 normal : NORMAL; float4 uv : TEXCOORD0; /* four numbers each, or the compiler makes broken code */ uint4 kinds : TEXCOORD1; }; // normal.w and uv.zw: which way it moves
    Corner Start(In v)
    {
        Corner o; o.world = float4(mul(unity_ObjectToWorld, float4(v.vertex.xyz, 1)).xyz, 1); float3 n = UnityObjectToWorldNormal(v.normal), m = n; o.kinds = v.kinds; uint rim = Entry(v.kinds, 7);
        if (rim > 0) { float2 e = (float2(rim & 255, rim >> 8) - 1) / 127 - 1; m = float3(e.x, 1 - abs(e.x) - abs(e.y), e.y); if (m.y < 0) m.xz = (1 - abs(m.zx)) * (m.xz < 0 ? -1 : 1); m = normalize(m); } // blocks of ground are never turned
        o.normal = float4(n, m.x); o.uv = float4(v.uv, m.yz); return o;
    }
    float Fade(float3 p) { return saturate((_Relief.w - distance(p, _ReliefEye.xyz)) / max(_Relief.w - _Relief.z, 0.1)); }
    // Only looks at the two ends of an edge, so both triangles at it split it alike.
    float Split(Corner a, Corner b) { float3 m = (a.world.xyz + b.world.xyz) * 0.5; return a.kinds.x == 0 || Fade(m) <= 0 ? 1 : clamp(distance(a.world.xyz, b.world.xyz) * _ReliefEye.w / max(distance(m, _ReliefEye.xyz), 0.3), 1, 48); }
    struct Parts { float edge[3] : SV_TessFactor; float inside : SV_InsideTessFactor; };
    Parts Plan(InputPatch<Corner, 3> p)
    {
        Parts o; o.edge[0] = Split(p[1], p[2]); o.edge[1] = Split(p[2], p[0]); o.edge[2] = Split(p[0], p[1]); o.inside = (o.edge[0] + o.edge[1] + o.edge[2]) / 3;
        #if !defined(SHADOWS_DEPTH) && !defined(SHADOWS_CUBE)
        // Outside the picture: nothing to split.
        [unroll] for (int k = 0; k < 6; k++) { float4 s = unity_CameraWorldClipPlanes[k]; if (dot(s, float4(p[0].world.xyz, 1)) < -0.6 && dot(s, float4(p[1].world.xyz, 1)) < -0.6 && dot(s, float4(p[2].world.xyz, 1)) < -0.6) { o.edge[0] = o.edge[1] = o.edge[2] = o.inside = 0; } }
        #endif
        return o;
    }
    [domain("tri")] [partitioning("fractional_even")] [outputtopology("triangle_cw")] [patchconstantfunc("Plan")] [outputcontrolpoints(3)]
    Corner Hull(InputPatch<Corner, 3> p, uint i : SV_OutputControlPointID) { return p[i]; }
    // The same for every layer: "precise", so that they end up in exactly the same place.
    void Move(OutputPatch<Corner, 3> p, float3 b, out precise float3 at, out float3 normal, out float2 uv, out float dark)
    {
        dark = 0;
        precise float3 w = p[0].world.xyz * b.x + p[1].world.xyz * b.y + p[2].world.xyz * b.z; precise float3 n = normalize(p[0].normal.xyz * b.x + p[1].normal.xyz * b.y + p[2].normal.xyz * b.z); uv = p[0].uv.xy * b.x + p[1].uv.xy * b.y + p[2].uv.xy * b.z; normal = n; at = w;
        precise float fade = Fade(w); if (fade <= 0 || p[0].kinds.x == 0) return;
        precise float3 way = normalize(float3(p[0].normal.w, p[0].uv.zw) * b.x + float3(p[1].normal.w, p[1].uv.zw) * b.y + float3(p[2].normal.w, p[2].uv.zw) * b.z);
        precise float sum = 0, all = 0, still = 0; float around = 0; float lod = log2(max(distance(w, _ReliefEye.xyz), 0.3) / _ReliefEye.w);
        [loop] for (uint c = 0; c < 3; c++) [loop] for (uint k = 0; k < 7; k++)
        {
            uint id = Entry(p[c].kinds, k); if (id == 0) break; id &= 255; float3 s = float3(Strength(p[0].kinds, id), Strength(p[1].kinds, id), Strength(p[2].kinds, id)); if ((c > 0 && s.x > 0) || (c > 1 && s.y > 0)) continue; // had it at a corner before
            precise float strong = s.x * b.x + s.y * b.y + s.z * b.z; if (strong < 0.01) continue;
            bool flows; precise float h = KindHeight(_ReliefKinds[id], w, way, lod, flows); sum += h * strong; all += strong; if (_ReliefDark > 0) { bool f; around += KindHeight(_ReliefKinds[id], w, way, max(lod + 1.5, -2), f) * strong; } // the same, blended over 25 cm: how much deeper than its surroundings is this?
            if (flows) still += strong;
        }
        // Tall things are pressed together softly instead of being cut off.
        if (all > 0) dark = max(around - sum, 0) / all * fade * _ReliefDark / 0.03; precise float h = all > 0 ? sum / all * _Relief.x : 0; h = h / (1 + abs(h) / max(_Relief.y, 1e-3)); at = w + way * (h * fade * saturate(1 - still * 4));
    }
    ENDCG
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry+1" }
        Pass
        {
            Name "DEFERRED" Tags { "LightMode" = "Deferred" }
            Blend [_BlendSrcFactor] [_BlendDstFactor] ZWrite [_ZWrite] ColorMask [_ColorMask]
            CGPROGRAM
            #pragma vertex Start
            #pragma hull Hull
            #pragma domain Domain
            #pragma fragment Frag
            #pragma multi_compile __ UNITY_HDR_ON
            #pragma multi_compile __ LIGHTPROBE_SH
            #pragma multi_compile __ LOD_FADE_CROSSFADE
            #pragma multi_compile __ UWE_SIG
            #pragma multi_compile __ ALBEDO_ONLY
            #pragma multi_compile_local __ CAPPED FLOWS
            struct V { float4 at : SV_Position; float4 world : TEXCOORD0; float3 normal : TEXCOORD1; float2 uv : TEXCOORD2; float3 sh : TEXCOORD3; }; // world.w: how deep in a crack
            [domain("tri")] V Domain(Parts f, float3 b : SV_DomainLocation, const OutputPatch<Corner, 3> p)
            {
                V o; precise float3 at; float dark; Move(p, b, at, o.normal, o.uv, dark); o.world = float4(p[0].world.xyz * b.x + p[1].world.xyz * b.y + p[2].world.xyz * b.z, dark); // the textures stay where the flat ground has them
                precise float4 clip = mul(UNITY_MATRIX_VP, float4(at, 1)); o.at = clip; o.sh = 0;
                #ifdef LIGHTPROBE_SH
                o.sh = SHEvalLinearL2(float4(o.normal, 1));
                #endif
                return o;
            }
            #include "Ground.hlsl"
            ENDCG
        }
        Pass
        {
            Name "ShadowCaster" Tags { "LightMode" = "ShadowCaster" }
            CGPROGRAM
            #pragma vertex Start
            #pragma hull Hull
            #pragma domain Domain
            #pragma fragment Frag
            #pragma multi_compile_shadowcaster
            struct V { V2F_SHADOW_CASTER; };
            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; }; // without these names Unity's compiler leaves this pass out, and the ground near the player casts no shadow
            [domain("tri")] V Domain(Parts f, float3 b : SV_DomainLocation, const OutputPatch<Corner, 3> p)
            {
                V o; precise float3 at; float3 n; float2 uv; float dark; Move(p, b, at, n, uv, dark); appdata v; v.vertex = mul(unity_WorldToObject, float4(at, 1)); v.normal = mul(n, (float3x3)unity_ObjectToWorld); TRANSFER_SHADOW_CASTER_NORMALOFFSET(o) return o;
            }
            float4 Frag(V i) : SV_Target { SHADOW_CASTER_FRAGMENT(i) }
            ENDCG
        }
    }
}
