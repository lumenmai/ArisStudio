Shader "Hidden/ArisStudio/Sc11000Composite"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite", 2D) = "white" {}
        _PostExposure ("Post Exposure (EV)", Float) = 0
        _GlowAlpha ("Glow Alpha", Float) = 0
    }
    SubShader
    {
        Tags { "Queue"="Transparent+1" "RenderType"="Transparent" "DisableBatching"="True" }
        Cull Off
        ZWrite Off
        GrabPass {}
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _GrabTexture;
            float _PostExposure;
            float _GlowAlpha;

            struct Varyings
            {
                float4 position : SV_POSITION;
                float4 grab : TEXCOORD0;
            };

            Varyings vert(float4 vertex : POSITION)
            {
                Varyings o;
                o.position = UnityObjectToClipPos(vertex);
                o.grab = ComputeGrabScreenPos(o.position);
                return o;
            }

            float4 frag(Varyings i) : SV_Target
            {
                float4 scene = tex2Dproj(_GrabTexture, UNITY_PROJ_COORD(i.grab));
                float3 rgb = scene.rgb;
                #ifdef UNITY_COLORSPACE_GAMMA
                rgb = GammaToLinearSpace(rgb);
                #endif
                // Blend the white flash in linear light before applying exposure in stops.
                rgb = lerp(rgb, 1.0, _GlowAlpha) * exp2(_PostExposure);
                #ifdef UNITY_COLORSPACE_GAMMA
                rgb = LinearToGammaSpace(rgb);
                #endif
                return float4(rgb, scene.a);
            }
            ENDCG
        }
    }
}
