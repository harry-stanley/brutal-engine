// Test shaders for BrutalEngine.Graphics.Vulkan.Tests: a compute entry point that writes a storage buffer and reads one
// resource of every other binding type, in two sets, plus push constants. A compute pipeline created from it on a
// pipeline layout checks, under validation, the layout's binding types, array counts, sets and push-constant range
// against what the shader declares.

struct PushData
{
    uint count;
    float scale;
};

struct Parameters
{
    float4 bias;
};

[[vk::push_constant]]
ConstantBuffer<PushData> push;

[[vk::binding(0, 0)]]
RWStructuredBuffer<float4> output;

[[vk::binding(1, 0)]]
StructuredBuffer<float4> input;

[[vk::binding(2, 0)]]
Texture2D<float4> textures[2];

[[vk::binding(3, 0)]]
SamplerState linearSampler;

[[vk::binding(4, 0)]]
[format("rgba8")]
RWTexture2D<float4> image;

[[vk::binding(0, 1)]]
ConstantBuffer<Parameters> parameters;

[shader("compute")]
[numthreads(64, 1, 1)]
void csMain(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= push.count)
    {
        return;
    }

    float2 uv = float2(float(id.x) / 64.0, 0.5);
    float4 sampled = textures[0].SampleLevel(linearSampler, uv, 0.0) + textures[1].SampleLevel(linearSampler, uv, 0.0);
    uint2 texel = uint2(id.x, 0);
    float4 value = input[id.x] * push.scale + parameters.bias + sampled + image[texel];
    image[texel] = value;
    output[id.x] = value;
}
