Shader "Hidden/ArisStudio/DSFX/WaterDistortion"
{
    Properties
    {
        _Main_TexRGBA        ("Main_Tex (RGBA)", 2D) = "white" {}
        _Sub_Tex             ("Sub_Tex", 2D) = "white" {}
        _Tex_Distort         ("Tex_Distort", 2D) = "white" {}

        _MainColor           ("MainColor", Color) = (1, 1, 1, 1)
        _SubColor            ("SubColor", Color) = (2, 2, 2, 1)
        _Mutipy              ("Mutipy", Float) = 1

        _Main_Speed_X        ("Main_Speed_X", Float) = 0
        _Main_Speed_Y        ("Main_Speed_Y", Float) = 0
        _Sub_Speed_X         ("Sub_Speed_X", Float) = 0
        _Sub_Speed_Y         ("Sub_Speed_Y", Float) = 0
        _Dis_Speed_X         ("Dis_Speed_X", Float) = 0
        _Dis_Speed_Y         ("Dis_Speed_Y", Float) = 0
        _Distortion_Power_X  ("Distortion_Power_X", Float) = 0
        _Distortion_Power_Y  ("Distortion_Power_Y", Float) = 0

        _GCustom_Data_Use    ("[G]Custom_Data_Use", Float) = 1
        _GColor_Sharpness    ("[G]Color_Sharpness", Float) = 20
        _GDisappear_Offset   ("[G]Disappear_Offset", Float) = 0
        _BCustom_Data_Use    ("[B]Custom_Data_Use", Float) = 1
        _BDisappear_Offset   ("[B]Disappear_Offset", Float) = 0
        _BColor_Sharpness    ("[B]Color_Sharpness", Float) = 20
        _Shadow_Value        ("Shadow_Value", Float) = -0.55
        _Shadow_Glow_Value   ("Shadow_Glow_Value", Float) = 20
        _Custom_Data_Shadow_Value_Use ("Custom_Data_Shadow_Value_Use", Float) = 1
        _Custom_Data_MainRB_Offset_Use ("Custom_Data_Main[R,B]_Offset_Use", Float) = 0
        _Custom_Data_Distort_Power_Offset_Use ("Custom_Data_Distort_Power_Offset_Use", Float) = 0
        _UV_Add_Use          ("UV_Add_Use", Float) = 0
        _UV_Add_TilingOffset ("UV_Add_TilingOffset", Vector) = (0,0,0,0)
        _AlphaClip_Value     ("AlphaClip_Value", Float) = 0

        _SrcBlend            ("SrcBlend", Float) = 5
        _DstBlend            ("DstBlend", Float) = 10
        _SrcBlendAlpha       ("SrcBlendAlpha", Float) = 5
        _DstBlendAlpha       ("DstBlendAlpha", Float) = 10
        _Cull_Mode           ("Cull_Mode", Float) = 2
        _ZTest_Mode          ("ZTest_Mode", Float) = 4
        _ZWrite_Mode         ("ZWrite_Mode", Float) = 0
        _ZOffsetFactor       ("ZOffsetFactor", Float) = 0
        _ZOffsetUnits        ("ZOffsetUnits", Float) = 0

        _WaterMode           ("WaterMode", Int) = 0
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

            sampler2D _Main_TexRGBA;
            float4 _Main_TexRGBA_ST, _MainColor;
            float _Main_Speed_X, _Main_Speed_Y;
            float _GCustom_Data_Use, _BCustom_Data_Use;
            float _GDisappear_Offset, _BDisappear_Offset, _GColor_Sharpness;
            float _Shadow_Value, _Shadow_Glow_Value;
            sampler2D _Tex_Distort;
            float4 _Tex_Distort_ST;
            float _Dis_Speed_X, _Dis_Speed_Y, _Distortion_Power_X, _Distortion_Power_Y;
            float _UV_Add_Use;
            float4 _UV_Add_TilingOffset;
            sampler2D _Sub_Tex;
            float4 _Sub_Tex_ST, _SubColor;
            float _Sub_Speed_X, _Sub_Speed_Y, _Mutipy;
            float _Custom_Data_Distort_Power_Offset_Use, _Custom_Data_MainRB_Offset_Use;
            float _Custom_Data_Shadow_Value_Use, _BColor_Sharpness, _AlphaClip_Value;
            int _WaterMode;

            float2 WaterFlow(float2 uv, float2 extraStrength)
            {
                float2 fieldUV = ScrollUV(uv, _Tex_Distort_ST, float2(_Dis_Speed_X, _Dis_Speed_Y));
                float2 strength = float2(_Distortion_Power_X, _Distortion_Power_Y);
                if (_Custom_Data_Distort_Power_Offset_Use != 0.0) strength += extraStrength;
                return FlowOffset(_Tex_Distort, fieldUV + float2(0.0, 1.0), strength,
                                  uv, _UV_Add_Use, _UV_Add_TilingOffset);
            }

            float4 Shade(ParticleData particle) : SV_Target
            {
                // Custom1 controls foam, depth, shadow and horizontal scale. Custom2 drives motion.
                float2 flow = WaterFlow(particle.uv, particle.custom2.zw);
                float2 mainUV = TransformUV(particle.uv, _Main_TexRGBA_ST);
                mainUV.x *= particle.custom1.w;
                mainUV += _Custom_Data_MainRB_Offset_Use != 0.0
                    ? particle.custom2.xy : float2(_Main_Speed_X, _Main_Speed_Y) * _Time.y;
                float2 detailUV = ScrollUV(particle.uv, _Sub_Tex_ST, float2(_Sub_Speed_X, _Sub_Speed_Y));
                float4 water = tex2D(_Main_TexRGBA, mainUV + flow);
                float detail = tex2D(_Sub_Tex, detailUV + flow).g;

                float foamLevel = _GCustom_Data_Use != 0.0 ? particle.custom1.x : _GDisappear_Offset;
                float depth = _BCustom_Data_Use != 0.0 ? particle.custom1.y : _BDisappear_Offset;
                float shadow = _Custom_Data_Shadow_Value_Use != 0.0 ? particle.custom1.z : _Shadow_Value;
                float foam = Dissolve(saturate(water.g + detail), foamLevel, _GColor_Sharpness);
                float visible = water.b > depth ? 1.0 : 0.0;
                float rim = water.b + shadow < depth ? 1.0 : 0.0;
                if (_WaterMode == 1)
                {
                    visible = Dissolve(water.b, depth, _BColor_Sharpness);
                    rim = Dissolve(depth, water.b + shadow, _Shadow_Glow_Value);
                }

                float opacity = saturate(visible * water.a * particle.color.a * _MainColor.a * _Mutipy);
                clip(opacity - _AlphaClip_Value);
                float3 body = LinearRGB(water.rgb).r * LinearRGB(particle.color.rgb) * _MainColor.rgb;
                float3 color = lerp(body, _SubColor.rgb, saturate(foam + rim));
                return float4(TargetRGB(color * _Mutipy), opacity);
            }
            ENDCG
        }
    }

    Fallback Off
}
