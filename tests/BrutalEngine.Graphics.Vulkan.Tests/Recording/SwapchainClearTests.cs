using System;
using System.Linq;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Vma;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Frames;
using BrutalEngine.Graphics.Vulkan.Instances;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Swapchains;
using BrutalEngine.Graphics.Vulkan.Tests.Swapchains;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// A frame that acquires a swapchain image, clears it through a <see cref="CommandKind.ClearSwapchainImage"/> record
/// between the planner's two <see cref="ResourceState.ColorTarget"/> transitions, and presents it, recorded only through
/// the frame recorder (docs/design/graphics-vulkan.md section 10), on every adapter that can present to the shared raw
/// surface (<see cref="SharedRawSurface"/>), under synchronization validation.
/// </summary>
[Trait("Category", "Gpu")]
[Collection(nameof(SharedRawSurface))]
public sealed class SwapchainClearTests(VulkanSwapchainTests.SurfaceFixture fixture)
{
    private static readonly nint _timeout = unchecked((nint)VulkanSwapchainTests.WaitNanoseconds);

    // AC3: past every image twice through two frame slots, each frame's submit waiting on the acquire semaphore and
    // signalling the render-finished one at COLOR_ATTACHMENT_OUTPUT (FrameSlots.Submit). The swapchain images are in a
    // texture table as the device will register them. The acquired-image stage rules order the first transition after
    // the acquire and the signal after the last; with a NONE or TOP_OF_PIPE source stage synchronization validation
    // reports a hazard against the presentation engine. No error or warning may be reported.
    [Fact]
    public void AcquireClearPresent_IsSyncValidationClean()
    {
        VulkanInstance instance = fixture.Raw.Instance;
        (long Errors, long Warnings) counts = (instance.ValidationErrors, instance.ValidationWarnings);
        VulkanSwapchainTests.OnEveryPresentingAdapter(fixture, false, null, gpu =>
        {
            VulkanSwapchain swapchain = gpu.Create(2);
            Result<FrameSlots> created = FrameSlots.Create(gpu.Core, 2, new HeapAllocator(), new VulkanCallGate());
            Assert.True(created.IsSuccess, created.ToString());
            using FrameSlots slots = created.Value;
            ObjectTable<TextureFactory.Entry> textures = new();
            TextureDescription description = new() { Format = gpu.Plan.TextureFormat, Width = gpu.Plan.Width, Height = gpu.Plan.Height, MipLevels = 1, ArrayLayers = 1, Usage = TextureUsage.ColorTarget };
            ulong[] ids = [.. Enumerable.Range(0, swapchain.ImageCount).Select(i => textures.Add(new TextureFactory.Entry(swapchain.GetImage(i), default(VmaAllocation), description)))];
            RecorderContext context = new(new BackendObjectTable(), textures, new(), new(), new(), new(), new());
            FrameRecorder recorder = new(gpu.Core);
            VkExtent2D extent = new(gpu.Plan.Width, gpu.Plan.Height);

            for (int frame = 0; frame < (2 * swapchain.ImageCount) + 2; frame++)
            {
                int slot = frame % 2;
                Assert.True(slots.Wait(slot, _timeout).IsSuccess && slots.Begin(slot).IsSuccess);
                BackendAcquire acquired = swapchain.Acquire(slot, _timeout);
                Assert.Equal(SwapchainStatus.Success, acquired.Status);
                int image = acquired.ImageIndex;
                ResourceTransition toTarget = new() { Resource = ids[image], IsTexture = true, Before = ResourceState.Undefined, After = ResourceState.ColorTarget, MipLevelCount = 1, ArrayLayerCount = 1 };
                using PlanBuilder plan = new();
                plan.Add(CommandKind.Barrier, new BarrierCommand { Count = 1 }, (ReadOnlySpan<ResourceTransition>)[toTarget])
                    .Add(CommandKind.ClearSwapchainImage, new ClearSwapchainImageCommand { AcquiredIndex = 0 })
                    .Add(CommandKind.Barrier, new BarrierCommand { Count = 1 }, (ReadOnlySpan<ResourceTransition>)[toTarget with { Before = ResourceState.ColorTarget, After = ResourceState.Present }]);
                Result<CommandBuffer> commands = slots.BeginRecording(slot);
                Assert.True(commands.IsSuccess, commands.ToString());

                Result recorded = recorder.Record(commands.Value.Handle, GraphicsInternals.NewFramePlan(slot, frame, plan.Commands, [new SwapchainImageUse(1, image)]), context, [new(swapchain.GetImage(image), swapchain.GetView(image), extent)]);

                Assert.True(recorded.IsSuccess, recorded.ToString());
                Assert.True(slots.Submit(slot, [swapchain.GetAcquireSemaphore(slot)], [swapchain.GetRenderFinished(image)]).IsSuccess);
                Assert.Equal(SwapchainStatus.Success, swapchain.Present(gpu.Core.Queue, image).Status);
            }

            Assert.True(slots.WaitIdle(_timeout).IsSuccess);
        });

        Assert.True(counts == (instance.ValidationErrors, instance.ValidationWarnings), $"validation reported {instance.ValidationErrors - counts.Errors} errors, {instance.ValidationWarnings - counts.Warnings} warnings: {string.Join(" | ", fixture.Sink.Entries.TakeLast(3))}");
    }
}
