// Test shader for BrutalEngine.Graphics.Vulkan.Tests: a compute entry point that shows what a dispatch and its push
// constants reached. Group (0, 0, 0) copies the 20 push-constant bytes, as five words, into words 0 to 4 of the storage
// buffer; every group writes its id (x | y << 8 | z << 16, plus the top bit) at word 8 + x + 4y + 16z, so a readback
// shows exactly which groups of a grid up to 4 x 4 x 2 ran.

struct PushData
{
    uint words[5];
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
        for (uint i = 0; i < 5; i++)
        {
            output[i] = push.words[i];
        }
    }

    output[8 + group.x + (group.y * 4) + (group.z * 16)] = 0x80000000u | group.x | (group.y << 8) | (group.z << 16);
}
