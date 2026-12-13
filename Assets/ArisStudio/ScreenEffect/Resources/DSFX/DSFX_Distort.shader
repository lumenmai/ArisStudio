Shader "Hidden/ArisStudio/DSFX/Distort"
{
    Properties
    {
        _Tex_Main            ("Tex_Main", 2D) = "white" {}
        _Tex_Mask            ("Tex_Mask", 2D) = "white" {}
        _Tex_Distort         ("Tex_Distort", 2D) = "white" {}
        _Tex_DistortRG       ("Tex_Distort[R,G]", 2D) = "white" {}

        _Color               ("Color", Color) = (1, 1, 1, 1)
        _Multiply            ("Multiply", Float) = 1
        _Multipy             ("Multipy", Float) = 1
        _RGBRGBA             ("RGB>RGBA", Float) = 0
        _Main_Texture_No     ("Main_Texture_No", Float) = 0
        _Float0              ("Float0", Float) = 1

        _Main_Speed_X        ("Main_Speed_X", Float) = 0
        _Main_Speed_Y        ("Main_Speed_Y", Float) = 0
        _Mask_Speed_X        ("Mask_Speed_X", Float) = 0
        _Mask_Speed_Y        ("Mask_Speed_Y", Float) = 0
        _Tex_Mask_Speed_X    ("Tex_Mask_Speed_X", Float) = 0
        _Tex_Mask_Speed_Y    ("Tex_Mask_Speed_Y", Float) = 0
        _Dis_Speed_X         ("Dis_Speed_X", Float) = 0
        _Dis_Speed_Y         ("Dis_Speed_Y", Float) = 0
        _Distortion_Power_X  ("Distortion_Power_X", Float) = 0
        _Distortion_Power_Y  ("Distortion_Power_Y", Float) = 0
        _Main_Distortion_Use ("Main_Distortion_Use", Float) = 0
        _Mask_Distortion_Use ("Mask_Distortion_Use", Float) = 0
        _Main_Distort_Use    ("Main_Distort_Use", Float) = 0
        _Mask_Distort_Use    ("Mask_Distort_Use", Float) = 0
        _Alphaclip_Value     ("Alphaclip_Value", Float) = 0
        _AlphaPremultiplyOn  ("AlphaPremultiplyOn", Float) = 0

        _Custom_Data_MainMask_Offset_Use ("Custom_Data_Main/Mask_Offset_Use", Float) = 0
        _Custom_Data_Main_Offset_Use     ("Custom_Data_Main_Offset_Use", Float) = 0
        _Custom_Data_Mask_Offset_Use     ("Custom_Data_Mask_Offset_Use", Float) = 0
        _Custom_Data_Mask_Offset_Usecustom78 ("Custom_Data_Mask_Offset_Use", Float) = 0
        _Custom_Data_Distort_Power_Use   ("Custom_Data_Distort_Power_Use", Float) = 0
        _Custom_Data_Offset_Use          ("Custom_Data_Offset_Use", Float) = 0
        _UV_Add_Use                      ("UV_Add_Use", Float) = 0
        _UV_Add_TilingOffset             ("UV_Add_TilingOffset", Vector) = (0,0,0,0)

        _RTilingxyOffsetzw ("[R]Tiling[x,y]Offset[z,w]", Vector) = (1, 1, 0, 0)
        _RDistort_Speed_X ("[R]Distort_Speed_X", Float) = 0
        _RDistort_Speed_Y ("[R]Distort_Speed_Y", Float) = 0
        _RDistort_Power_X ("[R]Distort_Power_X", Float) = 0
        _RDistort_Power_Y ("[R]Distort_Power_Y", Float) = 0
        _GTilingxyOffsetzw ("[G]Tiling[x,y]Offset[z,w]", Vector) = (1, 1, 0, 0)
        _GDistort_Speed_X ("[G]Distort_Speed_X", Float) = 0
        _GDistort_Speed_Y ("[G]Distort_Speed_Y", Float) = 0
        _GDistort_Power_X ("[G]Distort_Power_X", Float) = 0
        _GDistort_Power_Y ("[G]Distort_Power_Y", Float) = 0
        _Tex_Main_Distort  ("Tex_Main_Distort", Float) = 0
        _Tex_Mask_Distort  ("Tex_Mask_Distort", Float) = 0

        _CustomData_MainTiling_CD1XYXY     ("CustomData_MainTiling_CD1", Vector) = (0,0,0,0)
        _CustomData_MainTiling_CD2XYXY     ("CustomData_MainTiling_CD2", Vector) = (0,0,0,0)
        _CustomData_MainOffset_CD1XYXY     ("CustomData_MainOffset_CD1", Vector) = (0,0,0,0)
        _CustomData_MainOffset_CD2XYXY     ("CustomData_MainOffset_CD2", Vector) = (0,0,0,0)
        _CustomData_MaskTiling_CD1XYXY     ("CustomData_MaskTiling_CD1", Vector) = (0,0,0,0)
        _CustomData_MaskTiling_CD2XYXY     ("CustomData_MaskTiling_CD2", Vector) = (0,0,0,0)
        _CustomData_MaskOffset_CD1XYXY     ("CustomData_MaskOffset_CD1", Vector) = (0,0,0,0)
        _CustomData_MaskOffset_CD2XYXY     ("CustomData_MaskOffset_CD2", Vector) = (0,0,0,0)
        _CustomData_DistortTiling_CD1XYXY  ("CustomData_DistortTiling_CD1", Vector) = (0,0,0,0)
        _CustomData_DistortTiling_CD2XYXY  ("CustomData_DistortTiling_CD2", Vector) = (0,0,0,0)
        _CustomData_DistortOffset_CD1XYXY  ("CustomData_DistortOffset_CD1", Vector) = (0,0,0,0)
        _CustomData_DistortOffset_CD2XYXY  ("CustomData_DistortOffset_CD2", Vector) = (0,0,0,0)
        _CustomData_DistortPower_CD2XYXY   ("CustomData_DistortPower_CD2", Vector) = (0,0,0,0)
        _CustomData_DistortTilingR_CD1XYXY ("CustomData_DistortTiling[R]_CD1", Vector) = (0,0,0,0)
        _CustomData_DistortTilingR_CD2XYXY ("CustomData_DistortTiling[R]_CD2", Vector) = (0,0,0,0)
        _CustomData_DistortOffsetR_CD1XYXY ("CustomData_DistortOffset[R]_CD1", Vector) = (0,0,0,0)
        _CustomData_DistortOffsetR_CD2XYXY ("CustomData_DistortOffset[R]_CD2", Vector) = (0,0,0,0)
        _CustomData_DistortPowerR_CD2XYXY  ("CustomData_DistortPower[R]_CD2", Vector) = (0,0,0,0)
        _CustomData_DistortTilingG_CD1XYXY ("CustomData_DistortTiling[G]_CD1", Vector) = (0,0,0,0)
        _CustomData_DistortTilingG_CD2XYXY ("CustomData_DistortTiling[G]_CD2", Vector) = (0,0,0,0)
        _CustomData_DistortOffsetG_CD1XYXY ("CustomData_DistortOffset[G]_CD1", Vector) = (0,0,0,0)
        _CustomData_DistortOffsetG_CD2XYXY ("CustomData_DistortOffset[G]_CD2", Vector) = (0,0,0,0)
        _CustomData_DistortPowerG_CD2XYXY  ("CustomData_DistortPower[G]_CD2", Vector) = (0,0,0,0)
        _CustomData_ShadingOffset_CD2_ShadowOffsetXYXY ("CustomData_ShadingOffset_CD2_ShadowOffset", Vector) = (0,0,0,0)

        _SrcBlend            ("SrcBlend", Float) = 1
        _DstBlend            ("DstBlend", Float) = 10
        _SrcBlendAlpha       ("SrcBlendAlpha", Float) = 1
        _DstBlendAlpha       ("DstBlendAlpha", Float) = 10
        _Cull_Mode           ("Cull_Mode", Float) = 2
        _ZTest_Mode          ("ZTest_Mode", Float) = 4
        _ZWrite_Mode         ("ZWrite_Mode", Float) = 0
        _ZOffsetFactor       ("ZOffsetFactor", Float) = 0
        _ZOffsetUnits        ("ZOffsetUnits", Float) = 0

        _DistortMode         ("DistortMode", Int) = 0
        _TexSlotMode         ("TexSlotMode", Int) = 0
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
            #pragma vertex FlowVert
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
            float4 _CustomData_MainTiling_CD1XYXY, _CustomData_MainTiling_CD2XYXY;
            float4 _CustomData_MainOffset_CD1XYXY, _CustomData_MainOffset_CD2XYXY;
            float4 _CustomData_DistortTiling_CD1XYXY, _CustomData_DistortTiling_CD2XYXY;
            float4 _CustomData_DistortOffset_CD1XYXY, _CustomData_DistortOffset_CD2XYXY;
            float4 _CustomData_DistortPower_CD2XYXY;
            float4 _CustomData_MaskTiling_CD1XYXY, _CustomData_MaskTiling_CD2XYXY;
            float4 _CustomData_MaskOffset_CD1XYXY, _CustomData_MaskOffset_CD2XYXY;
            float _Custom_Data_MainMask_Offset_Use, _Custom_Data_Distort_Power_Use;
            float _Main_Distortion_Use, _Mask_Distortion_Use;
            float _Main_Distort_Use, _Mask_Distort_Use;
            float _Tex_Mask_Speed_X, _Tex_Mask_Speed_Y;
            float _Alphaclip_Value, _AlphaPremultiplyOn;
            int _DistortMode;

            sampler2D _Tex_DistortRG;
            float4 _Tex_DistortRG_ST, _RTilingxyOffsetzw, _GTilingxyOffsetzw;
            float _RDistort_Speed_X, _RDistort_Speed_Y, _RDistort_Power_X, _RDistort_Power_Y;
            float _GDistort_Speed_X, _GDistort_Speed_Y, _GDistort_Power_X, _GDistort_Power_Y;
            float _Tex_Main_Distort, _Tex_Mask_Distort;
            float4 _CustomData_DistortTilingR_CD1XYXY, _CustomData_DistortTilingR_CD2XYXY;
            float4 _CustomData_DistortOffsetR_CD1XYXY, _CustomData_DistortOffsetR_CD2XYXY;
            float4 _CustomData_DistortTilingG_CD1XYXY, _CustomData_DistortTilingG_CD2XYXY;
            float4 _CustomData_DistortOffsetG_CD1XYXY, _CustomData_DistortOffsetG_CD2XYXY;
            float4 _CustomData_DistortPowerR_CD2XYXY, _CustomData_DistortPowerG_CD2XYXY;

            struct FlowData
            {
                float4 position : SV_POSITION;
                float4 color : COLOR;
                float2 mainUV : TEXCOORD0;
                float2 maskUV : TEXCOORD1;
                float4 fieldUV : TEXCOORD2;
                float4 strength : TEXCOORD3;
            };

            FlowData FlowVert(ParticleVertex input)
            {
                FlowData output;
                output.position = ParticlePosition(input.position);
                output.color = input.color;
                float4 first = input.custom1;
                float4 second = input.custom2;
                float2 mainUV = TransformUV(input.uv, _Tex_Main_ST);
                float2 maskUV = TransformUV(input.uv, _Tex_Mask_ST);
                if (_DistortMode == 0)
                {
                    if (_Custom_Data_MainMask_Offset_Use != 0.0)
                    {
                        mainUV += first.xy;
                        maskUV += first.zw;
                    }
                }
                else
                {
                    mainUV = CustomUV(mainUV, first, second,
                        _CustomData_MainTiling_CD1XYXY, _CustomData_MainTiling_CD2XYXY,
                        _CustomData_MainOffset_CD1XYXY, _CustomData_MainOffset_CD2XYXY);
                    maskUV = CustomUV(maskUV, first, second,
                        _CustomData_MaskTiling_CD1XYXY, _CustomData_MaskTiling_CD2XYXY,
                        _CustomData_MaskOffset_CD1XYXY, _CustomData_MaskOffset_CD2XYXY);
                }
                float2 maskSpeed = _DistortMode == 1 ? float2(_Tex_Mask_Speed_X, _Tex_Mask_Speed_Y)
                                                    : float2(_Mask_Speed_X, _Mask_Speed_Y);
                output.mainUV = mainUV + _Time.y * float2(_Main_Speed_X, _Main_Speed_Y);
                output.maskUV = maskUV + _Time.y * maskSpeed;

                if (_DistortMode == 2)
                {
                    float2 field = TransformUV(input.uv, _Tex_DistortRG_ST);
                    float2 red = CustomUV(TransformUV(field, _RTilingxyOffsetzw), first, second,
                        _CustomData_DistortTilingR_CD1XYXY, _CustomData_DistortTilingR_CD2XYXY,
                        _CustomData_DistortOffsetR_CD1XYXY, _CustomData_DistortOffsetR_CD2XYXY);
                    float2 green = CustomUV(TransformUV(field, _GTilingxyOffsetzw), first, second,
                        _CustomData_DistortTilingG_CD1XYXY, _CustomData_DistortTilingG_CD2XYXY,
                        _CustomData_DistortOffsetG_CD1XYXY, _CustomData_DistortOffsetG_CD2XYXY);
                    output.fieldUV = float4(red, green) + frac(_Time.y * float4(
                        _RDistort_Speed_X, _RDistort_Speed_Y, _GDistort_Speed_X, _GDistort_Speed_Y));
                    output.strength.xy = float2(_RDistort_Power_X, _RDistort_Power_Y)
                        + CustomPair(second, _CustomData_DistortPowerR_CD2XYXY);
                    output.strength.zw = float2(_GDistort_Power_X, _GDistort_Power_Y)
                        + CustomPair(second, _CustomData_DistortPowerG_CD2XYXY);
                }
                else
                {
                    float2 field = TransformUV(input.uv, _Tex_Distort_ST);
                    float2 strength = float2(_Distortion_Power_X, _Distortion_Power_Y);
                    float2 scroll = _Time.y * float2(_Dis_Speed_X, _Dis_Speed_Y);
                    if (_DistortMode == 1)
                    {
                        field = CustomUV(field, first, second,
                            _CustomData_DistortTiling_CD1XYXY, _CustomData_DistortTiling_CD2XYXY,
                            _CustomData_DistortOffset_CD1XYXY, _CustomData_DistortOffset_CD2XYXY);
                        strength += CustomPair(second, _CustomData_DistortPower_CD2XYXY);
                        scroll = frac(scroll);
                    }
                    else if (_Custom_Data_Distort_Power_Use != 0.0)
                        strength += second.xy;
                    output.fieldUV = float4(field + scroll, 0.0, 0.0);
                    output.strength = float4(strength, 0.0, 0.0);
                }
                return output;
            }

            // Layer selection is independent for the surface and its mask.
            float2 RouteFlow(float mode, float2 red, float2 green)
            {
                if (mode > 2.5) return red + green;
                if (mode > 1.5) return green;
                if (mode > 0.5) return red;
                return float2(0.0, 0.0);
            }

            float4 Shade(FlowData flow) : SV_Target
            {
                float2 mainUV = flow.mainUV;
                float2 maskUV = flow.maskUV;
                if (_DistortMode == 2)
                {
                    float2 red = tex2D(_Tex_DistortRG, flow.fieldUV.xy).r * flow.strength.xy;
                    float2 green = tex2D(_Tex_DistortRG, flow.fieldUV.zw).g * flow.strength.zw;
                    mainUV += RouteFlow(_Tex_Main_Distort, red, green);
                    maskUV += RouteFlow(_Tex_Mask_Distort, red, green);
                }
                else
                {
                    float2 shift = tex2D(_Tex_Distort, flow.fieldUV.xy).rg * flow.strength.xy;
                    float useMain = _DistortMode == 0 ? _Main_Distortion_Use : _Main_Distort_Use;
                    float useMask = _DistortMode == 0 ? _Mask_Distortion_Use : _Mask_Distort_Use;
                    if (useMain != 0.0) mainUV += shift;
                    if (useMask != 0.0) maskUV += shift;
                }

                float4 surface = LinearSample(tex2D(_Tex_Main, mainUV));
                float4 tint = LinearSample(flow.color) * _Color;
                float mask = LinearRGB(tex2D(_Tex_Mask, maskUV).rgb).r;
                // Texture alpha weights light even when red supplies the coverage.
                float3 energy = surface.rgb * tint.rgb * (surface.a * mask * _Multiply);
                float opacity = Coverage(surface, _RGBRGBA) * tint.a * mask;
                if (_DistortMode != 1) opacity *= flow.color.a * _Multiply;
                if (_DistortMode == 0)
                    return ParticleEnergy(energy, opacity);

                clip(saturate(opacity) - _Alphaclip_Value);
                return BlendOutput(energy, opacity, _AlphaPremultiplyOn);
            }
            ENDCG
        }
    }

    Fallback Off
}
