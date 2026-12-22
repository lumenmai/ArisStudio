Shader "Hidden/ArisStudio/DialogueGradient"
{
    Properties { [PerRendererData] _MainTex ("Gradient", 2D) = "white" {} }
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
                o.grab = ComputeGrabScreenPos(o.position);
                o.uv = v.texcoord.xy;
                // UIDrawCall.UpdateGeometry converts all four vertex channels.
                o.tint = float4(GammaToLinearSpaceExact(v.color.r), GammaToLinearSpaceExact(v.color.g),
                                GammaToLinearSpaceExact(v.color.b), GammaToLinearSpaceExact(v.color.a));
                return o;
            }

            float4 frag(Varyings i) : SV_Target
            {
                float4 bg = tex2Dproj(_GrabTexture, UNITY_PROJ_COORD(i.grab));
                float alpha = i.tint.a * tex2D(_MainTex, i.uv).a;
                float3 sceneLinear = float3(GammaToLinearSpaceExact(bg.r), GammaToLinearSpaceExact(bg.g),
                                       GammaToLinearSpaceExact(bg.b));
                float3 mixed = lerp(sceneLinear, i.tint.rgb, alpha);
                return float4(LinearToGammaSpaceExact(mixed.r), LinearToGammaSpaceExact(mixed.g),
                              LinearToGammaSpaceExact(mixed.b), bg.a);
            }
            ENDCG
        }
    }
}
