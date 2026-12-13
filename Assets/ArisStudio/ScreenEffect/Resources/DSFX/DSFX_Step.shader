Shader "Hidden/ArisStudio/DSFX/Step"
{
    Properties
    {
        _Tex_Main            ("Tex_Main", 2D) = "white" {}
        _Tex_Mask            ("Tex_Mask", 2D) = "white" {}
        _Tex_Distort         ("Tex_Distort", 2D) = "white" {}

        _Color               ("Color", Color) = (1, 1, 1, 1)
        _Multiply            ("Multiply", Float) = 1
        _Multipy             ("Multipy", Float) = 1
        _RGBRGBA             ("RGB>RGBA", Float) = 0
        _Main_Texture_No     ("Main_Texture_No", Float) = 0

        _Main_Speed_X        ("Main_Speed_X", Float) = 0
        _Main_Speed_Y        ("Main_Speed_Y", Float) = 0
        _Mask_Speed_X        ("Mask_Speed_X", Float) = 0
        _Mask_Speed_Y        ("Mask_Speed_Y", Float) = 0
        _Dis_Speed_X         ("Dis_Speed_X", Float) = 0
        _Dis_Speed_Y         ("Dis_Speed_Y", Float) = 0
        _Distortion_Power_X  ("Distortion_Power_X", Float) = 0
        _Distortion_Power_Y  ("Distortion_Power_Y", Float) = 0

        _Step_Scroll_Use                   ("Step_Scroll_Use", Float) = 1
        _Step_Power                        ("Step_Power", Float) = 1
        _Step_Custom_DataVertex_color_Use  ("Step_Custom_Data/Vertex_color_Use", Float) = 0
        _Vertex_Alpha_Use                  ("Vertex_Alpha_Use", Float) = 0
        _UV_Add_Use                        ("UV_Add_Use", Float) = 0
        _UV_Add_TilingOffset               ("UV_Add_Tiling/Offset", Vector) = (0,0,0,0)

        _Custom_Data_Main_Offset_Use     ("Custom_Data_Main_Offset_Use", Float) = 0
        _Custom_Data_Mask_Offset_Use     ("Custom_Data_Mask_Offset_Use", Float) = 0
        _Custom_Data_Mask_Offset_Usecustom78 ("Custom_Data_Mask_Offset_Use", Float) = 0
        _Custom_Data_Distort_Power_Use   ("Custom_Data_Distort_Power_Use", Float) = 0

        _SrcBlend            ("SrcBlend", Float) = 1
        _DstBlend            ("DstBlend", Float) = 10
        _SrcBlendAlpha       ("SrcBlendAlpha", Float) = 1
        _DstBlendAlpha       ("DstBlendAlpha", Float) = 10
        _Cull_Mode           ("Cull_Mode", Float) = 2
        _ZTest_Mode          ("ZTest_Mode", Float) = 4
        _ZWrite_Mode         ("ZWrite_Mode", Float) = 0
        _ZOffsetFactor       ("ZOffsetFactor", Float) = 0
        _ZOffsetUnits        ("ZOffsetUnits", Float) = 0

        _StepDistortMode     ("StepDistortMode", Int) = 0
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
            sampler2D _Tex_Distort;
            float4 _Tex_Distort_ST;
            float _Dis_Speed_X, _Dis_Speed_Y, _Distortion_Power_X, _Distortion_Power_Y;
            float _UV_Add_Use;
            float4 _UV_Add_TilingOffset;
            int _StepDistortMode;
            float _Step_Scroll_Use, _Step_Power, _Step_Custom_DataVertex_color_Use;
            float _Vertex_Alpha_Use, _Main_Texture_No;
            float _Custom_Data_Main_Offset_Use, _Custom_Data_Mask_Offset_Use;
            float _Custom_Data_Mask_Offset_Usecustom78, _Custom_Data_Distort_Power_Use;

            float Reveal(float mask, ParticleData particle)
            {
                if (_Step_Scroll_Use == 0.0)
                    return step(_Step_Power, mask);

                float threshold = _Step_Custom_DataVertex_color_Use != 0.0
                    ? 1.0 - particle.color.a : particle.custom1.x;
                // Feather animated contours over one pixel, keeping flat areas fully covered.
                float distanceToEdge = mask - threshold;
                float radius = 0.5 * fwidth(distanceToEdge);
                if (radius < 0.00001) return step(threshold, mask);
                return smoothstep(-radius, radius, distanceToEdge);
            }

            float4 Shade(ParticleData particle) : SV_Target
            {
                float2 mainUV = ScrollUV(particle.uv, _Tex_Main_ST, float2(_Main_Speed_X, _Main_Speed_Y));
                float2 maskUV = ScrollUV(particle.uv, _Tex_Mask_ST, float2(_Mask_Speed_X, _Mask_Speed_Y));
                if (_Custom_Data_Main_Offset_Use != 0.0) mainUV += particle.custom1.zw;
                if (_StepDistortMode == 1)
                {
                    float2 fieldUV = ScrollUV(particle.uv, _Tex_Distort_ST, float2(_Dis_Speed_X, _Dis_Speed_Y));
                    float2 strength = float2(_Distortion_Power_X, _Distortion_Power_Y);
                    if (_Custom_Data_Distort_Power_Use != 0.0) strength += particle.custom2.xy;
                    float2 flow = FlowOffset(_Tex_Distort, fieldUV + float2(0.0, 1.0), strength,
                                             particle.uv, _UV_Add_Use, _UV_Add_TilingOffset);
                    mainUV += flow;
                    maskUV += flow;
                    if (_Custom_Data_Mask_Offset_Usecustom78 != 0.0) maskUV += particle.custom2.zw;
                }
                else if (_Custom_Data_Mask_Offset_Use != 0.0)
                    maskUV += particle.custom2.xy;

                float mask = LinearRGB(tex2D(_Tex_Mask, maskUV).rgb).r;
                float4 surface = LinearSample(tex2D(_Tex_Main, mainUV));
                float3 color = SurfaceRGB(surface, _Main_Texture_No) * LinearRGB(particle.color.rgb) * _Color.rgb;
                float fade = _Vertex_Alpha_Use != 0.0 ? 1.0 : particle.color.a;
                float opacity = Reveal(mask, particle) * Coverage(surface, _RGBRGBA) * fade;
                return Premultiplied(color, opacity * _Color.a * _Multiply);
            }
            ENDCG
        }
    }

    Fallback Off
}
