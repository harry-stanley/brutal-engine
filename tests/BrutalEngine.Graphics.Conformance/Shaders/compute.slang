// Conformance shader for the Passes and pipelines category (docs/design/graphics.md section 15): what a dispatch and
// its push constants reached. The push block is a System.Numerics Matrix4x4 then a Matrix3x2, 88 bytes as they are in
// memory, declared as a column-major shader sees them (graphics-vulkan.md section 9, "Push constants"): the 4x4 as
// float4x4 and the 3x2 as float2x3. Group (0, 0, 0) copies each matrix element by element, as raw bits, in the
// (row, column) order it indexes it: transform[r][c] at word r * 4 + c, then affine[r][c] at word 16 + r * 3 + c.
// Every group writes its id (x | y << 8 | z << 16, plus the top bit) at word 32 + x + 4y + 16z, so a readback shows
// exactly which groups of a grid up to 4 x 4 x 2 ran.

struct PushData
{
    float4x4 transform;
    float2x3 affine;
};

[[vk::push_constant]]
ConstantBuffer<PushData> push;

[[vk::binding(0, 0)]]
RWStructuredBuffer<uint> output;

[shader("compute")]
[numthreads(1, 1, 1)]
void csMain(uint3 group : SV_GroupID)
{
    if (all(group == uint3(0, 0, 0)))
    {
        for (uint r = 0; r < 4; r++)
        {
            for (uint c = 0; c < 4; c++)
            {
                output[(r * 4) + c] = asuint(push.transform[r][c]);
            }
        }

        for (uint r = 0; r < 2; r++)
        {
            for (uint c = 0; c < 3; c++)
            {
                output[16 + (r * 3) + c] = asuint(push.affine[r][c]);
            }
        }
    }

    output[32 + group.x + (group.y * 4) + (group.z * 16)] = 0x80000000u | group.x | (group.y << 8) | (group.z << 16);
}
