Shader "Hidden/ArisStudio/BgFilter"
{
    Properties
    {
        _ColorFilterR ("Scenario Red", Vector) = (1,0,0,0)
        _ColorFilterG ("Scenario Green", Vector) = (0,1,0,0)
        _ColorFilterB ("Scenario Blue", Vector) = (0,0,1,0)
        _ColorIntensity ("Scenario Filter Intensity", Range(0,1)) = 0
        _ThresholdParams ("Scenario Threshold", Vector) = (0,0,0,0)
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)

        _Gray ("Grayscale", Range(0, 1)) = 0
        _Sepia ("Sepia", Range(0, 1)) = 0
        _Blur ("Blur", Range(0, 5)) = 0
        _TintColor ("Tint Color", Color) = (1, 0, 0, 0)

        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255

        _ColorMask ("Color Mask", Float) = 15

        [Toggle(UNITY_UI_ALPHACLIP)] _UseUIAlphaClip ("Use Alpha Clip", Float) = 0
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
        Blend SrcAlpha OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            Name "Default"

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            #include "UnityCG.cginc"
            #include "UnityUI.cginc"

            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #pragma multi_compile_local _ _COLOR_FILTER_MODE
            #pragma multi_compile_local _ UNITY_UI_ALPHACLIP

            float4 _ColorFilterR, _ColorFilterG, _ColorFilterB, _ThresholdParams;
            float _ColorIntensity;

            sampler2D _MainTex;
            float4 _MainTex_ST, _ClipRect, _TintColor;
            fixed4 _Color, _TextureSampleAdd;
            float _Gray, _Sepia, _Blur;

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
                output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                output.color = input.color * _Color;
                return output;
            }

            float4 SampleRing(float2 uv, float radius, float level)
            {
                float2 diagonal = float2(radius, radius);
                float2 mirror = float2(radius, -radius);
                return (tex2Dlod(_MainTex, float4(uv + diagonal, 0, level))
                      + tex2Dlod(_MainTex, float4(uv - diagonal, 0, level))
                      + tex2Dlod(_MainTex, float4(uv + mirror, 0, level))
                      + tex2Dlod(_MainTex, float4(uv - mirror, 0, level))) / 4.0;
            }

            float4 SampleBackground(float2 uv)
            {
                float4 result = 0;
                if (_Blur <= 0.0001)
                    result = tex2D(_MainTex, uv);
                else
                {
                    // Two rings at radial distances 0.75 and 2.75 sigma. Integrate the
                    // Gaussian tail beyond their midpoint, leaving the rest for the core.
                    float sigma = _Blur / 600.0;
                    float diagonalStep = sigma / sqrt(2.0);
                    float level = 2.0 * saturate(_Blur);
                    float tail = exp(-0.5 * 1.75 * 1.75);
                    float4 core = SampleRing(uv, 0.75 * diagonalStep, level);
                    float4 outer = SampleRing(uv, 2.75 * diagonalStep, level);
                    result = lerp(core, outer, tail);
                }
                return result;
            }

            float3 GradeColor(float3 rgb)
            {
                float gray = dot(rgb, float3(0.30, 0.59, 0.11));
                rgb = lerp(rgb, gray.xxx, saturate(_Gray));
                float luminance = dot(rgb, float3(0.299, 0.587, 0.114));
                float3 warm = luminance * float3(1.2, 1.0, 0.8) * 0.8;
                rgb = lerp(rgb, saturate(warm), saturate(_Sepia));
                return lerp(rgb, rgb * _TintColor.rgb, saturate(_TintColor.a));
            }

            fixed4 frag(CanvasVaryings input) : SV_Target
            {
                float4 pixel = (SampleBackground(input.uv) + _TextureSampleAdd) * input.color;
                #ifdef UNITY_UI_CLIP_RECT
                pixel.a *= UnityGet2DClipping(input.localPosition, _ClipRect);
                #endif
                #ifdef UNITY_UI_ALPHACLIP
                clip(pixel.a - 0.001);
                #endif
                pixel.rgb = GradeColor(pixel.rgb);
                #ifdef _COLOR_FILTER_MODE
                float3 transformed = float3(dot(pixel.rgb, _ColorFilterR.xyz),
                                            dot(pixel.rgb, _ColorFilterG.xyz),
                                            dot(pixel.rgb, _ColorFilterB.xyz));
                pixel.rgb = lerp(pixel.rgb, transformed, _ColorIntensity);
                #endif
                return pixel;
            }
            ENDCG
        }
    }
}
