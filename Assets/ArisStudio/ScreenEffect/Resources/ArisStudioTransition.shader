Shader "Hidden/ArisStudio/Transition"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Color ("Color", Color) = (0, 0, 0, 1)
        _Progress ("Progress", Range(0, 1)) = 0
        _Mode ("Mode", Float) = 0
        _Aspect ("Aspect", Float) = 1.77778

        _Phase ("Phase (0 = in, 1 = out)", Float) = 0
        _Opacity ("Opacity (Circle TweenColor)", Range(0, 1)) = 1
        _Offset ("HorSwipe_M band centre distance (screen heights)", Float) = 0
        _RefHeight ("Official units per screen height", Float) = 1665

        _CircleTex ("FX_TEX_Transition_Ball_Alp", 2D) = "white" {}
        _SwipeTex ("FX_TEX_Transition_G", 2D) = "white" {}
        _NoiseTex ("FX_TEX_Transition_Noise", 2D) = "white" {}
        _TimePassTex ("FX_TEX_Gra_L_02h", 2D) = "white" {}
        _HasCircleTex ("Has Circle Tex", Float) = 0
        _HasSwipeTex ("Has Swipe Tex", Float) = 0
        _HasNoiseTex ("Has Noise Tex", Float) = 0
        _HasTimePassTex ("Has TimePass Tex", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "Queue"="Transparent"
            "RenderType"="Transparent"
            "IgnoreProjector"="True"
        }

        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off
        ZWrite Off
        ZTest Always

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"

            sampler2D _CircleTex, _SwipeTex, _NoiseTex, _TimePassTex;
            float _HasCircleTex, _HasSwipeTex, _HasNoiseTex, _HasTimePassTex;
            fixed4 _Color;
            float _Mode, _Progress, _Phase, _Opacity, _Offset, _Aspect, _RefHeight;

            struct ScreenVertex
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            ScreenVertex vert(appdata_img input)
            {
                ScreenVertex output;
                output.position = UnityObjectToClipPos(input.vertex);
                output.uv = input.texcoord.xy;
                return output;
            }

            float Disc(float2 position, float progress)
            {
                float2 local = position / (5000 * progress);
                float mask = 1 - smoothstep(0.371, 0.5, length(local));
                if (_HasCircleTex > 0.5)
                    mask = tex2Dlod(_CircleTex, float4(saturate(local + 0.5), 0, 0)).a;
                return mask * saturate(_Opacity);
            }

            float Strip(float coordinate)
            {
                float t = saturate(coordinate);
                float edgeDistance = min(t, 1 - t);
                float mask = lerp(0.035, 1.0, smoothstep(0, 0.215, edgeDistance));
                if (_HasSwipeTex > 0.5)
                    mask = tex2Dlod(_SwipeTex, float4(t, t, 0, 0)).a;
                return mask;
            }

            float Panel(float distanceFromCentre)
            {
                float local = distanceFromCentre / 2500.0;
                return step(abs(local), 0.5) * Strip(0.5 - local);
            }

            float Curtains(float x, float separation)
            {
                float left = Panel(x + separation);
                float right = Panel(x - separation);
                return left + (1 - left) * right;
            }

            float VerticalSweep(float y, float progress)
            {
                // Both directions meet at the same point on the colour ramp.
                bool descending = _Mode < 3.5;
                bool entering = _Phase < 0.5;
                float start = descending == entering ? 0.0 : 1.0;
                float ramp = lerp(start, 0.6, progress);
                float control = GammaToLinearSpaceExact(lerp(0.43529, 0.83922, ramp));
                return Strip(3 * control - 0.75 + y / 4440.0);
            }

            float CellValue(float2 cell)
            {
                float3 seed = frac(cell.xyx * float3(0.1031, 0.1030, 0.0973));
                seed += dot(seed, seed.yzx + 33.33);
                return frac((seed.x + seed.y) * seed.z);
            }

            float SmoothNoise(float2 position)
            {
                float2 cell = floor(position);
                float2 blend = smoothstep(0, 1, frac(position));
                float2 right = float2(1, 0);
                float2 top = float2(0, 1);
                float lower = lerp(CellValue(cell), CellValue(cell + right), blend.x);
                float upper = lerp(CellValue(cell + top), CellValue(cell + 1), blend.x);
                return lerp(lower, upper, blend.y);
            }

            float Dissolve(float2 uv, float progress)
            {
                float field;
                if (_HasNoiseTex > 0.5)
                    field = tex2Dlod(_NoiseTex, float4(uv, 0, 0)).a;
                else
                {
                    float noise = 0.6 * SmoothNoise(uv * 9) + 0.3 * SmoothNoise(uv * 23)
                                + 0.1 * SmoothNoise(uv * 57);
                    field = lerp(0.275, 0.545, noise);
                }
                float threshold = GammaToLinearSpaceExact(lerp(0.78431, 0.50196, progress));
                return step(threshold, field);
            }

            float ClockSweep(float2 position, float progress)
            {
                // Measure clockwise turns from twelve o'clock.
                float turns = frac(atan2(position.x, position.y + 1e-6) * UNITY_INV_TWO_PI);
                float edge = saturate(progress - 0.8 * turns);
                float mask = smoothstep(0, 0.17, edge);
                if (_HasTimePassTex > 0.5)
                    mask = tex2Dlod(_TimePassTex, float4(0.5, edge, 0, 0)).r;
                return mask;
            }

            float Coverage(float2 uv)
            {
                float2 scale = float2(max(_Aspect, 0.0001), 1);
                float height = max(_RefHeight, 1);
                float2 centred = (uv - 0.5) * scale;
                float2 position = centred * height;
                float progress = saturate(_Progress);
                float mask = 0;
                // Modes 100 and 101 use the panel centres even when progress is fixed.
                if (_Mode > 99.5 && _Mode < 101.5)
                    mask = Curtains(position.x, _Offset * height);
                else if (progress <= 0.0001)
                    mask = 0;
                else if (_Mode < 0.5)
                    mask = Disc(position, progress);
                else if (progress >= 0.9999)
                    mask = 1;
                else if (_Mode < 2.5)
                {
                    float axis = _Mode < 1.5 ? -position.x : position.x;
                    float travel = _Phase < 0.5 ? progress - 1 : 1 - progress;
                    mask = Strip(0.5 + axis / 5000.0 + travel);
                }
                else if (_Mode < 4.5)
                    mask = VerticalSweep(position.y, progress);
                else if (_Mode < 5.5)
                    mask = Dissolve(uv * scale, progress);
                else
                    mask = ClockSweep(centred, progress);
                return mask;
            }

            fixed4 frag(ScreenVertex input) : SV_Target
            {
                return fixed4(_Color.rgb, _Color.a * saturate(Coverage(input.uv)));
            }
            ENDCG
        }
    }
}
