using System;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Vulkan.Frames;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Frames;

// docs/design/graphics-vulkan.md section 5: a submit waits on the acquire semaphores and signals the render-finished
// semaphores at COLOR_ATTACHMENT_OUTPUT. The validation layer can't tell the stage apart on empty command buffers, so
// the entries are read back on the host, against literals from BRUTAL's bindings: SemaphoreSubmitInfo is 1000314005
// (Brutal.Vulkan/Generated/Enums/VkStructureType.gen.cs:3907), ColorAttachmentOutputBit 0x400
// (Brutal.Vulkan/Generated/Enums/VkPipelineStageFlags2.gen.cs:213).
public sealed unsafe class SemaphoreDescriptionTests
{
    [Fact]
    public void Describe_EachEntry_IsBinaryAtColorAttachmentOutput()
    {
        // Every byte starts as 0xFF, so each field the entries must carry has to be written.
        VkSemaphoreSubmitInfo* infos = stackalloc VkSemaphoreSubmitInfo[3];
        new Span<byte>(infos, 3 * sizeof(VkSemaphoreSubmitInfo)).Fill(0xFF);
        VkSemaphore[] semaphores = [new VkSemaphore(0x1234), new VkSemaphore(0x5678)];

        FrameSlots.Describe(infos, semaphores);

        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(1000314005, *(int*)&infos[i]);
            Assert.True(infos[i].Next == null);
            Assert.Equal(semaphores[i].VkHandle, infos[i].Semaphore.VkHandle);
            Assert.Equal((nint)0, infos[i].Value);
            Assert.Equal((VkPipelineStageFlags2)0x00000400, infos[i].StageMask);
            Assert.Equal(0, infos[i].DeviceIndex);
        }

        // Nothing past the last semaphore is touched.
        Assert.Equal(-1, *(int*)&infos[2]);
    }
}
