// The splash quad (docs/design/runtime.md section 5, "Drawing through the render interface"). The vertex stage makes
// two triangles covering the destination rectangle from the vertex index alone (no vertex buffer); the fragment stage
// samples the logo with the linear sampler and writes it opaque. The logo is composited onto black when it is loaded,
// so nothing blends.
//
// Push constants, 24 bytes, as SplashRenderer writes them: the destination rectangle in pixels (x, y, width, height),
// then the target's size in pixels. No matrix.

struct PushData
{
    float4 rect;
    float2 targetSize;
};

[[vk::push_constant]]
ConstantBuffer<PushData> push;

[[vk::binding(0, 0)]]
Texture2D logo;

[[vk::binding(1, 0)]]
SamplerState logoSampler;

struct VertexOutput
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
};

// SV_VulkanVertexID is Vulkan's VertexIndex as it is. SV_VertexID would subtract BaseVertex, which needs the
// DrawParameters capability and the shaderDrawParameters feature, and SplashRenderer draws from vertex 0.
[shader("vertex")]
VertexOutput vertexMain(uint vertexId : SV_VulkanVertexID)
{
    // The corners of two triangles, (0, 0) (1, 0) (0, 1) and (0, 1) (1, 0) (1, 1): bit n of each mask is vertex n's
    // u or v.
    float2 uv = float2(float((0x32u >> vertexId) & 1u), float((0x2Cu >> vertexId) & 1u));
    float2 pixel = push.rect.xy + (uv * push.rect.zw);

    // Pixel (0, 0) is the target's top-left corner; clip space is y-up (the backend flips every viewport).
    VertexOutput output;
    output.position = float4((pixel.x / push.targetSize.x * 2.0) - 1.0, 1.0 - (pixel.y / push.targetSize.y * 2.0), 0.0, 1.0);
    output.uv = uv;
    return output;
}

[shader("fragment")]
float4 fragmentMain(VertexOutput input) : SV_Target
{
    return float4(logo.Sample(logoSampler, input.uv).rgb, 1.0);
}
