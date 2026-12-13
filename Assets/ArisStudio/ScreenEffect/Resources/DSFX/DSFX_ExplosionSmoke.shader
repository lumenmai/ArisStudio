Shader "Hidden/ArisStudio/DSFX/ExplosionSmoke"
{
    Properties
    {
        _Main_TexRGBA      ("Main_Tex (RGBA)", 2D) = "white" {}
        _Tex_Main          ("Tex_Main", 2D) = "white" {}
        _Tex_Distort       ("Tex_Distort", 2D) = "white" {}

        _MainColor         ("MainColor", Color) = (1, 1, 1, 1)
        _GColor            ("[G]Color", Color) = (1, 0.298946, 0, 0)
        _RColor            ("[R]Color", Color) = (1, 1, 1, 1)
        _SubColor          ("SubColor", Color) = (2, 2, 2, 1)
        _Color             ("Color", Color) = (1, 1, 1, 1)

        _Multiply          ("Multiply", Float) = 1
        _Mutiply           ("Mutiply", Float) = 1
        _GColor_Sharpness  ("[G]Color_Sharpness", Float) = 20
        _Shadow_Value      ("Shadow_Value", Float) = 0.95
        _Shadow_Color_Multiply ("Shadow_Color_Multiply", Float) = 1
        _BDisappear_Offset ("[B]Disappear_Offset", Float) = 0
        _GDisappear_Offset ("[G]Disappear_Offset", Float) = 0
        _BCustom_Data_Use  ("[B]Custom_Data_Use", Float) = 1
        _GCustom_Data_Use  ("[G]Custom_Data_Use", Float) = 1
        _Color_Custom_Data_Use ("Color_Custom_Data_Use", Float) = 1
        _Main_Texture_No   ("Main_Texture_No", Float) = 0
        _RGBRGBA           ("RGB>RGBA", Float) = 0
        _Main_Speed_X      ("Main_Speed_X", Float) = 0
        _Main_Speed_Y      ("Main_Speed_Y", Float) = 0
        _Custom_Data_MainMask_Offset_Use ("Custom_Data_Main/Mask_Offset_Use", Float) = 0
        _Custom_Data_Main_Offset_Use     ("Custom_Data_Main_Offset_Use", Float) = 0

        _GColor_Glow_Value ("[G]Color_Glow_Value", Float) = 20
        _GStep_Value       ("[G]Step_Value", Float) = 0
        _GColor_Power      ("[G]Color_Power", Float) = 0
        _GColor_Offset_X   ("[G]Color_Offset_X", Float) = 0
        _GColor_Offset_Y   ("[G]Color_Offset_Y", Float) = 0
        _BStep_Glow_Value  ("[B]Step_Glow_Value", Float) = 20
        _BStep_Value       ("[B]Step_Value", Float) = 0
        _Shadow_Power      ("Shadow_Power", Float) = 0
        _Shadow_Offset_X   ("Shadow_Offset_X", Float) = 0
        _Shadow_Offset_Y   ("Shadow_Offset_Y", Float) = 0
        _Shadow_Glow_Value ("Shadow_Glow_Value", Float) = 20
        _Distortion_Power_X("Distortion_Power_X", Float) = 0
        _Distortion_Power_Y("Distortion_Power_Y", Float) = 0
        _Dis_Speed_X       ("Dis_Speed_X", Float) = 0
        _Dis_Speed_Y       ("Dis_Speed_Y", Float) = 0
        _Alphaclip_Value   ("Alphaclip_Value", Float) = 0
        _Vertex_Alpha_Use   ("Vertex_Alpha_Use", Float) = 0
        _Vertex_Alpha_Color ("Vertex_Alpha_Color", Float) = 0
        _AlphaPremultiplyOn ("AlphaPremultiplyOn", Float) = 0

        _CustomData_MainTiling_CD1XYXY    ("CustomData_MainTiling_CD1", Vector) = (0,0,0,0)
        _CustomData_MainTiling_CD2XYXY    ("CustomData_MainTiling_CD2", Vector) = (0,0,0,0)
        _CustomData_MainOffset_CD1XYXY    ("CustomData_MainOffset_CD1", Vector) = (0,0,0,0)
        _CustomData_MainOffset_CD2XYXY    ("CustomData_MainOffset_CD2", Vector) = (0,0,0,0)
        _CustomData_StepValue_CD1XYXY     ("CustomData_StepValue_CD1", Vector) = (0,0,0,0)
        _CustomData_DistortTiling_CD1XYXY ("CustomData_DistortTiling_CD1", Vector) = (0,0,0,0)
        _CustomData_DistortTiling_CD2XYXY ("CustomData_DistortTiling_CD2", Vector) = (0,0,0,0)
        _CustomData_DistortOffset_CD1XYXY ("CustomData_DistortOffset_CD1", Vector) = (0,0,0,0)
        _CustomData_DistortOffset_CD2XYXY ("CustomData_DistortOffset_CD2", Vector) = (0,0,0,0)
        _CustomData_DistortPower_CD2XYXY  ("CustomData_DistortPower_CD2", Vector) = (0,0,0,0)
        _CustomData_ShadingPower_CD1_GColorShadowXYXY ("CustomData_ShadingPower_CD1", Vector) = (0,0,0,0)
        _CustomData_ShadingOffset_CD2_GColorOffsetXYXY ("CustomData_ShadingOffset_CD2_GColor", Vector) = (0,0,0,0)
        _CustomData_ShadingOffset_CD2_ShadowOffsetXYXY ("CustomData_ShadingOffset_CD2_Shadow", Vector) = (0,0,0,0)

        _SrcBlend            ("SrcBlend", Float) = 5
        _DstBlend            ("DstBlend", Float) = 10
        _SrcBlendAlpha       ("SrcBlendAlpha", Float) = 5
        _DstBlendAlpha       ("DstBlendAlpha", Float) = 10
        _Cull_Mode           ("Cull_Mode", Float) = 2
        _ZTest_Mode          ("ZTest_Mode", Float) = 4
        _ZWrite_Mode         ("ZWrite_Mode", Float) = 0
        _ZOffsetFactor       ("ZOffsetFactor", Float) = 0
        _ZOffsetUnits        ("ZOffsetUnits", Float) = 0

        _SmokeMode           ("SmokeMode", Int) = 0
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
            float4 _CustomData_MainTiling_CD1XYXY, _CustomData_MainTiling_CD2XYXY;
            float4 _CustomData_MainOffset_CD1XYXY, _CustomData_MainOffset_CD2XYXY;
            float4 _CustomData_DistortTiling_CD1XYXY, _CustomData_DistortTiling_CD2XYXY;
            float4 _CustomData_DistortOffset_CD1XYXY, _CustomData_DistortOffset_CD2XYXY;
            float4 _CustomData_DistortPower_CD2XYXY;
            sampler2D _Tex_Main;
            float4 _Tex_Main_ST, _RColor, _GColor;
            float _Multiply, _Mutiply, _Shadow_Color_Multiply;
            float _Color_Custom_Data_Use, _Custom_Data_MainMask_Offset_Use;
            float _GStep_Value, _BStep_Value, _BStep_Glow_Value, _GColor_Glow_Value;
            float _GColor_Power, _Shadow_Power, _Shadow_Offset_X, _Shadow_Offset_Y;
            float _GColor_Offset_X, _GColor_Offset_Y;
            float _Vertex_Alpha_Use, _Alphaclip_Value, _AlphaPremultiplyOn;
            float4 _CustomData_StepValue_CD1XYXY, _CustomData_ShadingPower_CD1_GColorShadowXYXY;
            float4 _CustomData_ShadingOffset_CD2_GColorOffsetXYXY;
            float4 _CustomData_ShadingOffset_CD2_ShadowOffsetXYXY;
            int _SmokeMode;

            float3 SmokeBody(float density, float shadow, float3 tint)
            {
                float light = lerp(LinearRGB(density.xxx).r, _Shadow_Color_Multiply, shadow);
                return tint * light;
            }

            float4 HardSmoke(ParticleData particle)
            {
                float2 shift = _Custom_Data_MainMask_Offset_Use != 0.0
                    ? particle.custom1.xy : float2(_Main_Speed_X, _Main_Speed_Y) * _Time.y;
                float4 smoke = tex2D(_Main_TexRGBA, TransformUV(particle.uv, _Main_TexRGBA_ST) + shift);
                float limit = _BCustom_Data_Use != 0.0 ? particle.custom1.w : _BDisappear_Offset;
                float heat = _GCustom_Data_Use != 0.0 ? particle.custom1.z : _GDisappear_Offset;
                float3 flame = _Color_Custom_Data_Use != 0.0 ? particle.custom2.rgb : _GColor.rgb;

                float4 tint = LinearSample(particle.color) * _MainColor;
                float opacity = smoke.b > limit ? smoke.a * tint.a * _Multiply : 0.0;
                float shadow = smoke.b + _Shadow_Value < limit ? 1.0 : 0.0;
                float3 body = SmokeBody(smoke.r, shadow, tint.rgb);
                float glow = Dissolve(smoke.g, heat, _GColor_Sharpness);
                return BlendOutput(lerp(body, flame, glow) * _Multiply, opacity, 0.0);
            }

            float2 SmokeUV(ParticleData particle)
            {
                float2 uv = CustomUV(TransformUV(particle.uv, _Tex_Main_ST), particle.custom1, particle.custom2,
                    _CustomData_MainTiling_CD1XYXY, _CustomData_MainTiling_CD2XYXY,
                    _CustomData_MainOffset_CD1XYXY, _CustomData_MainOffset_CD2XYXY);
                float2 noiseUV = CustomUV(TransformUV(particle.uv, _Tex_Distort_ST), particle.custom1, particle.custom2,
                    _CustomData_DistortTiling_CD1XYXY, _CustomData_DistortTiling_CD2XYXY,
                    _CustomData_DistortOffset_CD1XYXY, _CustomData_DistortOffset_CD2XYXY);
                noiseUV += frac(_Time.y * float2(_Dis_Speed_X, _Dis_Speed_Y));
                float2 strength = float2(_Distortion_Power_X, _Distortion_Power_Y)
                    + CustomPair(particle.custom2, _CustomData_DistortPower_CD2XYXY);
                return uv + _Time.y * float2(_Main_Speed_X, _Main_Speed_Y) + tex2D(_Tex_Distort, noiseUV).rg * strength;
            }

            float4 SoftSmoke(ParticleData particle)
            {
                float2 uv = SmokeUV(particle);
                float4 smoke = tex2D(_Tex_Main, uv);
                float2 limits = float2(_GStep_Value, _BStep_Value)
                    + CustomPair(particle.custom1, _CustomData_StepValue_CD1XYXY);
                if (_Vertex_Alpha_Use != 0.0) limits.y = 1.0 - particle.color.a;

                float visible = Dissolve(smoke.b, limits.y, _BStep_Glow_Value);
                float opacity = saturate(visible * smoke.a * _RColor.a * particle.color.a * _Mutiply);
                clip(opacity - _Alphaclip_Value);

                // Sample the eroding silhouette on either side for a lit edge and a cast shadow.
                float2 bias = float2(_GColor_Power, _Shadow_Power)
                    + CustomPair(particle.custom1, _CustomData_ShadingPower_CD1_GColorShadowXYXY);
                float2 shadowUV = uv + float2(_Shadow_Offset_X, _Shadow_Offset_Y)
                    + CustomPair(particle.custom2, _CustomData_ShadingOffset_CD2_ShadowOffsetXYXY);
                float2 rimUV = uv + float2(_GColor_Offset_X, _GColor_Offset_Y)
                    + CustomPair(particle.custom2, _CustomData_ShadingOffset_CD2_GColorOffsetXYXY);
                float shadow = Dissolve(limits.y, tex2D(_Tex_Main, shadowUV).b + bias.y, _Shadow_Glow_Value);
                float rim = Dissolve(limits.y, tex2D(_Tex_Main, rimUV).b + bias.x, _GColor_Glow_Value);
                float glow = Dissolve(smoke.g, limits.x, _GColor_Glow_Value);
                float3 body = SmokeBody(smoke.r, shadow, LinearRGB(particle.color.rgb));
                float3 color = lerp(body, _GColor.rgb, saturate(glow + rim)) * _RColor.rgb;
                return BlendOutput(color * _Mutiply, opacity, _AlphaPremultiplyOn);
            }

            float4 Shade(ParticleData particle) : SV_Target
            {
                if (_SmokeMode == 1) return SoftSmoke(particle);
                return HardSmoke(particle);
            }
            ENDCG
        }
    }

    Fallback Off
}
