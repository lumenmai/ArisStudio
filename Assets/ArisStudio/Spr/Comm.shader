Shader "Comm"
{
	Properties
	{
		_ColorFilterR ("Scenario Red", Vector) = (1,0,0,0)
		_ColorFilterG ("Scenario Green", Vector) = (0,1,0,0)
		_ColorFilterB ("Scenario Blue", Vector) = (0,0,1,0)
		_ColorIntensity ("Scenario Filter Intensity", Range(0,1)) = 0
		_ThresholdParams ("Scenario Threshold", Vector) = (0,0,0,0)
		[PerRendererData] _MainTex("Main Tex", 2D) = "white" {}
		_Color("Color (_Color)", Color) = (1,1,1,1)
		_Black("Black Point (_Black)", Color) = (0,0,0,0)
		_ColorFilterMode("Color Filter Mode", Float) = 0
		_ColorFilterAmount("Color Filter Amount", Range(0, 1)) = 0

		_PortraitNoiseTint("Tint", Color) = (0.2781, 0.7391, 1.398, 1)
		[NoScaleOffset] _PortraitNoiseTex("Noise Tex", 2D) = "black" {}
		// 1 = _PortraitNoiseTex is bound (set by SprState/CharState), 0 = analytic scan line fallback.
		[HideInInspector] _PortraitNoiseTexOn("Noise Tex Bound", Float) = 0
		_GlitchOffset("Glitch Offset", Float) = 0.005
		_GlitchThickness("Glitch Thickness", Float) = 900
		_GlitchFreq("Glitch Freq", Range(1, 0.5)) = 0.95
		_ScanLineSpeed("Scan Line Speed", Float) = 0.15

		[HideInInspector] _StencilComp("Stencil Comparison", Float) = 8
		[HideInInspector] _Stencil("Stencil ID", Float) = 0
		[HideInInspector] _StencilOp("Stencil Operation", Float) = 0
		[HideInInspector] _StencilWriteMask("Stencil Write Mask", Float) = 255
		[HideInInspector] _StencilReadMask("Stencil Read Mask", Float) = 255
		[HideInInspector] _ColorMask("Color Mask", Float) = 15
	}

	SubShader
	{
		Tags
		{
			"Queue" = "Transparent"
			"IgnoreProjector" = "True"
			"RenderType" = "Transparent"
			"PreviewType" = "Plane"
		}

		Stencil
		{
			Ref[_Stencil]
			Comp[_StencilComp]
			Pass[_StencilOp]
			ReadMask[_StencilReadMask]
			WriteMask[_StencilWriteMask]
		}

		Blend One OneMinusSrcAlpha
		Cull Off
		ZWrite Off
		ZTest LEqual
		Lighting Off
		ColorMask[_ColorMask]

		CGINCLUDE
		#include "UnityCG.cginc"

		sampler2D _MainTex;
		sampler2D _PortraitNoiseTex;
		float4 _Color;
		float4 _Black;
		float4 _ColorFilterR, _ColorFilterG, _ColorFilterB, _ThresholdParams;
		float _ColorIntensity;

		float _ColorFilterMode, _ColorFilterAmount;
		float4 _PortraitNoiseTint;
		float _PortraitNoiseTexOn, _ScanLineSpeed;
		float _GlitchOffset, _GlitchThickness, _GlitchFreq;

		struct PortraitVertex
		{
			float4 position : POSITION;
			float2 uv : TEXCOORD0;
			fixed4 color : COLOR;
		};

		struct PortraitVaryings
		{
			float4 position : SV_POSITION;
			float2 uv : TEXCOORD0;
			float2 screenYW : TEXCOORD1;
			float opacity : TEXCOORD2;
		};

		PortraitVaryings ProjectPortrait(PortraitVertex input, float clock, float direction)
		{
			PortraitVaryings output;
			float frame = floor(clock * 60);
			float pulse = frac(52.982 * frac(frame * 0.06711 + direction * 0.00584));
			output.position = UnityObjectToClipPos(input.position);
			output.position.x += direction * _GlitchOffset * step(_GlitchFreq, pulse);
			output.screenYW = ComputeScreenPos(output.position).yw;
			output.uv = input.uv;
			output.opacity = input.color.a * _Color.a;
			return output;
		}

		float2 ScanPattern(float height)
		{
			float scroll = height * 10 + _Time.y * _ScanLineSpeed;
			float wave = 0.5 + 0.5 * sin(UNITY_TWO_PI * 10 * scroll);
			float2 stripes = lerp(float2(0.58, 0.14), float2(1, 1), wave);
			float2 textureBands = tex2D(_PortraitNoiseTex, float2(0.5, scroll)).rg;
			return lerp(stripes, textureBands, saturate(_PortraitNoiseTexOn));
		}

		float3 SignalColor(float3 albedo, float2 bands)
		{
			float3 baseColor = lerp(_Black.rgb, 1.0, albedo) * _Color.rgb;
			float brightness = dot(baseColor, float3(0.2126, 0.7152, 0.0722));
			float3 shadow = _PortraitNoiseTint.rgb * (0.03 * bands.g);
			float3 highlight = shadow + _PortraitNoiseTint.rgb * (0.8 * bands.r);
			return lerp(shadow, highlight, brightness) + baseColor * (0.72 * bands.r);
		}

		float3 FilterPortrait(float3 rgb)
		{
			if (_ColorFilterMode > 0.5)
			{
				float gray = dot(rgb, float3(0.30, 0.59, 0.11));
				float luminance = dot(rgb, float3(0.299, 0.587, 0.114));
				float3 warm = luminance * float3(1.2, 1, 0.8) * 0.8;
				float3 tone = _ColorFilterMode < 1.5 ? gray.xxx : warm;
				rgb = lerp(rgb, tone, saturate(_ColorFilterAmount));
			}
			#ifdef _COLOR_FILTER_MODE
			float3 transformed = float3(dot(rgb, _ColorFilterR.xyz),
										dot(rgb, _ColorFilterG.xyz),
										dot(rgb, _ColorFilterB.xyz));
			rgb = lerp(rgb, transformed, _ColorIntensity);
			#endif
			return rgb;
		}

		float4 ShadeSlices(PortraitVaryings input, float parity)
		{
			float height = input.screenYW.x / input.screenYW.y;
			// Complementary rows keep the two passes from blending the same pixel twice.
			float row = step(0.5, frac((height * _GlitchThickness + _Time.y) * UNITY_INV_TWO_PI));
			clip(0.5 - abs(row - parity));
			float4 sprite = tex2D(_MainTex, input.uv);
			float3 signal = SignalColor(sprite.rgb, ScanPattern(height));
			float alpha = sprite.a * saturate(input.opacity);
			return float4(FilterPortrait(signal) * alpha, alpha);
		}
		ENDCG

		Pass
		{
			Name "Glitch"
			CGPROGRAM
			#pragma vertex vert
			#pragma fragment frag
			#pragma target 3.0
			#pragma multi_compile_local _ _COLOR_FILTER_MODE

			PortraitVaryings vert(PortraitVertex input)
			{
				return ProjectPortrait(input, _Time.y, 1);
			}

			float4 frag(PortraitVaryings input) : SV_Target
			{
				return ShadeSlices(input, 0);
			}
			ENDCG
		}

		Pass
		{
			Name "ForwardLit"
			CGPROGRAM
			#pragma vertex vert
			#pragma fragment frag
			#pragma target 3.0
			#pragma multi_compile_local _ _COLOR_FILTER_MODE

			PortraitVaryings vert(PortraitVertex input)
			{
				return ProjectPortrait(input, _Time.w, -1);
			}

			float4 frag(PortraitVaryings input) : SV_Target
			{
				return ShadeSlices(input, 1);
			}
			ENDCG
		}
	}
	FallBack Off
}
