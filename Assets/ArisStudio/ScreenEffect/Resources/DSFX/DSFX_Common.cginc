#ifndef DSFX_COMMON_INCLUDED
#define DSFX_COMMON_INCLUDED

#include "UnityCG.cginc"

float _FXZOrigin, _FXZScale;
float _SrcBlend, _DstBlend;

struct ParticleVertex
{
    float4 position : POSITION;
    float4 color : COLOR;
    float2 uv : TEXCOORD0;
    float4 custom1 : TEXCOORD1;
    float4 custom2 : TEXCOORD2;
};

struct ParticleData
{
    float4 position : SV_POSITION;
    float4 color : COLOR;
    float2 uv : TEXCOORD0;
    float4 custom1 : TEXCOORD1;
    float4 custom2 : TEXCOORD2;
};

float4 ParticlePosition(float4 position)
{
    float4 projected = UnityObjectToClipPos(position.xyz);
    // Compress world depth around the renderer's sorting plane.
    if (_FXZScale > 0.0)
    {
        float worldDepth = dot(unity_ObjectToWorld[2], float4(position.xyz, 1.0));
        float delta = (worldDepth - _FXZOrigin) * (_FXZScale - 1.0);
        projected += UNITY_MATRIX_VP._m02_m12_m22_m32 * delta;
    }
    return projected;
}

ParticleData ParticleVert(ParticleVertex input)
{
    ParticleData particle;
    particle.position = ParticlePosition(input.position);
    particle.color = input.color;
    particle.uv = input.uv;
    particle.custom1 = input.custom1;
    particle.custom2 = input.custom2;
    return particle;
}

float2 TransformUV(float2 uv, float4 transform)
{
    return uv * transform.xy + transform.zw;
}

float2 ScrollUV(float2 uv, float4 transform, float2 speed)
{
    return TransformUV(uv, transform) + speed * _Time.y;
}

// Each pair of channels can contribute independently to the same two axes.
float2 CustomPair(float4 data, float4 weights)
{
    return data.xy * weights.xy + data.zw * weights.zw;
}

float2 CustomUV(float2 uv, float4 first, float4 second,
                float4 scaleFirst, float4 scaleSecond, float4 shiftFirst, float4 shiftSecond)
{
    float2 scale = CustomPair(first, scaleFirst) + CustomPair(second, scaleSecond);
    float2 shift = CustomPair(first, shiftFirst) + CustomPair(second, shiftSecond);
    return uv * (1.0 + scale) + shift;
}

float2 FlowOffset(sampler2D field, float2 uv, float2 strength, float2 surfaceUV,
                  float useGradient, float4 gradientTransform)
{
    float2 gradient = TransformUV(surfaceUV, gradientTransform);
    float weight = useGradient != 0.0 ? gradient.x + gradient.y : 1.0;
    return tex2D(field, uv).rg * strength * weight;
}

// Decode color channels only. Packed control maps and opacity stay in sample space.
float3 LinearRGB(float3 color)
{
#ifdef UNITY_COLORSPACE_GAMMA
    return GammaToLinearSpace(max(color, 0.0));
#else
    return color;
#endif
}

float4 LinearSample(float4 value)
{
    return float4(LinearRGB(value.rgb), value.a);
}

float3 TargetRGB(float3 color)
{
#ifdef UNITY_COLORSPACE_GAMMA
    return LinearToGammaSpace(max(color, 0.0));
#else
    return color;
#endif
}

float Coverage(float4 value, float useAlpha)
{
    return useAlpha != 0.0 ? value.a : value.r;
}

float3 SurfaceRGB(float4 value, float maskOnly)
{
    return maskOnly != 0.0 ? float3(1.0, 1.0, 1.0) : value.rgb;
}

float4 Premultiplied(float3 color, float opacity)
{
    float alpha = saturate(opacity);
    return float4(TargetRGB(color) * alpha, alpha);
}

// Light and coverage can fade independently. In gamma space, retain an emissive
// contribution at low coverage and recover the surface colour at high coverage.
float4 ParticleEnergy(float3 energy, float opacity)
{
    float alpha = saturate(opacity);
#ifdef UNITY_COLORSPACE_GAMMA
    float3 glow = max(energy, 0.42 * TargetRGB(energy));
    float3 surface = TargetRGB(energy / max(alpha, 0.0001)) * alpha;
    energy = lerp(glow, surface, alpha);
#endif
    return float4(energy, alpha);
}

float4 BlendOutput(float3 energy, float opacity, float premultiply)
{
    float alpha = saturate(opacity);
    if (premultiply > 0.5) energy *= alpha;

    // Additive passes keep linear energy. DstColor/Zero and SrcAlpha/OneMinusSrcAlpha
    // take straight RGB, with the framebuffer supplying the blend factor.
    if (_DstBlend == 1.0)
        return float4(energy, alpha);
    if ((_SrcBlend == 2.0 && _DstBlend == 0.0) || (_SrcBlend == 5.0 && _DstBlend == 10.0))
        return float4(TargetRGB(energy), alpha);
    return ParticleEnergy(energy, alpha);
}

float Dissolve(float value, float threshold, float sharpness)
{
    return saturate((value - threshold) * sharpness);
}

#endif
