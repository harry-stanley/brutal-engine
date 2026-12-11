// Conformance shader for the Frame graph and Bind groups categories (docs/design/graphics.md section 15): a sampled
// texture, a sampler and a uniform buffer, all read by one fragment entry point, so a frame that renders or copies into
// a texture and then samples it makes the GPU really read it (synchronization validation sees the access).
//
// fragSample pairs with pass.slang's vertMain: it takes vertMain's interpolated colour as its input and samples the
// texture at its x and y, so a draw's per-vertex colours are its texture coordinates. The sample is then scaled and
// offset by the uniform block: output = sample * tint.scale + tint.offset, so a test reads which block a binding's
// offset selected from the output colour.

struct VertexOutput
{
    float4 position : SV_Position;
    float4 color : COLOR0;
};

struct Tint
{
    float4 scale;
    float4 offset;
};

[[vk::binding(0, 0)]]
Texture2D source;

[[vk::binding(1, 0)]]
SamplerState sourceSampler;

[[vk::binding(2, 0)]]
ConstantBuffer<Tint> tint;

[shader("fragment")]
float4 fragSample(VertexOutput input) : SV_Target
{
    return (source.Sample(sourceSampler, input.color.xy) * tint.scale) + tint.offset;
}
