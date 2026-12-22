// The 2D renderer's sprite shader (docs/design/rendering2d.md, section 4): one instance per sprite, drawn as a quad made
// from the vertex index (no vertex buffer for the corners), coloured by the texture times the sprite's colour. The
// layouts are declared in C#: SpriteInstance, SpritePushData and SpriteGpuObjects.
//
// Colours are linear and premultiplied from the vertex shader on: the pipelines blend premultiplied alpha, and every
// target is sRGB, which encodes on write.

// 64 bytes. The matrices are System.Numerics Matrix3x2 values (row vectors: p * M), whose bytes Slang's default
// (column-major) layout reads transposed, so each is declared float2x3 and applied as mul(m, float3(p, 1))
// (docs/design/graphics-vulkan.md, section 9).
struct PushData
{
    // The view: world units to clip space.
    float2x3 worldToClip;

    // The draw: the instances' space to world units. The identity for sprites.
    float2x3 model;

    // Multiplies every colour: linear, premultiplied.
    float4 color;
};

[[vk::push_constant]]
ConstantBuffer<PushData> push;

[[vk::binding(0, 0)]]
Texture2D<float4> spriteTexture;

[[vk::binding(1, 0)]]
SamplerState spriteSampler;

// The instance's last field, MaterialData at location 5, isn't declared: this shader doesn't read it.
struct InstanceInput
{
    [[vk::location(0)]] float2 row0 : ROW0;
    [[vk::location(1)]] float2 row1 : ROW1;
    [[vk::location(2)]] float2 row2 : ROW2;

    // U0, V0, U1, V1.
    [[vk::location(3)]] float4 uv : TEXCOORD0;

    // The packed 0xRRGGBBAA colour read in memory order, little-endian: (A, B, G, R).
    [[vk::location(4)]] float4 color : COLOR0;
};

struct VertexOutput
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
    float4 color : COLOR0;
};

// The exact sRGB transfer function (IEC 61966-2-1), per channel.
float3 srgbToLinear(float3 c)
{
    float3 low = c / 12.92;
    float3 high = pow((c + 0.055) / 1.055, 2.4);
    return select(c <= 0.04045, low, high);
}

// SV_VulkanVertexID is Vulkan's VertexIndex as it is (SV_VertexID would need the DrawParameters capability).
[shader("vertex")]
VertexOutput vertexMain(uint vertexId : SV_VulkanVertexID, InstanceInput instance)
{
    // The corners of two triangles, (0, 0) (1, 0) (0, 1) and (0, 1) (1, 0) (1, 1): bit n of each mask is vertex n's x or
    // y.
    float2 corner = float2(float((0x32u >> vertexId) & 1u), float((0x2Cu >> vertexId) & 1u));
    float2 local = (corner.x * instance.row0) + (corner.y * instance.row1) + instance.row2;
    float2 world = mul(push.model, float3(local, 1.0));

    VertexOutput output;
    output.position = float4(mul(push.worldToClip, float3(world, 1.0)), 0.0, 1.0);
    output.uv = lerp(instance.uv.xy, instance.uv.zw, corner);
    float4 color = instance.color.wzyx;
    output.color = float4(srgbToLinear(color.rgb) * color.a, color.a) * push.color;
    return output;
}

[shader("fragment")]
float4 fragmentMain(VertexOutput input) : SV_Target
{
    return spriteTexture.Sample(spriteSampler, input.uv) * input.color;
}
