Shader "SpeedLine"
{
    Properties
    {
        _MainTex ("Screen", 2D) = "black" {}
        _Colour ("Colour", Color) = (1, 1, 1, 1)
        _SpeedLinesTiling ("Speed Lines Tiling", Float) = 200
        _SpeedLinesRadialScale ("Speed Lines Radial Scale", Range(0, 10)) = 0.1
        _SpeedLinesPower ("Speed Lines Power", Float) = 1
        _SpeedLinesRemap ("Speed Lines Remap", Range(0, 1)) = 0.8
        _SpeedLinesAnimation ("Speed Lines Animation", Float) = 3
        _MaskScale ("Mask Scale", Range(0, 2)) = 1
        _MaskHardness ("Mask Hardness", Range(0, 1)) = 0
        _MaskPower ("Mask Power", Float) = 5
        [HideInInspector] _texcoord ("", 2D) = "white" {}
    }

    SubShader
    {
        LOD 0
        ZTest Always
        ZWrite Off
        Cull Off

        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_img
            #pragma fragment DrawRays
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST, _MainTex_TexelSize;
            float4 _Colour;
            float _SpeedLinesTiling, _SpeedLinesRadialScale, _SpeedLinesAnimation;
            float _SpeedLinesPower, _SpeedLinesRemap;
            float _MaskScale, _MaskHardness, _MaskPower;

            // Give each spoke its own animation phase so the ring never pulses in unison.
            float SpokeValue(float spoke, float travel)
            {
                float seed = frac((spoke + 3.0) * (spoke + 17.0) * 0.01347);
                float phase = travel + seed;
                float2 row = floor(phase) + float2(0.0, 1.0);
                float2 key = frac(row * 0.1731 + seed);
                float2 value = frac((key + 7.3) * (key + seed) * 31.7);
                return lerp(value.x, value.y, smoothstep(0.0, 1.0, frac(phase)));
            }

            float RayNoise(float turns, float travel, float tiling)
            {
                // Wrap the angular lattice at one turn. The two axes set density and animation rate.
                float count = max(1.0, floor(abs(tiling) * 3.25 + 0.5));
                float spoke = frac(turns * sign(tiling)) * count;
                float left = floor(spoke);
                float right = left < count - 1.0 ? left + 1.0 : 0.0;
                float a = SpokeValue(left, travel * 2.7);
                float b = SpokeValue(right, travel * 2.7);
                float t = smoothstep(0.0, 1.0, frac(spoke));
                // Shape the value distribution to keep high-contrast lines sparse after remapping.
                float x = 2.0 * lerp(a, b, t) - 1.0;
                return 0.5 + x * (0.66 + x * x * (0.24 * x * x - 0.41));
            }

            float RayStrength(float2 offset, float seconds)
            {
                float radius = length(offset);
                float turns = atan2(offset.x, radius > 0.0 ? offset.y : 1.0) / (2.0 * UNITY_PI);
                float travel = radius * _SpeedLinesRadialScale - seconds * _SpeedLinesAnimation;
                float field = RayNoise(turns, travel, _SpeedLinesTiling);
                float intensity = pow(field, _SpeedLinesPower);
                float rays = saturate((intensity - _SpeedLinesRemap) / max(1.0 - _SpeedLinesRemap, 1e-6));

                float feather = _MaskScale * (1.0 - _MaskHardness) + 0.001;
                float edge = 1.0 - saturate((_MaskScale - radius) / feather);
                float mask = _MaskPower == 0.0 ? 1.0 : pow(edge, _MaskPower);
                return rays * mask;
            }

            float4 DrawRays(v2f_img screen) : SV_Target
            {
                float2 uv = screen.uv;
                #if UNITY_UV_STARTS_AT_TOP
                    if (_MainTex_TexelSize.y < 0.0)
                        uv.y = 1.0 - uv.y;
                #endif

                float4 source = tex2D(_MainTex, TRANSFORM_TEX(uv, _MainTex));
                float strength = RayStrength(uv * 2.0 - 1.0, _Time.y);
                float4 stroke = float4(_Colour.rgb * strength, 0.0);
                return lerp(source, stroke, strength * _Colour.a);
            }
            ENDCG
        }
    }
}
