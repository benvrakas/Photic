// Puts glow that is only painted into the colour of the thing, once per texture, so that it needs light like everything else. See GlowLevels.cs.
Shader "Hidden/Photic/Painted"
{
    Properties { _MainTex ("", 2D) = "white" {} _Glow ("", 2D) = "black" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass { CGPROGRAM
            #pragma target 4.0
            #pragma vertex vert_img
            #pragma fragment Frag
            #include "UnityCG.cginc"
            sampler2D _MainTex, _Glow;
            float4 _Tint;  // the colour the game multiplies the texture with; w = 1: the glow sits in the green channel and has the thing's own colour
            float4 _Paint; // how much of the glow picture; w = how much of the thing's own colour where its alpha says so
            float4 _Place; // from places in the first texture to those in the second
            float4 Frag(v2f_img i) : SV_Target
            {
                float4 base = tex2D(_MainTex, i.uv), glow = tex2D(_Glow, i.uv * _Place.xy + _Place.zw); float3 own = base.rgb * _Tint.rgb;
                float3 all = own + (_Tint.w > 0.5 ? own * glow.g * _Paint.w : glow.rgb * _Paint.rgb + own * glow.a * _Paint.w);
                all /= max(_Tint.rgb, 1e-3); return float4(all / max(1, max(all.r, max(all.g, all.b))), base.a); // nothing gives back more light than it gets
            }
            ENDCG }
    }
}
