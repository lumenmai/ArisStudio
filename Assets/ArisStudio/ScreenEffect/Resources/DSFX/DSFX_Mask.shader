Shader "Hidden/ArisStudio/DSFX/Mask"
{
    Properties
    {
        _Tex_Main            ("Tex_Main", 2D) = "white" {}
        _Tex_Mask            ("Tex_Mask", 2D) = "white" {}

        _Color               ("Color", Color) = (1, 1, 1, 1)
        _Multiply            ("Multiply", Float) = 1
        _RGBRGBA             ("RGB>RGBA", Float) = 0
        _Main_Speed_X        ("Main_Speed_X", Float) = 0
        _Main_Speed_Y        ("Main_Speed_Y", Float) = 0
        _Mask_Speed_X        ("Mask_Speed_X", Float) = 0
        _Mask_Speed_Y        ("Mask_Speed_Y", Float) = 0
        _Custom_Data_MainMask_Offset_Use ("Custom_Data_Main/Mask_Offset_Use", Float) = 0
        _Custom_Data_Offset_Use          ("Custom_Data_Offset_Use", Float) = 0

        _SrcBlend            ("SrcBlend", Float) = 1
        _DstBlend            ("DstBlend", Float) = 10
        _SrcBlendAlpha       ("SrcBlendAlpha", Float) = 1
        _DstBlendAlpha       ("DstBlendAlpha", Float) = 10
        _Cull_Mode           ("Cull_Mode", Float) = 2
        _ZTest_Mode          ("ZTest_Mode", Float) = 4
        _ZWrite_Mode         ("ZWrite_Mode", Float) = 0
        _ZOffsetFactor       ("ZOffsetFactor", Float) = 0
        _ZOffsetUnits        ("ZOffsetUnits", Float) = 0
        _FXZOrigin           ("FXZOrigin", Float) = 0
        _FXZScale            ("FXZScale", Float) = 0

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

            sampler2D _Tex_Main, _Tex_Mask;
            float4 _Tex_Main_ST, _Tex_Mask_ST, _Color;
            float _Main_Speed_X, _Main_Speed_Y, _Mask_Speed_X, _Mask_Speed_Y;
            float _Multiply, _RGBRGBA;
            float _Custom_Data_MainMask_Offset_Use, _Custom_Data_Offset_Use;

            float4 Shade(ParticleData particle) : SV_Target
            {
                float2 mainUV = ScrollUV(particle.uv, _Tex_Main_ST, float2(_Main_Speed_X, _Main_Speed_Y));
                float2 maskUV = ScrollUV(particle.uv, _Tex_Mask_ST, float2(_Mask_Speed_X, _Mask_Speed_Y));
                if (_Custom_Data_MainMask_Offset_Use != 0.0)
                {
                    mainUV += particle.custom1.xy;
                    maskUV += particle.custom1.zw;
                }
                else if (_Custom_Data_Offset_Use != 0.0)
                    mainUV += particle.custom1.xy;

                float4 surface = LinearSample(tex2D(_Tex_Main, mainUV));
                float mask = LinearRGB(tex2D(_Tex_Mask, maskUV).rgb).r;
                float4 tint = LinearSample(particle.color) * _Color;
                float gain = mask * _Multiply;
                float3 modulation = _RGBRGBA != 0.0 ? surface.aaa : surface.rgb;
                float3 energy = surface.rgb * modulation * tint.rgb * gain;
                float opacity = Coverage(surface, _RGBRGBA) * gain * tint.a * particle.color.a;
                return ParticleEnergy(energy, opacity);
            }
            ENDCG
        }
    }

    Fallback Off
}
