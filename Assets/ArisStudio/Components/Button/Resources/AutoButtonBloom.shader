Shader "Hidden/ArisStudio/AutoButtonBloom"
{
    Properties { _MainTex ("Source", 2D) = "black" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        CGINCLUDE
        #include "UnityCG.cginc"
        sampler2D _MainTex, _High, _Pattern;
        float4 _MainTex_TexelSize;
        float _Scroll, _Wipe, _Fade, _Radius, _HasPattern;

        struct Vertex { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float2 local : TEXCOORD1; };
        Vertex particle(appdata_base v)
        {
            Vertex o;
            o.pos = UnityObjectToClipPos(v.vertex);
            o.uv = v.texcoord.xy;
            o.local = (v.vertex.xy - .5) * float2(480, 240);
            return o;
        }

        half4 ribbon(Vertex i) : SV_Target
        {
            half3 tex = GammaToLinearSpace(tex2D(_MainTex, i.uv + float2(_Scroll, 0)).rgb);
            half3 colour = GammaToLinearSpace(half3(1, .8533163, .4575472));
            return half4(tex.r * tex * colour * 11.984314, 0);
        }

        half4 card(Vertex i) : SV_Target
        {
            half mask = GammaToLinearSpace(tex2D(_MainTex, float2(i.uv.x, 1 - i.uv.y + _Wipe)).rgb).r;
            float2 uv = (i.local - float2(48.5, .2)) / float2(189, 105) + .5;
            if (all(saturate(uv) == uv)) mask *= 1 - _HasPattern * tex2D(_Pattern, uv).a;
            // Two simultaneous, zero-alpha particles. Only the ribbon applies active colour space.
            half3 colour = half3(.4716981, .26553991, .12237452) * half3(1, .9648041, .5424528);
            // Alpha here records mesh coverage for thresholding, never canvas opacity.
            return half4(mask * 2 * 5.992157 * _Fade * colour, 1);
        }

        half4 box4(float2 uv, float radius)
        {
            float2 d = abs(_MainTex_TexelSize.xy) * radius;
            return .25 * (tex2D(_MainTex, uv + d) + tex2D(_MainTex, uv - d)
                + tex2D(_MainTex, uv + float2(d.x, -d.y)) + tex2D(_MainTex, uv + float2(-d.x, d.y)));
        }

        half4 threshold(v2f_img i) : SV_Target
        {
            half4 light = box4(i.uv, 1);
            // The base contributes inside the active button, never outside the mesh.
            half3 src = light.rgb + saturate(light.a) * half3(.84, .73, .06);
            float peak = max(src.r, max(src.g, src.b));
            return half4(src * saturate(1 - 1 / max(.0001, peak)), 1);
        }
        half4 down(v2f_img i) : SV_Target { return box4(i.uv, 1); }
        half4 up(v2f_img i) : SV_Target { return tex2D(_High, i.uv) + box4(i.uv, _Radius); }
        ENDCG
        Pass
        {
            CGPROGRAM
            #pragma vertex particle
            #pragma fragment ribbon
            ENDCG
        }
        Pass
        {
            Blend One One
            CGPROGRAM
            #pragma vertex particle
            #pragma fragment card
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment threshold
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment down
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment up
            ENDCG
        }
    }
}
