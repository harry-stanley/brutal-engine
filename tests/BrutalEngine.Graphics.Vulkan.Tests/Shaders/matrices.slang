// Test shader for BrutalEngine.Graphics.Vulkan.Tests: shows how push-constant matrices arrive under the cook tool's
// default matrix layout (column-major). The push block is a System.Numerics Matrix4x4 then a Matrix3x2, 88 bytes as
// they are in memory, declared the way a column-major shader sees them: the 4x4 as float4x4 and the 3x2 as float2x3
// (a float3x2 would take 32 bytes, two float3 columns 16 bytes apart). The shader copies each matrix element by element
// into the storage buffer, in the (row, column) order it indexes it: transform[r][c] at word r * 4 + c, then
// affine[r][c] at word 16 + r * 3 + c.

struct PushData
{
    float4x4 transform;
    float2x3 affine;
};

[[vk::push_constant]]
ConstantBuffer<PushData> push;

[[vk::binding(0, 0)]]
RWStructuredBuffer<float> output;

[shader("compute")]
[numthreads(1, 1, 1)]
void csMain()
{
    for (uint r = 0; r < 4; r++)
    {
        for (uint c = 0; c < 4; c++)
        {
            output[(r * 4) + c] = push.transform[r][c];
        }
    }

    for (uint r = 0; r < 2; r++)
    {
        for (uint c = 0; c < 3; c++)
        {
            output[16 + (r * 3) + c] = push.affine[r][c];
        }
    }
}
