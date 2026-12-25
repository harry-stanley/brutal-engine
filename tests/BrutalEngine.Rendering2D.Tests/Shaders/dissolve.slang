// The fragment shader of a custom 2D material: the example in docs/design/rendering2d-materials.md, section 3, as it stands
// there. It makes the parts of a sprite transparent where a noise texture is below the material's first parameter.

struct MaterialVaryings2D
{
    [[vk::location(0)]] float2 uv;
    [[vk::location(1)]] float4 color;                    // linear, premultiplied
    [[vk::location(2)]] float2 local;
    [[vk::location(3)]] nointerpolation uint materialData;
};

struct MaterialParameters2D { float4 values[16]; };       // slot i is parameter i

[[vk::binding(0, 0)]] Texture2D spriteTexture;            // the sprite's texture, from the renderer
[[vk::binding(0, 1)]] ConstantBuffer<MaterialParameters2D> parameters;
[[vk::binding(1, 1)]] Texture2D noise;                    // material textures at bindings 1-4, by name
[[vk::binding(5, 1)]] SamplerState materialSampler;

float4 dissolve(MaterialVaryings2D input) : SV_Target     // the entry point the material names
{
    float n = noise.Sample(materialSampler, input.local).r;
    float4 texel = spriteTexture.Sample(materialSampler, input.uv);
    return n < parameters.values[0].x ? float4(0, 0, 0, 0) : texel * input.color;
}
