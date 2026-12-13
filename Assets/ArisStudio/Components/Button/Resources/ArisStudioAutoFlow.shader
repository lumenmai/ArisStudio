Shader "ArisStudio/UI/AutoFlow"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _Multiply ("Multiply", Float) = 1
        _RGBRGBA ("Use Alpha Channel As Mask (_RGBRGBA)", Float) = 0
        _Main_Texture_No ("Force White RGB (_Main_Texture_No)", Float) = 0
        _UvOffset ("UV Offset", Vector) = (0,0,0,0)
        _BorderRibbon ("Bloom around border ribbon", Float) = 0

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
        Blend One OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            Name "AUTOFLOW"

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 2.0

            #include "UnityCG.cginc"
            #include "UnityUI.cginc"

            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #pragma multi_compile_local _ UNITY_UI_ALPHACLIP

            sampler2D _MainTex;
            float4 _MainTex_ST, _UvOffset, _ClipRect;
            half4 _Color;
            float _Multiply, _RGBRGBA, _Main_Texture_No, _BorderRibbon;

            struct CanvasVertex
            {
                float4 position : POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct CanvasVaryings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 localPosition : TEXCOORD1;
                fixed4 color : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CanvasVaryings vert(CanvasVertex input)
            {
                CanvasVaryings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.position = UnityObjectToClipPos(input.position);
                output.localPosition = input.position.xy;
                output.uv = TRANSFORM_TEX(input.uv, _MainTex) + _UvOffset.xy;
                output.color = input.color;
                return output;
            }

            // The mesh extends beyond the strip. Fade the centre sample across that margin.
            half3 RibbonGlow(float2 uv, half opacity)
            {
                half3 centre = GammaToLinearSpace(tex2D(_MainTex, float2(uv.x, 0.5)).rgb);
                float height = uv.y - 0.5;
                float halo = exp(-0.42 * height * height);
                return half3(1.0, 0.83, 0.36) * (0.22 * centre.r * halo * opacity);
            }

            half4 frag(CanvasVaryings input) : SV_Target
            {
                bool ribbon = _BorderRibbon > 0.5;
                float2 uv = input.uv;
                if (ribbon) uv.y = saturate(uv.y);
                half4 sprite = tex2D(_MainTex, uv);
                half3 linearColor = GammaToLinearSpace(sprite.rgb);
                half mask = _RGBRGBA != 0 ? sprite.a : linearColor.r;
                half3 light = GammaToLinearSpace(input.color.rgb) * _Color.rgb;
                if (_Main_Texture_No == 0) light *= linearColor;

                // A zero-alpha card emits light without attenuating the destination.
                half opacity = saturate(mask * input.color.a * _Color.a * _Multiply);
                half3 emission = light * mask;
                if (ribbon)
                    emission = LinearToGammaSpace(light) * opacity + RibbonGlow(input.uv, input.color.a);

                half4 result = half4(emission, opacity);
                #ifdef UNITY_UI_CLIP_RECT
                result *= UnityGet2DClipping(input.localPosition, _ClipRect);
                #endif
                #ifdef UNITY_UI_ALPHACLIP
                clip(result.a - 0.001);
                #endif
                return result;
            }
            ENDCG
        }
    }
}
