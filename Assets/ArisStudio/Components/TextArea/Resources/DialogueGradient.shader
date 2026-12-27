Shader "Hidden/ArisStudio/DialogueGradient"
{
    Properties { [PerRendererData] _MainTex ("Gradient", 2D) = "white" {}
        [HideInInspector] _Glyph ("Title glyph", Float) = 0
        [HideInInspector] _AuthorOpacity ("Dialogue background opacity", Float) = 1
        [HideInInspector] _VertexAlpha ("Override vertex alpha", Float) = -1
        [HideInInspector] _FramePixelsPerUnit ("Frame scale", Float) = 1
        [Toggle] _Additive ("Add in linear light", Float) = 0
        [Toggle] _TextureRGB ("Use texture RGB", Float) = 0
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Cull Off ZWrite Off ZTest [unity_GUIZTestMode]
        GrabPass {}
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float _TextureRGB, _Glyph, _Additive, _FramePixelsPerUnit, _VertexAlpha, _AuthorOpacity;
            float4 _MainTex_TexelSize;
            sampler2D _MainTex, _GrabTexture;
            struct Varyings
            {
                float4 position : SV_POSITION;
                float4 grab : TEXCOORD0;
                float2 uv : TEXCOORD1;
                float4 tint : COLOR;
            };

            Varyings vert(appdata_full v)
            {
                Varyings o;
                o.position = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord.xy;
                if (_Additive > 0.5)
                {
                    // Keep the nine-slice sampling grid, but snap its outside
                    // edges so MSAA does not dim the first row of the frame.
                    float2 px = (o.position.xy / o.position.w + 1) * .5 * _ScreenParams.xy;
                    float2 shift = (round(px) - px) * step(.4999, abs(o.uv - .5));
                    o.position.xy += shift * 2 * o.position.w / _ScreenParams.xy;
                    // Render-to-texture flips clip Y independently of sprite UVs.
                    shift.y *= _ProjectionParams.x;
                    o.uv += shift * _MainTex_TexelSize.xy / _FramePixelsPerUnit;
                }
                o.grab = ComputeGrabScreenPos(o.position);
                // UIDrawCall.UpdateGeometry converts all four vertex channels.
                o.tint = float4(GammaToLinearSpaceExact(v.color.r), GammaToLinearSpaceExact(v.color.g),
                                GammaToLinearSpaceExact(v.color.b), GammaToLinearSpaceExact(_VertexAlpha >= 0 ? _VertexAlpha : v.color.a));
                return o;
            }

            float4 frag(Varyings i) : SV_Target
            {
                float4 bg = tex2Dproj(_GrabTexture, UNITY_PROJ_COORD(i.grab));
                float4 tex = tex2D(_MainTex, i.uv);
                float alpha = i.tint.a * tex.a * _AuthorOpacity;
                if (_Glyph > 0.5 && alpha == 0) discard;
                float3 tint = i.tint.rgb;
                if (_TextureRGB > 0.5)
                    tint *= float3(GammaToLinearSpaceExact(tex.r), GammaToLinearSpaceExact(tex.g),
                                   GammaToLinearSpaceExact(tex.b));
                float3 sceneLinear = float3(GammaToLinearSpaceExact(bg.r), GammaToLinearSpaceExact(bg.g),
                                       GammaToLinearSpaceExact(bg.b));
                float3 mixed = _Additive > 0.5 ? sceneLinear + tint * alpha : lerp(sceneLinear, tint, alpha);
                return float4(LinearToGammaSpaceExact(mixed.r), LinearToGammaSpaceExact(mixed.g),
                              LinearToGammaSpaceExact(mixed.b), bg.a);
            }
            ENDCG
        }
    }
}
