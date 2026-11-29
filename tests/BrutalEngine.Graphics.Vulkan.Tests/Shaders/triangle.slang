// Test shaders for BrutalEngine.Graphics.Vulkan.Tests: a vertex entry point that passes a 2D position and a colour
// through, and a fragment entry point that writes the colour.

struct VertexOutput
{
    float4 position : SV_Position;
    float4 color : COLOR0;
};

[shader("vertex")]
VertexOutput vertMain(float2 position : POSITION, float4 color : COLOR0)
{
    VertexOutput output;
    output.position = float4(position, 0.0, 1.0);
    output.color = color;
    return output;
}

[shader("fragment")]
float4 fragMain(VertexOutput input) : SV_Target
{
    return input.color;
}
