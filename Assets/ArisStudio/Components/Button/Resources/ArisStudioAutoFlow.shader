Shader "ArisStudio/UI/AutoFlow"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _DstBlend ("Destination blend", Float) = 1
        _Halo ("Scattered light", Float) = 0
        _Radius ("Filter radius", Float) = 0.5

        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255
        _ColorMask ("Color Mask", Float) = 15
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "True"
        }

        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend One [_DstBlend]
        ColorMask [_ColorMask]

        Pass
        {
            Name "AUTOFLOW"

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            #include "UnityCG.cginc"
            #include "UnityUI.cginc"

            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            sampler2D _MainTex;
            float4 _MainTex_TexelSize, _ClipRect;
            float _Halo, _Radius;
            struct Varyings { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float2 local : TEXCOORD1; half opacity : COLOR; };

            Varyings vert(appdata_full v)
            {
                Varyings o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.local = v.vertex.xy;
                o.uv = v.texcoord.xy;
                o.opacity = v.color.a;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                float2 uv = i.uv;
                half3 rgb;
                if (_Halo > .5)
                {
                    float2 d = abs(_MainTex_TexelSize.xy) * _Radius;
                    half3 light = (tex2D(_MainTex, uv + d).rgb + tex2D(_MainTex, uv - d).rgb
                        + tex2D(_MainTex, uv + float2(d.x, -d.y)).rgb + tex2D(_MainTex, uv + float2(-d.x, d.y)).rgb)
                        * (.25 * (exp2(1.7 / 10) - 1));
                    // Estimate the receiving surface for a gamma-space canvas. Fade the
                    // outer padding to zero rather than painting a rectangular tile.
                    float2 xy = (uv - .5) * float2(480,240);
                    float2 edge = abs(float2(xy.x - xy.y * .176327, xy.y)) - float2(136, 53);
                    half inside = 1 - smoothstep(-1, 2, max(edge.x, edge.y));
                    float outside = length(max(edge, 0));
                    half3 base = inside * half3(.064, .015, .008);
                    rgb = (LinearToGammaSpace(light + base) - LinearToGammaSpace(base))
                        * (1 - smoothstep(6, 67, outside));
                }
                else
                {
                    half3 light = tex2D(_MainTex, uv).rgb;
                    half3 base = half3(.84, .73, .06);
                    rgb = LinearToGammaSpace(light + base) - LinearToGammaSpace(base);
                }
                #ifdef UNITY_UI_CLIP_RECT
                i.opacity *= UnityGet2DClipping(i.local, _ClipRect);
                #endif
                // Vertex alpha carries CanvasGroup fade. Zero output alpha adds light only.
                return half4(rgb * i.opacity, 0);
            }
            ENDCG
        }
    }
}
