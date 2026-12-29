Shader "Hidden/ArisStudio/ScreenFilter"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Gray ("Grayscale", Range(0, 1)) = 0
        _Sepia ("Sepia", Range(0, 1)) = 0
        _Blur ("Blur", Range(0, 1)) = 0
        _Vignette ("Vignette", Range(0, 1)) = 0
        _Invert ("Invert", Range(0, 1)) = 0
        _FlashColor ("Flash Color", Color) = (1, 1, 1, 0)
        _TintColor ("Tint Color", Color) = (1, 0, 0, 0)
        _Wave ("Wave Distortion", Range(0, 1)) = 0
        _TvNoise ("TV Noise", Range(0, 1)) = 0
        _BlurOffset ("Blur Offset", Range(0, 1)) = 1
        [HideInInspector] _BlurTex ("Dual Kawase Result", 2D) = "black" {}
        [HideInInspector] _BlurMix ("Blur Mix", Range(0, 1)) = 0
    }

    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always

        CGINCLUDE
        #include "UnityCG.cginc"

        sampler2D _MainTex;
        float4 _MainTex_TexelSize;

        float _LayerPass;
        float _Gray;
        float _Sepia;
        float _Blur;
        float _Vignette;
        float _Invert;
        float4 _FlashColor;
        float4 _TintColor;
        float _Wave;
        float _TvNoise;
        float _BlurOffset;
        sampler2D _BlurTex;
        float _BlurMix;

        float3 GradeColor(float3 rgb)
        {
            float gray = dot(rgb, float3(0.30, 0.59, 0.11));
            rgb = lerp(rgb, gray.xxx, saturate(_Gray));
            float luminance = dot(rgb, float3(0.299, 0.587, 0.114));
            float3 warm = luminance * float3(1.2, 1.0, 0.8) * 0.8;
            rgb = lerp(rgb, saturate(warm), saturate(_Sepia));
            return lerp(rgb, rgb * _TintColor.rgb, saturate(_TintColor.a));
        }

        float RandomValue(float2 cell)
        {
            float3 seed = frac(cell.xyx * float3(0.1031, 0.1030, 0.0973));
            seed += dot(seed, seed.yzx + 33.33);
            return frac((seed.x + seed.y) * seed.z);
        }

        float2 Distort(float2 uv, float frame, float noise)
        {
            if (_Wave > 0)
            {
                float2 swell = sin(uv.yx * float2(18, 14) + _Time.y * float2(2.2, 1.7));
                float2 ripple = sin(uv.yx * float2(41, 33) + _Time.y * float2(-3.7, 2.9));
                uv += lerp(swell, ripple, 0.4) * float2(0.018, 0.0108) * saturate(_Wave);
                uv = clamp(uv, 0.001, 0.999);
            }
            if (noise > 0)
            {
                float2 band = float2(floor(14 * uv.y), frame);
                float tear = step(0.93 - noise * 0.13, RandomValue(band));
                float shift = (RandomValue(band + 17) - 0.5) * tear * 0.06;
                float jitter = RandomValue(float2(floor(90 * uv.y), frame)) - 0.5;
                float drift = 0.0015 * sin(_Time.y * 1.3 + uv.y * 6);
                uv.x = clamp(uv.x + noise * (shift + jitter * 0.004 + drift), 0.001, 0.999);
            }
            return uv;
        }

        float4 SceneColor(float2 uv)
        {
            float4 source = tex2D(_MainTex, uv);
            if (_BlurMix > 0)
                source = lerp(source, tex2D(_BlurTex, uv), saturate(_BlurMix));
            return source;
        }

        float3 Scanlines(float3 rgb, float2 uv, float frame, float strength)
        {
            float2 pixel = uv * _MainTex_TexelSize.zw;
            float grain = RandomValue(floor(pixel * 0.5) + frame * float2(3, 7));
            float scan = sin(pixel.y * UNITY_HALF_PI + _Time.y * 8);
            rgb *= 1 - strength * 0.11 * (1 - scan);
            float gray = dot(rgb, float3(0.30, 0.59, 0.11));
            rgb = lerp(rgb, gray.xxx, 0.35 * strength);
            rgb = lerp(rgb, grain.xxx, strength * (0.1 + 0.5 * strength));
            return saturate(rgb + (grain - 0.5) * 0.12 * strength);
        }

        float2 BlurStep()
        {
            return _MainTex_TexelSize.xy * (1 + _BlurOffset);
        }

        float4 SamplePair(float2 uv, float2 delta)
        {
            return tex2D(_MainTex, uv + delta) + tex2D(_MainTex, uv - delta);
        }

        float4 DiagonalSum(float2 uv, float2 span)
        {
            return SamplePair(uv, span * 0.5) + SamplePair(uv, span * float2(0.5, -0.5));
        }
        ENDCG

        Pass
        {
            Name "Composite"
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.0

            float4 frag(v2f_img input) : SV_Target
            {
                float noise = saturate(_TvNoise);
                float frame = fmod(floor(_Time.y * 24), 1024);
                float2 uv = Distort(input.uv, frame, noise);
                float4 scene = SceneColor(uv);
                if (noise > 0)
                {
                    float2 fringe = float2(0.004 * noise, 0);
                    scene.r = SceneColor(clamp(uv + fringe, 0.001, 0.999)).r;
                    scene.b = SceneColor(clamp(uv - fringe, 0.001, 0.999)).b;
                }
                // Isolated layers use premultiplied alpha. Perform colour operations
                // on straight RGB so flash, tint and invert leave empty pixels empty.
                float3 rgb = GradeColor(_LayerPass > 0 ? scene.rgb / max(scene.a, 0.00001) : scene.rgb);
                if (noise > 0) rgb = Scanlines(rgb, input.uv, frame, noise);
                rgb = lerp(rgb, 1 - rgb, saturate(_Invert));

                float radius = length(input.uv - 0.5) * sqrt(2.0);
                rgb *= 1 - 0.85 * saturate(_Vignette) * smoothstep(0.35, 1.05, radius);
                rgb = lerp(rgb, _FlashColor.rgb, saturate(_FlashColor.a));
                return float4(_LayerPass > 0 ? rgb * scene.a : rgb, scene.a);
            }
            ENDCG
        }

        Pass
        {
            Name "DownSample"
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.0

            float4 frag(v2f_img input) : SV_Target
            {
                float4 centre = tex2D(_MainTex, input.uv);
                return (4 * centre + DiagonalSum(input.uv, BlurStep())) / 8.0;
            }
            ENDCG
        }

        Pass
        {
            Name "UpSample"
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.0

            float4 frag(v2f_img input) : SV_Target
            {
                float2 span = BlurStep();
                float4 axes = SamplePair(input.uv, float2(span.x, 0))
                            + SamplePair(input.uv, float2(0, span.y));
                return (axes + 2 * DiagonalSum(input.uv, span)) / 12.0;
            }
            ENDCG
        }

        Pass
        {
            Name "TitleDecode"
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            float4 frag(v2f_img i) : SV_Target
            {
                float3 c = tex2D(_MainTex, i.uv).rgb;
                return float4(GammaToLinearSpaceExact(c.r), GammaToLinearSpaceExact(c.g), GammaToLinearSpaceExact(c.b), 1);
            }
            ENDCG
        }

        Pass
        {
            Name "TitleReduce"
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            float4 _TitleAxis;
            float4 frag(v2f_img i) : SV_Target
            {
                // BlurCS: [1 8 28 56 70 56 28 8 1]/256 followed by a pair
                // average. Pair the resulting ten taps using linear sampling.
                // The first pass uses actual source dimensions, even if the
                // rounded output extends past the source's last pixel.
                i.uv *= _TitleAxis.zw;
                float2 stepUV = _TitleAxis.xy * _MainTex_TexelSize.xy;
                return (252 * tex2D(_MainTex, i.uv) + 120 * SamplePair(i.uv, 1.8 * stepUV)
                    + 10 * SamplePair(i.uv, 3.6 * stepUV)) / 512;
            }
            ENDCG
        }

        Pass
        {
            Name "TitleDisplay"
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            float4 frag(v2f_img i) : SV_Target
            {
                float3 c = tex2D(_MainTex, i.uv).rgb;
                return float4(LinearToGammaSpaceExact(c.r), LinearToGammaSpaceExact(c.g), LinearToGammaSpaceExact(c.b), 1);
            }
            ENDCG
        }

        Pass
        {
            Name "StageImage"
            Blend One OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            float4 _LayerRect;
            float4 _LayerColor;
            float4 _LayerUV;
            float4 frag(v2f_img i) : SV_Target
            {
                float2 uv = (i.uv - _LayerRect.xy) / _LayerRect.zw;
                clip(min(uv, 1 - uv));
                float4 c = tex2D(_MainTex, _LayerUV.xy + uv * _LayerUV.zw) * _LayerColor;
                return float4(c.rgb * c.a, c.a);
            }
            ENDCG
        }
        Pass
        {
            Name "StageOver"
            Blend One OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            float4 frag(v2f_img i) : SV_Target { return tex2D(_MainTex, i.uv); }
            ENDCG
        }
    }
}
