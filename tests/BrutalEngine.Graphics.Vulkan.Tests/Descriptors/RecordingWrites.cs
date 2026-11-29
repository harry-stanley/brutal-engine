using System.Collections.Generic;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Vulkan.Descriptors;

namespace BrutalEngine.Graphics.Vulkan.Tests.Descriptors;

/// <summary>
/// Observes the writer's native call: counts it and, unless <see cref="Copy"/> is off (so an allocation window can use
/// it), copies each write with the info it points at while the pointers are valid, then forwards to <see cref="Inner"/>.
/// </summary>
internal sealed unsafe class RecordingWrites : BindGroupWriter.INative
{
    public BindGroupWriter.INative? Inner { get; init; }

    public bool Copy { get; init; } = true;

    public int Calls { get; private set; }

    /// <summary>Gets each call's writes, with the buffer or image info each pointed at (null when its pointer was).</summary>
    public List<List<(VkWriteDescriptorSet Write, VkDescriptorBufferInfo? Buffer, VkDescriptorImageInfo? Image)>> Recorded { get; } = [];

    public void Update(int count, VkWriteDescriptorSet* writes)
    {
        Calls++;
        if (Copy)
        {
            List<(VkWriteDescriptorSet, VkDescriptorBufferInfo?, VkDescriptorImageInfo?)> call = [];
            for (int i = 0; i < count; i++)
            {
                VkWriteDescriptorSet write = writes[i];
                call.Add((write, write.BufferInfo == null ? null : *write.BufferInfo, write.ImageInfo == null ? null : *write.ImageInfo));
            }

            Recorded.Add(call);
        }

        Inner?.Update(count, writes);
    }
}
