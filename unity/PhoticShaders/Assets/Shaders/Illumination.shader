// Pass 0 hands the game's own surfaces to the ray tracer at half size. Pass 1 adds the traced light to the picture. Pass 2 shows only that light, pass 3 only the
// reflections. Pass 4 is for path tracing: it replaces the picture by what glows plus the traced light.
// Pixels are matched by position, never by texture coordinates, so it does not matter which way up Unity draws.
Shader "Hidden/Photic/Illumination"
{
    CGINCLUDE
    #pragma target 5.0
    #include "UnityCG.cginc"
    Texture2D _CameraDepthTexture, _CameraGBufferTexture0, _CameraGBufferTexture1, _CameraGBufferTexture2;
    Texture2D<float4> _PhoticSurface, _PhoticLight, _PhoticShine, _PhoticGlowing;
    float4 _PhoticSize; // size of the traced light, full size
    float _PhoticStep;  // how many pixels one traced point stands for, along each side: 2, or 1
    float _PhoticRaw;   // 1 = the light still has all its grain, for DLSS ray reconstruction
    float _PhoticShineOn; // 0 = the game still draws its own reflections

    float4 Vert(uint id : SV_VertexID) : SV_Position { return float4(id == 1 ? 3 : -1, id == 2 ? 3 : -1, 0.5, 1); }

    float4 Surface(int2 p)
    {
        float d = _CameraDepthTexture.Load(int3(p, 0)).r;
        if (d <= 0) return 0;
        return float4(LinearEyeDepth(d), normalize(_CameraGBufferTexture2.Load(int3(p, 0)).xyz * 2 - 1));
    }
    // The game stores the shine colour multiplied by the strength of its highlight, which depends on the gloss. This takes that out again.
    // Gloss runs out at 1; the shiniest things are taken to be twice as sharp as that.
    float3 ShineColor(int2 p, out float gloss)
    {
        float4 s = _CameraGBufferTexture1.Load(int3(p, 0));
        gloss = s.a;
        // Terrain, known by its alpha below 1, stores its shine in another way, and the game never shows a reflected image on it.
        if (_CameraGBufferTexture0.Load(int3(p, 0)).a < 0.99) { gloss = 0; return 0; }
        float3 c = s.rgb * 50.2655 / ((gloss > 0.99 ? 128 : max(gloss * 64, 0.5)) + 2);
        if (max(c.r, max(c.g, c.b)) < 0.003) gloss = 0;
        // Some corals and plants have a shine colour far above 1. No surface gives back more than it gets, so what the base colour already returns is not there to be mirrored.
        return min(c, max(1 - _CameraGBufferTexture0.Load(int3(p, 0)).rgb, 0.04));
    }
    // Below this gloss a reflection is so blurry that it equals the soft light on the surface, so it needs no ray of its own.
    float _PhoticMatte, _PhoticSparkle;
    #define kMatte _PhoticMatte
    #define kGlossy (_PhoticMatte * 2)
    // Bumps as fine as a pixel turn every highlight into single bright points that come and go. Seen from here such a surface is a rough one: the more the normals around a pixel differ, the less gloss (Toksvig).
    float Calmer(int2 p, float gloss, float4 here)
    {
        if (_PhoticSparkle <= 0 || gloss < kMatte || here.x <= 0) return gloss; float3 sum = here.yzw; float count = 1;
        [unroll] for (int i = 0; i < 8; i++)
        {
            static const int2 around[8] = { int2(1, 0), int2(-1, 0), int2(0, 1), int2(0, -1), int2(1, 1), int2(-1, 1), int2(1, -1), int2(-1, -1) }; int2 q = clamp(p + around[i], 0, int2(_PhoticSize.zw) - 1);
            float4 s = Surface(q); if (abs(s.x - here.x) > 0.03 * here.x) continue; sum += s.yzw; count++;
        }
        float len = saturate(length(sum) / count), power = gloss > 0.99 ? 256 : max(gloss * 128, 1), soft = len / max(len + power * (1 - len) * _PhoticSparkle, 1e-4); return min(gloss, power * soft / 128);
    }
    // Gloss travels along as the length of the normal.
    float4 Shrink(float4 at : SV_Position) : SV_Target
    {
        int2 p = int2(at.xy) * _PhoticStep; float gloss; ShineColor(p, gloss);
        float4 s = Surface(p); gloss = Calmer(p, gloss, s);
        return float4(s.x, s.yzw * (1 + (gloss < kMatte ? 0 : gloss)));
    }

    // Blends the four nearest traced pixels, ignoring those that belong to another surface.
    float4 _PhoticEye, _PhoticCorner, _PhoticRight, _PhoticDown, _PhoticX, _PhoticY, _PhoticZ;
    struct Traced { float4 light, shine; float off, hit; };
    Traced Gather(float2 at, float depth, float3 n, float gloss)
    {
        Traced t = (Traced)0;
        at -= 0.5 / _PhoticStep;
        int2 c = floor(at); float2 f = at - c;
        if (_PhoticRaw > 0)
        {
            // One traced point, not a blend: grain that neighbours share would pass for detail.
            float best = -1; int2 pick = 0; float4 from = 0;
            for (int k = 0; k < 4; k++)
            {
                int2 o = int2(k & 1, k >> 1), q = clamp(c + o, 0, int2(_PhoticSize.xy) - 1); float4 h = _PhoticSurface.Load(int3(q, 0)); if (h.x <= 0) continue;
                float w = ((o.x ? f.x : 1 - f.x) * (o.y ? f.y : 1 - f.y) + 0.001) * exp(-abs(h.x - depth) / (0.02 * depth + 0.01)) * pow(saturate(dot(normalize(h.yzw), n)), 8); if (w > best) { best = w; pick = q; from = h; }
            }
            if (best < 0) { t.off = 1e6; return t; }
            float4 l = _PhoticLight.Load(int3(pick, 0)), s = _PhoticShine.Load(int3(pick, 0)); t.light = float4(l.rgb, best > 1e-5 ? 1 : 0.01); t.light.rgb *= t.light.a; t.hit = l.a; t.off = abs(from.x - depth);
            if (gloss > 0 && s.a > 0) t.shine = float4(s.rgb, 1); return t;
        }
        for (int i = 0; i < 4; i++)
        {
            int2 o = int2(i & 1, i >> 1), q = clamp(c + o, 0, int2(_PhoticSize.xy) - 1);
            float4 h = _PhoticSurface.Load(int3(q, 0));
            if (h.x <= 0) continue;
            float same = saturate(dot(normalize(h.yzw), n)), w = (o.x ? f.x : 1 - f.x) * (o.y ? f.y : 1 - f.y) + 0.001;
            w *= exp(-abs(h.x - depth) / (0.02 * depth + 0.01));
            float l = w * pow(same, 8) + 1e-5;
            t.light += float4(_PhoticLight.Load(int3(q, 0)).rgb, 1) * l; t.off += abs(h.x - depth) * l;
            if (gloss <= 0) continue;
            float4 s = _PhoticShine.Load(int3(q, 0));
            if (s.a > 0) t.shine += float4(s.rgb, 1) * (w * pow(same, 8 + 120 * gloss) * exp(-8 * abs(s.a - gloss)) + 1e-6);
        }
        t.off = t.light.a > 0 ? t.off / t.light.a : 1e6;
        return t;
    }
    float _PhoticLate; // 1 = the light was traced for the last picture (-photic-late, or a card where rays cannot start within a picture)
    void Light(int2 p, out float3 light, out float3 shine, out float hit)
    {
        light = shine = 0; hit = 65504;
        float4 s = Surface(p);
        if (s.x <= 0) return;
        float gloss; float3 color = ShineColor(p, gloss); gloss = Calmer(p, gloss, s);
        float2 uv = (p + 0.5) / _PhoticSize.zw;
        float3 v = _PhoticEye.xyz + (_PhoticCorner.xyz + _PhoticRight.xyz * uv.x + _PhoticDown.xyz * uv.y) * s.x;
        float z = dot(v, _PhoticZ.xyz);
        Traced t = Gather(uv * _PhoticSize.xy, s.x, s.yzw, gloss);
        [branch] if (_PhoticLate > 0 && z > 0)
        {
            // Where this surface was a picture ago, unless it moves along with the camera, like the inside of a vehicle.
            Traced then = Gather(float2(dot(v, _PhoticX.xyz) / z + _PhoticX.w, dot(v, _PhoticY.xyz) / z + _PhoticY.w) * _PhoticSize.xy, z, s.yzw, gloss);
            if (then.off <= t.off * 2 + 0.0005 * s.x) t = then;
        }
        hit = gloss > 0 ? t.hit : 0;
        light = t.light.a > 0 ? t.light.rgb / t.light.a : 0;
        shine = gloss > 0 && _PhoticShineOn > 0 ? color * lerp(light, t.shine.a > 0 ? t.shine.rgb / t.shine.a : light, smoothstep(kMatte, kGlossy, gloss)) : 0;
    }
    float3 Both(int2 p) { float3 l, s; float h; Light(p, l, s, h); return l * _CameraGBufferTexture0.Load(int3(p, 0)).rgb + s; }
    float4 Add(float4 at : SV_Position) : SV_Target { return float4(Both(int2(at.xy)), 0); }
    float4 Show(float4 at : SV_Position) : SV_Target { float3 l, s; float h; Light(int2(at.xy), l, s, h); return float4(l, 1); }
    float4 ShowShine(float4 at : SV_Position) : SV_Target { float3 l, s; float h; Light(int2(at.xy), l, s, h); return float4(s, 1); }
    float4 Replace(float4 at : SV_Position) : SV_Target
    {
        int2 p = at.xy;
        if (_CameraDepthTexture.Load(int3(p, 0)).r <= 0) discard;
        return float4(_PhoticGlowing.Load(int3(p, 0)).rgb + Both(p), 1);
    }
    // What DLSS ray reconstruction wants to know about every pixel, besides the picture.
    float3 AllShine(float3 c, float alpha, float nv) // share of light from everywhere that a surface mirrors; fit from Ray Tracing Gems, chapter 32
    {
        float4 x = float4(1, nv, nv * nv, nv * nv * nv), y = float4(1, alpha, alpha * alpha, alpha * alpha * alpha);
        float bias = dot(mul(float2x2(0.99044, -1.28514, 1.29678, -0.755907), x.xy), y.xy) / dot(mul(float3x3(1, 2.92338, 59.4188, 20.3225, -27.0302, 222.592, 121.563, 626.13, 316.627), x.xyw), y.xyw);
        float scale = dot(mul(float2x2(0.0365463, 3.32707, 9.0632, -9.04756), x.xy), y.xy) / dot(mul(float3x3(1, 3.59685, -1.36772, 9.04401, -16.3174, 9.22949, 5.56589, 19.7886, -20.2123), x.xzw), y.xyw);
        return c * max(0, scale) + max(0, bias * saturate(c.g * 50));
    }
    struct Guide { float4 diffuse : SV_Target0, specular : SV_Target1, normal : SV_Target2; float hit : SV_Target3; };
    Guide Guides(float4 at : SV_Position)
    {
        Guide g; int2 p = at.xy; float4 s = Surface(p); g.diffuse = 0.5; g.specular = 0; g.normal = 0; g.hit = 65504; if (s.x <= 0) return g;
        float gloss; float3 color = ShineColor(p, gloss), l, m; gloss = Calmer(p, gloss, s); float rough = gloss > 0 ? sqrt(sqrt(2 / ((gloss > 0.99 ? 256 : max(gloss * 128, 1)) + 2))) : 1; Light(p, l, m, g.hit); if (gloss <= 0) g.hit = 65504;
        float2 uv = (p + 0.5) / _PhoticSize.zw; float3 view = normalize(_PhoticCorner.xyz + _PhoticRight.xyz * uv.x + _PhoticDown.xyz * uv.y);
        g.diffuse = float4(_CameraGBufferTexture0.Load(int3(p, 0)).rgb, 1); g.specular = float4(gloss > 0 ? AllShine(color, rough * rough, saturate(-dot(view, s.yzw))) : 0, 1); g.normal = float4(s.yzw, rough); return g;
    }
    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Shrink
            ENDCG }
        Pass { Blend One One ColorMask RGB CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Add
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Show
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment ShowShine
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Replace
            ENDCG }
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Guides
            ENDCG }
    }
}
