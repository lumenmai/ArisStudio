Shader "SFill"
{
    Properties
    {
        _ColorFilterR ("Scenario Red", Vector) = (1, 0, 0, 0)
        _ColorFilterG ("Scenario Green", Vector) = (0, 1, 0, 0)
        _ColorFilterB ("Scenario Blue", Vector) = (0, 0, 1, 0)
        _ColorIntensity ("Scenario Filter Intensity", Range(0, 1)) = 0
        _ThresholdParams ("Scenario Threshold", Vector) = (0, 0, 0, 0)
        _Color ("Color", Color) = (1, 1, 1, 1)
        _FillColor ("FillColor", Color) = (1, 1, 1, 1)
        _FillPhase ("FillPhase", Range(0, 1)) = 0.0
        _ColorFilterMode ("Color Filter Mode", Float) = 0
        _ColorFilterAmount ("Color Filter Amount", Range(0, 1)) = 0
        [NoScaleOffset] _MainTex ("MainTex", 2D) = "white" {}
        _Cutoff ("Shadow alpha cutoff", Range(0, 1)) = 0.1
        [Toggle(_STRAIGHT_ALPHA_INPUT)] _StraightAlphaInput ("Straight Alpha Texture", Int) = 1
        [HideInInspector] _StencilRef ("Stencil Reference", Float) = 1
        [HideInInspector] [Enum(UnityEngine.Rendering.CompareFunction)] _StencilComp ("Stencil Comparison", Float) = 8

        // Existing materials serialize these settings even though SFill has no outline pass.
        [HideInInspector] _OutlineWidth ("Outline Width", Range(0, 8)) = 3
        [HideInInspector] _OutlineColor ("Outline Color", Color) = (1, 1, 0, 1)
        [HideInInspector] _OutlineReferenceTexWidth ("Reference Texture Width", Int) = 1024
        [HideInInspector] _ThresholdEnd ("Outline Threshold", Range(0, 1)) = 0.25
        [HideInInspector] _OutlineSmoothness ("Outline Smoothness", Range(0, 1)) = 1
        [HideInInspector] [MaterialToggle(_USE8NEIGHBOURHOOD_ON)] _Use8Neighbourhood ("Sample 8 Neighbours", Float) = 1
        [HideInInspector] _OutlineMipLevel ("Outline Mip Level", Range(0, 3)) = 0
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "RenderType" = "Transparent"
            "IgnoreProjector" = "True"
            "PreviewType" = "Plane"
        }
        Cull Off
        Lighting Off
        ZWrite Off
        Blend One OneMinusSrcAlpha
        Stencil
        {
            Ref [_StencilRef]
            Comp [_StencilComp]
            Pass Keep
        }

        CGINCLUDE
        #include "UnityCG.cginc"

        sampler2D _MainTex;

        struct SpritePoint
        {
            float4 localPos : POSITION;
            float2 atlas : TEXCOORD0;
            float4 tint : COLOR;
        };
        ENDCG

        Pass
        {
            Name "Normal"
            CGPROGRAM
            #pragma vertex ProjectSprite
            #pragma fragment PaintSprite
            #pragma multi_compile _ _STRAIGHT_ALPHA_INPUT
            #pragma multi_compile_local _ _COLOR_FILTER_MODE

            float4 _Color, _FillColor;
            float _FillPhase;
            float4 _ColorFilterR, _ColorFilterG, _ColorFilterB, _ThresholdParams;
            float _ColorIntensity, _ColorFilterMode, _ColorFilterAmount;

            struct SpriteSample
            {
                float4 screen : SV_POSITION;
                float2 atlas : TEXCOORD0;
                float4 tint : COLOR;
            };

            SpriteSample ProjectSprite(SpritePoint inputPoint)
            {
                SpriteSample sampleAt;
                sampleAt.screen = UnityObjectToClipPos(inputPoint.localPos);
                sampleAt.atlas = inputPoint.atlas;
                sampleAt.tint = inputPoint.tint;
                return sampleAt;
            }

            float3 GradeCharacter(float3 color)
            {
                float amount = saturate(_ColorFilterAmount);
                if (_ColorFilterMode > 0.5 && amount > 0.0001)
                {
                    const float3x3 sepia = float3x3(
                        0.358, 0.704, 0.136,
                        0.299, 0.587, 0.114,
                        0.239, 0.469, 0.091);
                    float gray = dot(color, float3(0.30, 0.59, 0.11));
                    float3 grade = _ColorFilterMode < 1.5 ? gray.xxx : mul(color, transpose(sepia)) * 0.8;
                    color = lerp(color, grade, amount);
                }
                #if defined(_COLOR_FILTER_MODE)
                    float3x3 scene = float3x3(_ColorFilterR.rgb, _ColorFilterG.rgb, _ColorFilterB.rgb);
                    color = lerp(color, mul(color, transpose(scene)), _ColorIntensity);
                #endif
                return color;
            }

            float4 PaintSprite(SpriteSample pixel) : SV_Target
            {
                float4 texel = tex2D(_MainTex, pixel.atlas);
                #ifdef _STRAIGHT_ALPHA_INPUT
                    texel.rgb *= texel.a;
                #endif

                // Vertex RGB already includes vertex opacity. A solid fill uses only coverage.
                float opacity = saturate(_Color.a);
                float coverage = texel.a * saturate(pixel.tint.a * opacity);
                float3 ink = texel.rgb * pixel.tint.rgb * (_Color.rgb * opacity);
                float3 painted = lerp(ink, _FillColor.rgb * _Color.rgb * coverage, _FillPhase);
                return float4(GradeCharacter(painted), coverage);
            }
            ENDCG
        }

        Pass
        {
            Name "Caster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            Offset 1, 1
            Fog { Mode Off }

            CGPROGRAM
            #pragma vertex ProjectShadow
            #pragma fragment CutShadow
            #pragma multi_compile_shadowcaster

            half _Cutoff;

            struct ShadowSample
            {
                V2F_SHADOW_CASTER;
                float4 atlasOpacity : TEXCOORD1;
            };

            ShadowSample ProjectShadow(appdata_base v, float4 tint : COLOR)
            {
                ShadowSample shadow;
                TRANSFER_SHADOW_CASTER(shadow)
                shadow.atlasOpacity = float4(v.texcoord.xyz, tint.a);
                return shadow;
            }

            float4 CutShadow(ShadowSample shadow) : SV_Target
            {
                half mask = tex2D(_MainTex, shadow.atlasOpacity.xy).a;
                clip(mask * shadow.atlasOpacity.w - _Cutoff);
                SHADOW_CASTER_FRAGMENT(shadow)
            }
            ENDCG
        }
    }
    Fallback "Diffuse"
}
