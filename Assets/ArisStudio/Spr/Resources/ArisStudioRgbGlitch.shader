// Spine-Atlas-safe RGB Glitch shader for character Glitch shape.
// Uses clip-space horizontal slice displacement + RGB chromatic ghost passes (never offsets
// packed Spine atlas UVs, so body-part alpha silhouettes remain razor-sharp with zero polygon leaks).
Shader "Hidden/ArisStudio/RgbGlitch"
{
    Properties
    {
        _ColorFilterR ("Scenario Red", Vector) = (1,0,0,0)
        _ColorFilterG ("Scenario Green", Vector) = (0,1,0,0)
        _ColorFilterB ("Scenario Blue", Vector) = (0,0,1,0)
        _ColorIntensity ("Scenario Filter Intensity", Range(0,1)) = 0
        _ThresholdParams ("Scenario Threshold", Vector) = (0,0,0,0)
        [PerRendererData] _MainTex ("Base (RGB), Alpha (A)", 2D) = "white" {}
        _Color ("Color", Color) = (1, 1, 1, 1)
        _Black ("Black Point", Color) = (0, 0, 0, 0)
        _ColorFilterMode ("Color Filter Mode", Float) = 0
        _ColorFilterAmount ("Color Filter Amount", Range(0, 1)) = 0
        _GlitchIntensity ("Glitch Intensity", Range(0, 10)) = 1.0
        _PlayTime ("Play Time", Float) = -1
        [Toggle(_STRAIGHT_ALPHA_INPUT)] _StraightAlphaInput ("Straight Alpha Texture", Int) = 1

        [HideInInspector] _StencilComp ("Stencil Comparison", Float) = 8
        [HideInInspector] _Stencil ("Stencil ID", Float) = 0
        [HideInInspector] _StencilOp ("Stencil Operation", Float) = 0
        [HideInInspector] _StencilWriteMask ("Stencil Write Mask", Float) = 255
        [HideInInspector] _StencilReadMask ("Stencil Read Mask", Float) = 255
        [HideInInspector] _ColorMask ("Color Mask", Float) = 15
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
            "DisableBatching" = "True"
        }

        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }

        Blend One OneMinusSrcAlpha
        Cull Off
        ZWrite Off
        ZTest LEqual
        Lighting Off
        ColorMask [_ColorMask]

        CGINCLUDE
        #include "UnityCG.cginc"

        sampler2D _MainTex;
        float4 _MainTex_ST;
        float4 _Color;
        float4 _Black;
        float4 _ColorFilterR, _ColorFilterG, _ColorFilterB, _ThresholdParams;
        float _ColorIntensity;

        float3 ApplyScenarioColorFilter(float3 rgb)
        {
            #ifdef _COLOR_FILTER_MODE
            float3 filtered = float3(dot(rgb, _ColorFilterR.xyz), dot(rgb, _ColorFilterG.xyz), dot(rgb, _ColorFilterB.xyz));
            return lerp(rgb, filtered, _ColorIntensity);
            #else
            return rgb;
            #endif
        }

        float _ColorFilterMode;
        float _ColorFilterAmount;
        float _GlitchIntensity;
        float _PlayTime;

        struct appdata_t
        {
            float4 vertex : POSITION;
            float2 texcoord : TEXCOORD0;
            float4 color : COLOR;
        };

        struct v2f
        {
            float4 pos : SV_POSITION;
            float4 data : TEXCOORD0; // xy = uv, z = normalized screenY, w = quantized time
            float4 color : COLOR;
        };

        float Hash21(float2 p)
        {
            return frac(sin(dot(p, float2(12.9898, 78.233002))) * 43758.546875);
        }

        float GlitchTimeStep()
        {
            float t = (_PlayTime >= 0.0) ? _PlayTime : _Time.y;
            return floor(t * 14.0);
        }

        // Band selector in screen-Y: returns 1 on active torn horizontal slices, 0 on stable slices.
        float BandTearMask(float screenY, float tStep)
        {
            float coarse = floor(screenY * 13.0);
            float fine = floor(screenY * 37.0);
            float hCoarse = Hash21(float2(coarse, tStep * 0.13 + 1.7));
            float hFine = Hash21(float2(fine, tStep * 0.29 + 5.3));
            return (hCoarse > 0.68 || hFine > 0.84) ? 1.0 : 0.0;
        }

        float BandTearDir(float screenY, float tStep)
        {
            float coarse = floor(screenY * 13.0);
            float h = Hash21(float2(coarse + 3.1, tStep * 0.19));
            return (h > 0.5) ? 1.0 : -1.0;
        }

        v2f VertShift(appdata_t v, float clipShiftX)
        {
            v2f o;
            float4 clipPos = UnityObjectToClipPos(v.vertex);
            float screenY = (clipPos.y * _ProjectionParams.x / max(abs(clipPos.w), 1e-5) + 1.0) * 0.5;
            float tStep = GlitchTimeStep();
            clipPos.x += clipShiftX * saturate(_GlitchIntensity) * clipPos.w;
            o.pos = clipPos;
            o.data = float4(TRANSFORM_TEX(v.texcoord, _MainTex), screenY, tStep);
            o.color = v.color;
            return o;
        }

        float3 ApplyColorFilter(float3 rgb)
        {
            float filterAmt = saturate(_ColorFilterAmount);
            if (_ColorFilterMode > 0.5 && filterAmt > 0.0001)
            {
                float3 filtered;
                if (_ColorFilterMode < 1.5)
                {
                    float g = dot(rgb, float3(0.30, 0.59, 0.11));
                    filtered = float3(g, g, g);
                }
                else
                {
                    filtered = float3(
                        dot(rgb, float3(0.358, 0.704, 0.136)),
                        dot(rgb, float3(0.299, 0.587, 0.114)),
                        dot(rgb, float3(0.239, 0.469, 0.091))
                    ) * 0.8;
                }
                rgb = lerp(rgb, filtered, filterAmt);
            }
            return rgb;
        }

        // Returns premultiplied RGBA without double-premultiplying i.color.a
        // (SkeletonRenderer.pmaVertexColors already premultiplies i.color.rgb by i.color.a).
        float4 SampleBasePma(v2f i)
        {
            float4 tex = tex2D(_MainTex, i.data.xy);
            float colorAlpha = saturate(_Color.a);
            float alpha = tex.a * saturate(i.color.a * colorAlpha);

            #ifdef _STRAIGHT_ALPHA_INPUT
            float3 texPma = tex.rgb * tex.a;
            #else
            float3 texPma = tex.rgb;
            #endif

            float3 pmaRgb = ((tex.a - texPma) * _Black.rgb + texPma) * (_Color.rgb * colorAlpha) * i.color.rgb;
            return float4(pmaRgb, alpha);
        }
        ENDCG

        // Pass 0: Cyan chromatic ghost on active glitch strips (shifted right)
        Pass
        {
            Name "ChromaticCyan"
            CGPROGRAM
            #pragma multi_compile _ _STRAIGHT_ALPHA_INPUT
            #pragma multi_compile_local _ _COLOR_FILTER_MODE
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            v2f vert(appdata_t v)
            {
                float tStep = GlitchTimeStep();
                float sgn = (Hash21(float2(tStep, 2.3)) > 0.5) ? 1.0 : -1.0;
                return VertShift(v, sgn * 0.028);
            }

            float4 frag(v2f i) : SV_Target
            {
                if (BandTearMask(i.data.z, i.data.w) < 0.5) discard;
                float4 baseCol = SampleBasePma(i);
                float a = baseCol.a * 0.55;
                float3 cyan = ApplyColorFilter(baseCol.rgb * float3(0.15, 1.0, 1.15) * 0.55);
                return float4(ApplyScenarioColorFilter(cyan), a);
            }
            ENDCG
        }

        // Pass 1: Red-magenta chromatic ghost on active glitch strips (shifted left)
        Pass
        {
            Name "ChromaticRed"
            CGPROGRAM
            #pragma multi_compile _ _STRAIGHT_ALPHA_INPUT
            #pragma multi_compile_local _ _COLOR_FILTER_MODE
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            v2f vert(appdata_t v)
            {
                float tStep = GlitchTimeStep();
                float sgn = (Hash21(float2(tStep, 2.3)) > 0.5) ? 1.0 : -1.0;
                return VertShift(v, -sgn * 0.028);
            }

            float4 frag(v2f i) : SV_Target
            {
                if (BandTearMask(i.data.z, i.data.w) < 0.5) discard;
                float4 baseCol = SampleBasePma(i);
                float a = baseCol.a * 0.55;
                float3 red = ApplyColorFilter(baseCol.rgb * float3(1.15, 0.18, 0.42) * 0.55);
                return float4(ApplyScenarioColorFilter(red), a);
            }
            ENDCG
        }

        // Pass 2: Stable (untorn) horizontal body slices
        Pass
        {
            Name "StableBody"
            CGPROGRAM
            #pragma multi_compile _ _STRAIGHT_ALPHA_INPUT
            #pragma multi_compile_local _ _COLOR_FILTER_MODE
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            v2f vert(appdata_t v)
            {
                return VertShift(v, 0.0);
            }

            float4 frag(v2f i) : SV_Target
            {
                if (BandTearMask(i.data.z, i.data.w) > 0.5) discard;
                float4 baseCol = SampleBasePma(i);
                // Subtle digital scanline modulation on stable slices
                float scan = 0.94 + 0.06 * sin(i.data.z * 720.0 + i.data.w * 1.7);
                float3 rgb = ApplyColorFilter(baseCol.rgb * scan);
                return float4(ApplyScenarioColorFilter(rgb), baseCol.a);
            }
            ENDCG
        }

        // Pass 3: Displaced (torn) horizontal body slices (positive shift)
        Pass
        {
            Name "TornSlicePos"
            CGPROGRAM
            #pragma multi_compile _ _STRAIGHT_ALPHA_INPUT
            #pragma multi_compile_local _ _COLOR_FILTER_MODE
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            v2f vert(appdata_t v)
            {
                float tStep = GlitchTimeStep();
                float amp = 0.024 + 0.028 * Hash21(float2(tStep, 9.1));
                return VertShift(v, amp);
            }

            float4 frag(v2f i) : SV_Target
            {
                if (BandTearMask(i.data.z, i.data.w) < 0.5) discard;
                if (BandTearDir(i.data.z, i.data.w) < 0.0) discard;
                float4 baseCol = SampleBasePma(i);
                float3 rgb = ApplyColorFilter(baseCol.rgb * float3(0.92, 1.05, 1.12));
                return float4(ApplyScenarioColorFilter(rgb), baseCol.a);
            }
            ENDCG
        }

        // Pass 4: Displaced (torn) horizontal body slices (negative shift)
        Pass
        {
            Name "TornSliceNeg"
            CGPROGRAM
            #pragma multi_compile _ _STRAIGHT_ALPHA_INPUT
            #pragma multi_compile_local _ _COLOR_FILTER_MODE
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            v2f vert(appdata_t v)
            {
                float tStep = GlitchTimeStep();
                float amp = 0.024 + 0.028 * Hash21(float2(tStep, 4.7));
                return VertShift(v, -amp);
            }

            float4 frag(v2f i) : SV_Target
            {
                if (BandTearMask(i.data.z, i.data.w) < 0.5) discard;
                if (BandTearDir(i.data.z, i.data.w) >= 0.0) discard;
                float4 baseCol = SampleBasePma(i);
                float3 rgb = ApplyColorFilter(baseCol.rgb * float3(1.10, 0.90, 0.98));
                return float4(ApplyScenarioColorFilter(rgb), baseCol.a);
            }
            ENDCG
        }
    }

    FallBack Off
}
