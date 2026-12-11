// SpriteStress's sprite shader (README, "Rendering"): one instance per sprite, drawn as a quad of SpriteSize view units
// made from the vertex index (no vertex buffer for the corners), placed by the sprite's world matrix, coloured by its
// tint times the sprite texture. Its layout is declared in C# (SpriteRenderer, SpriteInstance).
//
// Per instance, 32 bytes (SpriteInstance): the world matrix's three rows as three float2 (a System.Numerics Matrix3x2 in
// its row-vector convention: world = x * row0 + y * row1 + row2), then the tint as Unorm8x4, then 4 bytes of padding.
//
// Push constants, 32 bytes, as SpriteRenderer writes them: the view-to-clip projection, a Matrix3x2 that Slang's default
// (column-major) layout shows transposed, so it is declared float2x3 and applied as mul(m, float3(p, 1))
// (docs/design/graphics-vulkan.md section 9); then the sRGB flag and 4 reserved bytes.

struct PushData
{
    float2x3 viewToClip;

    // 1: decode the tint's RGB from sRGB to linear (sRGB targets encode on write); 0: pass it through.
    uint decodeSrgb;
    uint reserved;
};

[[vk::push_constant]]
ConstantBuffer<PushData> push;

[[vk::binding(0, 0)]]
Texture2D<float4> spriteTexture;

[[vk::binding(1, 0)]]
SamplerState spriteSampler;

// A sprite's side in view units at unit scale: SpriteRenderer.SpriteSize.
static const float SpriteSize = 8.0;

struct InstanceInput
{
    [[vk::location(0)]] float2 row0 : ROW0;
    [[vk::location(1)]] float2 row1 : ROW1;
    [[vk::location(2)]] float2 row2 : ROW2;

    // The packed 0xRRGGBBAA tint read in memory order, little-endian: (A, B, G, R).
    [[vk::location(3)]] float4 tint : COLOR0;
};

struct VertexOutput
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
    float4 tint : COLOR0;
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
    // The corners of two triangles, (0, 0) (1, 0) (0, 1) and (0, 1) (1, 0) (1, 1): bit n of each mask is vertex n's u or
    // v. The quad is centred on the sprite's origin.
    float2 uv = float2(float((0x32u >> vertexId) & 1u), float((0x2Cu >> vertexId) & 1u));
    float2 local = (uv - 0.5) * SpriteSize;
    float2 world = (local.x * instance.row0) + (local.y * instance.row1) + instance.row2;

    VertexOutput output;
    output.position = float4(mul(push.viewToClip, float3(world, 1.0)), 0.0, 1.0);
    output.uv = uv;
    float4 tint = instance.tint.wzyx;
    output.tint = push.decodeSrgb == 1 ? float4(srgbToLinear(tint.rgb), tint.a) : tint;
    return output;
}

[shader("fragment")]
float4 fragmentMain(VertexOutput input) : SV_Target
{
    return input.tint * spriteTexture.Sample(spriteSampler, input.uv);
}
