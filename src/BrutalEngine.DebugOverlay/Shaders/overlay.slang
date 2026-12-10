// The debug overlay's shader (docs/design/debug-overlay.md section 4, "Pipelines and the shader"): ImGui's vertices
// in, the vertex colour times the texture out. Its layout is declared in C# (OverlayGpuObjects, PipelineTable); the
// colour arrives as Unorm8x4, ImGui's packed col read as R, G, B, A in byte order. It takes no matrix.

struct PushData
{
    // clip = position * scale + translate; the render interface's clip space is y-up.
    float2 scale;
    float2 translate;

    // 1: decode the vertex colour's RGB from sRGB to linear (sRGB targets); 0: pass it through.
    uint decodeSrgb;
    uint reserved;
};

[[vk::push_constant]]
ConstantBuffer<PushData> push;

[[vk::binding(0, 0)]]
Texture2D<float4> overlayTexture;

[[vk::binding(1, 0)]]
SamplerState overlaySampler;

struct VertexInput
{
    [[vk::location(0)]] float2 position : POSITION;
    [[vk::location(1)]] float2 uv : TEXCOORD0;
    [[vk::location(2)]] float4 colour : COLOR0;
};

struct VertexOutput
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
    float4 colour : COLOR0;
};

// The exact sRGB transfer function (IEC 61966-2-1), per channel.
float3 srgbToLinear(float3 c)
{
    float3 low = c / 12.92;
    float3 high = pow((c + 0.055) / 1.055, 2.4);
    return select(c <= 0.04045, low, high);
}

[shader("vertex")]
VertexOutput vertexMain(VertexInput input)
{
    VertexOutput output;
    output.position = float4((input.position * push.scale) + push.translate, 0.0, 1.0);
    output.uv = input.uv;
    output.colour = push.decodeSrgb == 1 ? float4(srgbToLinear(input.colour.rgb), input.colour.a) : input.colour;
    return output;
}

[shader("fragment")]
float4 fragmentMain(VertexOutput input) : SV_Target
{
    return input.colour * overlayTexture.Sample(overlaySampler, input.uv);
}
