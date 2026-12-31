// Takes the place of the game's last step of bloom ("Hidden/Post FX/Uber Shader"), which cuts off all light above 1 before exposure is applied.
// Mixes in the blur of its depth of field, adds the bloom and the lens dirt as the game does, then exposure, then the tone curve.
Shader "Hidden/Photic/Combine"
{
    Properties { _MainTex ("", 2D) = "black" {} _BloomTex ("", 2D) = "black" {} _Bloom_DirtTex ("", 2D) = "black" {} _DepthOfFieldTex ("", 2D) = "black" {} _DepthOfFieldCoCTex ("", 2D) = "black" {} _FlareTex ("", 2D) = "black" {} }
    CGINCLUDE
            #pragma target 4.0
            #include "UnityCG.cginc"
            #include "ToneMap.hlsl"
            sampler2D _MainTex, _BloomTex, _Bloom_DirtTex, _DepthOfFieldTex, _DepthOfFieldCoCTex, _FlareTex; float4 _MainTex_TexelSize, _BloomTex_TexelSize, _PhoticBloom; // sample scale, strength, strength of the dirt
            float _PhoticFlare; // 1 = there are flares (Flares.cs), measured after exposure
            float _PhoticExposure, _PhoticBlur; // blur: largest radius of the depth of field, 0 = off
            struct V { float4 at : SV_POSITION; float2 uv : TEXCOORD0, up : TEXCOORD1; };
            V Vert(appdata_img v)
            {
                V o; o.at = UnityObjectToClipPos(v.vertex); o.uv = o.up = v.texcoord;
                #if UNITY_UV_STARTS_AT_TOP
                if (_MainTex_TexelSize.y < 0) o.up.y = 1 - o.up.y;
                #endif
                return o;
            }
            float3 Light(V i)
            {
                float3 c = tex2D(_MainTex, i.uv).rgb, flare = _PhoticFlare > 0 ? tex2D(_FlareTex, i.up).rgb : 0;
                if (_PhoticBlur > 0)
                {
                    float far = (tex2D(_DepthOfFieldCoCTex, i.up).r - 0.5) * 2 * _PhoticBlur, pixel = abs(_MainTex_TexelSize.y); float4 soft = tex2D(_DepthOfFieldTex, i.up);
                    far = smoothstep(pixel * 2, pixel * 4, far); c = lerp(c, soft.rgb, far + soft.a - far * soft.a);
                }
                if (_PhoticBloom.y > 0)
                {
                    float4 d = _BloomTex_TexelSize.xyxy * float4(1, 1, -1, 0) * _PhoticBloom.x; float3 b = 0;
                    b += tex2D(_BloomTex, i.up - d.xy).rgb + tex2D(_BloomTex, i.up - d.wy).rgb * 2 + tex2D(_BloomTex, i.up - d.zy).rgb;
                    b += tex2D(_BloomTex, i.up + d.zw).rgb * 2 + tex2D(_BloomTex, i.up).rgb * 4 + tex2D(_BloomTex, i.up + d.xw).rgb * 2;
                    b += tex2D(_BloomTex, i.up + d.zy).rgb + tex2D(_BloomTex, i.up + d.wy).rgb * 2 + tex2D(_BloomTex, i.up + d.xy).rgb;
                    b *= _PhoticBloom.y / 16; c += b;
                    if (_PhoticBloom.z > 0) c += (b + flare * (_PhoticBloom.y * 0.25 / max(_PhoticExposure, 1e-3))) * tex2D(_Bloom_DirtTex, i.up).rgb * _PhoticBloom.z;
                }
                return c * _PhoticExposure + flare;
            }
    ENDCG
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Frag(V i) : SV_Target { return float4(ToneMap(Light(i)), 1); }
            ENDCG }
        // For HDR: the same picture, and next to it how much brighter each point may get there.
        Pass { CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            struct Two { float4 c : SV_Target0; float4 gain : SV_Target1; };
            Two Frag(V i) { float3 c = Light(i); Two o; o.c = float4(ToneMap(c), 1); o.gain = Gain(c); return o; }
            ENDCG }
    }
}
