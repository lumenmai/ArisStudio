Shader "Hidden/ArisStudio/DSFX/Basic"
{
    Properties
    {
        _Texture              ("Texture", 2D) = "white" {}
        _Tex_Main             ("Tex_Main", 2D) = "white" {}
        _FX_TEX_FocusLine     ("FX_TEX_FocusLine", 2D) = "white" {}
        _TextureSample0       ("TextureSample0", 2D) = "white" {}
        _Main_TexRGBA         ("Main_TexRGBA", 2D) = "white" {}

        _Color                ("Color", Color) = (1, 1, 1, 1)
        _Color0               ("Color0", Color) = (1, 1, 1, 1)
        _Multiply             ("Multiply", Float) = 1
        _Mutiply              ("Mutiply", Float) = 1
        _Multiplier           ("Multiplier", Float) = 1
        _ColorIntensity       ("ColorIntensity", Float) = 1
        _Float0               ("Float0", Float) = 1
        _RGBRGBA              ("RGB>RGBA", Float) = 0
        _Main_Texture_No      ("Main_Texture_No", Float) = 0
        _Custom_Data_Offset_Use       ("Custom_Data_Offset_Use", Float) = 0
        _Custom_Data_MainMask_Offset_Use ("Custom_Data_Main/Mask_Offset_Use", Float) = 0

        _SrcBlend             ("SrcBlend", Float) = 1
        _DstBlend             ("DstBlend", Float) = 10
        _SrcBlendAlpha        ("SrcBlendAlpha", Float) = 1
        _DstBlendAlpha        ("DstBlendAlpha", Float) = 10
        _AlphaPremultiplyOn   ("AlphaPremultiplyOn", Float) = 0
        _Cull_Mode            ("Cull_Mode", Float) = 2
        _ZTest_Mode           ("ZTest_Mode", Float) = 4
        _ZWrite_Mode          ("ZWrite_Mode", Float) = 0
        _ZOffsetFactor        ("ZOffsetFactor", Float) = 0
        _ZOffsetUnits         ("ZOffsetUnits", Float) = 0

        _TexSlotMode          ("TexSlotMode", Int) = 0
        _UseColor0            ("UseColor0", Int) = 0
        _BasicMode            ("BasicMode", Int) = 1
        _FXZOrigin            ("FXZOrigin", Float) = 0
        _FXZScale             ("FXZScale", Float) = 0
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

        Blend [_SrcBlend] [_DstBlend], [_SrcBlendAlpha] [_DstBlendAlpha]
        Cull [_Cull_Mode]
        ZWrite [_ZWrite_Mode]
        ZTest [_ZTest_Mode]
        Offset [_ZOffsetFactor], [_ZOffsetUnits]

        Pass
        {
            CGPROGRAM
            #pragma vertex ParticleVert
            #pragma fragment Shade
            #pragma target 3.0
            #include "DSFX_Common.cginc"

            sampler2D _Texture, _Tex_Main, _FX_TEX_FocusLine, _Main_TexRGBA, _TextureSample0;
            float4 _Texture_ST, _Tex_Main_ST, _FX_TEX_FocusLine_ST, _Main_TexRGBA_ST, _TextureSample0_ST;
            float4 _Color, _Color0;
            float _Multiply, _Float0, _RGBRGBA, _Main_Texture_No;
            float _Custom_Data_Offset_Use, _Custom_Data_MainMask_Offset_Use;
            int _TexSlotMode, _BasicMode, _UseColor0;

            float4 SampleSurface(float2 uv, float2 shift)
            {
                float4 surface = tex2D(_Texture, TransformUV(uv, _Texture_ST) + shift);
                if (_TexSlotMode == 1)
                    surface = tex2D(_Tex_Main, TransformUV(uv, _Tex_Main_ST) + shift);
                else if (_TexSlotMode == 2)
                    surface = tex2D(_FX_TEX_FocusLine, TransformUV(uv, _FX_TEX_FocusLine_ST) + shift);
                else if (_TexSlotMode == 3)
                    surface = tex2D(_Main_TexRGBA, TransformUV(uv, _Main_TexRGBA_ST) + shift);
                return surface;
            }

            float4 Shade(ParticleData particle) : SV_Target
            {
                float useShift = _BasicMode == 3 ? _Custom_Data_MainMask_Offset_Use : _Custom_Data_Offset_Use;
                float2 shift = float2(0.0, 0.0);
                if (_BasicMode <= 4 && useShift != 0.0)
                    shift = particle.custom1.xy;

                float4 surface = LinearSample(SampleSurface(particle.uv, shift));
                float4 vertex = LinearSample(particle.color);
                float4 tint = (_BasicMode == 6 || _UseColor0 != 0) ? _Color0 : _Color;
                float4 tinted = surface * vertex * tint;

                // Additive sprites carry their own coverage in alpha.
                if (_BasicMode == 4)
                    return float4(tinted.rgb * surface.a * vertex.a, 1.0);

                // The loader sets the depth test for overlay lines.
                if (_BasicMode == 5)
                {
                    float2 detailUV = TransformUV(particle.uv, _TextureSample0_ST);
                    return float4(tinted.rgb, tinted.a * tex2D(_TextureSample0, detailUV).a);
                }
                if (_BasicMode == 6)
                    return float4(TargetRGB(tinted.rgb * _Float0), tinted.a);

                float3 color = SurfaceRGB(surface, _Main_Texture_No) * vertex.rgb * tint.rgb;
                float coverage = Coverage(surface, _RGBRGBA);
                float opacity = coverage * vertex.a;
                if (_BasicMode == 3)
                {
                    float3 neutral = float3(1.0, 1.0, 1.0);
                    return float4(TargetRGB(lerp(neutral, color * _Multiply, opacity)), 1.0);
                }
                if (_BasicMode == 2)
                    return float4(TargetRGB(color * _Multiply), saturate(opacity * _Multiply));

                // Mode 1 emits even when the vertex or tint has little opacity.
                float gain = coverage * _Multiply;
                return ParticleEnergy(color * gain, gain * vertex.a * tint.a);
            }
            ENDCG
        }
    }

    Fallback Off
}
