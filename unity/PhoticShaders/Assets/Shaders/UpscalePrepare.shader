// Copies depth and motion of the small picture while Unity still has them, for DLSS and for the screen effects that run at full size later.
Shader "Hidden/Photic/UpscalePrepare"
{
    Properties { _MainTex ("", 2D) = "black" {} }
    CGINCLUDE
    #include "UnityCG.cginc"
    #pragma target 4.5
    Texture2D<float> _CameraDepthTexture;
    Texture2D<float2> _CameraMotionVectorsTexture;
    Texture2D<float4> _Shot;
    int2 Turned(float4 p) { uint w, h; _Shot.GetDimensions(w, h); return int2(p.x, h - 1 - (uint)p.y); } // the game's textures have the bottom of the picture first, the screen the top
    float4 Vert(uint id : SV_VertexID) : SV_Position { return float4(id == 1 ? 3 : -1, id == 2 ? 3 : -1, 0, 1); }
    ENDCG
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        // 0: depth as the graphics card stores it (near = 1, far = 0)
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float Frag(float4 p : SV_Position) : SV_Target { return _CameraDepthTexture.Load(int3(p.xy, 0)); }
        ENDCG }
        // 1: motion as Unity stores it: now minus before, as part of the screen
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float2 Frag(float4 p : SV_Position) : SV_Target { return _CameraMotionVectorsTexture.Load(int3(p.xy, 0)); }
        ENDCG }
        // 2 to 5, for frame generation: depth, motion and picture the way up the screen has them; then that picture to the screen, pixel for pixel
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float Frag(float4 p : SV_Position) : SV_Target { return _Shot.Load(int3(Turned(p), 0)).r; }
        ENDCG }
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float2 Frag(float4 p : SV_Position) : SV_Target { return _Shot.Load(int3(Turned(p), 0)).rg; }
        ENDCG }
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(float4 p : SV_Position) : SV_Target { return float4(_Shot.Load(int3(Turned(p), 0)).rgb, 1); }
        ENDCG }
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(float4 p : SV_Position) : SV_Target { return _Shot.Load(int3(p.xy, 0)); }
        ENDCG }
        // 6 and 7, for HDR output: the 3D picture so bright that the HUD, drawn onto it at 1, comes out as bright as the player wants; and the finished picture for an ordinary screen (screenshots, menus of mods on top of it)
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 _PhoticShow; // brightness of the 3D picture against the HUD's, 1 = dither, the game's gamma
            float4 Frag(float4 p : SV_Position) : SV_Target { float4 c = _Shot.Load(int3(p.xy, 0)); return float4(max(0, c.rgb) * _PhoticShow.x, c.a); }
        ENDCG }
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 _PhoticShow, _PhoticNoiseAt; Texture2D<float4> _PhoticBare; Texture2D _PhoticNoise; // the picture without HUD; its alpha says how much of its brightness is only for HDR
            float Noise(int2 p) { float n = _PhoticNoise.Load(int3(p & 63, 0)).a * 2 - 1; return (n < 0 ? -1 : 1) * (1 - sqrt(max(0, 1 - abs(n)))); }
            float4 Frag(float4 at : SV_Position) : SV_Target
            {
                int3 q = int3(Turned(at), 0); float4 c = _Shot.Load(q), bare = _PhoticBare.Load(q); c.rgb = c.rgb / _PhoticShow.x / (all(c.rgb == bare.rgb) ? max(1, bare.a) : 1);
                if (_PhoticShow.z != 1) c.rgb = pow(max(c.rgb, 1e-7), _PhoticShow.z); int2 p = int2(at.xy); float3 n = float3(Noise(p + int2(_PhoticNoiseAt.xy)), Noise(p + int2(_PhoticNoiseAt.zw)), Noise(p.yx + int2(_PhoticNoiseAt.wx)));
                float3 s = saturate(c.rgb) <= 0.0031308 ? saturate(c.rgb) * 12.92 : 1.055 * pow(max(saturate(c.rgb), 1e-6), 1 / 2.4) - 0.055;
                s = max(0, s + n * _PhoticShow.y / 255); return float4(s <= 0.04045 ? s / 12.92 : pow((s + 0.055) / 1.055, 2.4), 1);
            }
        ENDCG }
        // 8, for HDR output: the HUD, drawn onto black and onto white (SeeThrough.cs), over the 3D picture
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            Texture2D<float4> _PhoticBlack, _PhoticWhite;
            float4 Frag(float4 p : SV_Position) : SV_Target { int3 q = int3(p.xy, 0); float4 c = _Shot.Load(q); float3 hud = _PhoticBlack.Load(q).rgb; return float4(hud + c.rgb * saturate(_PhoticWhite.Load(q).rgb - hud), c.a); }
        ENDCG }
        // 9, for frame generation: depth and motion of a see-through pane where it is as good as solid (the PDA's glowing edge lets a tenth through, its middle a fifth), and its soft rim. _Shot: depth of the solid things
        Pass { CGPROGRAM
            #pragma vertex Place
            #pragma fragment Frag
            float4x4 _PhoticPaneNow, _PhoticPaneShown, _PhoticPaneBefore; sampler2D _PhoticPane; struct Way { float4 at : SV_Position; float2 uv : TEXCOORD0; float4 now : TEXCOORD1, before : TEXCOORD2; };
            Way Place(float4 v : POSITION, float2 uv : TEXCOORD0) { Way o; v.w = 1; o.at = mul(_PhoticPaneShown, v); o.now = mul(_PhoticPaneNow, v); o.before = mul(_PhoticPaneBefore, v); o.uv = uv; return o; }
            void Frag(Way i, out float depth : SV_Target0, out float2 motion : SV_Target1)
            {
                clip(tex2D(_PhoticPane, i.uv).a - 0.86); // only what is as good as solid. With the soft outer rim in it as well, the thin line beside the pane stays (T-56)
                depth = i.at.z; clip(depth - _Shot.Load(int3(Turned(i.at), 0)).r); motion = (i.now.xy / i.now.w - i.before.xy / i.before.w) * 0.5;
            }
        ENDCG }
    }
}
