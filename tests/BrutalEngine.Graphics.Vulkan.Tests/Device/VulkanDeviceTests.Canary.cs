using System;
using Brutal.VulkanApi;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Instances;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Recording;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests;

// docs/design/graphics-vulkan.md section 1 (the negative canary) and section 5 (Execute's prologue, the only place the
// order is defined). Each row has its own loop: it expects exact message counts on the fixture's instance.
public sealed partial class VulkanDeviceTests
{
    [Fact]
    public void Canary_NoValidation_Throws()
    {
        foreach (GpuDevices.Adapter adapter in fixture.Raw.Presenting())
        {
            using TestDevice d = new(fixture.Raw.Instance, adapter, validation: false);

            Assert.Throws<InvalidOperationException>(d.Device.InjectValidationError);
        }
    }

    // One injection: nothing until the next Execute, then exactly one error naming the claimed layout; the frame after
    // reports nothing.
    [Fact]
    public void Canary_RealDevice_OneErrorAtTheNextExecute()
    {
        foreach (GpuDevices.Adapter adapter in fixture.Raw.Presenting())
        {
            using TestDevice d = new(fixture.Raw.Instance, adapter);
            long errors = d.Device.ValidationErrors;
            long warnings = d.Device.ValidationWarnings;

            d.Device.InjectValidationError();
            Assert.Equal(errors, d.Device.ValidationErrors);
            Assert.True(d.Device.BeginFrame(0).IsSuccess && d.Device.Execute(Empty(0)).IsSuccess && d.Device.WaitForFrame(0).IsSuccess, d.Name);

            Assert.Equal((errors + 1, warnings), (d.Device.ValidationErrors, d.Device.ValidationWarnings));
            Assert.Contains("VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL", fixture.Sink.Entries[^1].Message, StringComparison.Ordinal);
            Assert.True(d.Device.BeginFrame(0).IsSuccess && d.Device.Execute(Empty(0)).IsSuccess && d.Device.WaitForFrame(0).IsSuccess, d.Name);
            Assert.Equal(errors + 1, d.Device.ValidationErrors);
            Assert.Equal((errors + 1, warnings), (fixture.Raw.Instance.ValidationErrors, fixture.Raw.Instance.ValidationWarnings));
        }
    }

    // AC2: the frame's command buffer holds the prologue (the pending canary's barrier), then the plan (a texture barrier
    // and a copy into a HostReadback buffer), then the host-read barrier, in that order; the next frame, with nothing
    // pending and an empty plan, records nothing at all.
    [Fact]
    public void Execute_PrologueOrder()
    {
        foreach (GpuDevices.Adapter adapter in fixture.Raw.Presenting())
        {
            using TestDevice d = new(fixture.Raw.Instance, adapter, record: true);
            ulong texture = d.Created(d.Device.CreateTexture(Target));
            BackendBuffer source = d.Created(d.Device.CreateBuffer(new BufferDescription { Size = 64, Usage = BufferUsage.CopySource }, BackendMemory.HostUpload));
            BackendBuffer readback = d.Created(d.Device.CreateBuffer(new BufferDescription { Size = 64, Usage = BufferUsage.CopyDestination }, BackendMemory.HostReadback));
            ResourceTransition transition = new() { Resource = texture, IsTexture = true, Before = ResourceState.Undefined, After = ResourceState.ColorTarget, MipLevelCount = 1, ArrayLayerCount = 1 };
            using PlanBuilder plan = new();
            plan.Add(CommandKind.Barrier, new BarrierCommand { Count = 1 }, (ReadOnlySpan<ResourceTransition>)[transition])
                .Add(CommandKind.CopyBufferToBuffer, new CopyBufferToBufferCommand { Source = source.Id, Destination = readback.Id, Size = 64 });
            Assert.True(d.Device.Context.Textures.TryGet(texture, out Vulkan.Resources.TextureFactory.Entry entry), d.Name);
            long errors = d.Device.ValidationErrors;

            d.Device.InjectValidationError();
            Assert.True(d.Device.BeginFrame(0).IsSuccess && d.Device.Execute(GraphicsInternals.NewFramePlan(0, 0, plan.Commands, [])).IsSuccess, d.Name);
            Assert.True(d.Device.WaitForFrame(0).IsSuccess && d.Device.BeginFrame(0).IsSuccess, d.Name);
            int recorded = d.Commands!.Calls.Count;
            Assert.True(d.Device.Execute(Empty(0)).IsSuccess && d.Device.WaitForFrame(0).IsSuccess, d.Name);

            Assert.Equal(recorded, d.Commands.Calls.Count);
            object[] calls = [.. d.Commands.Calls];
            Assert.Equal(4, calls.Length);
            RecordingCommands.BarrierCall canary = Assert.IsType<RecordingCommands.BarrierCall>(calls[0]);
            VkImageMemoryBarrier2 claimed = Assert.Single(canary.Images);
            Assert.Equal((VkImageLayout.ShaderReadOnlyOptimal, VkImageLayout.General), (claimed.OldLayout, claimed.NewLayout));
            Assert.NotEqual(entry.Image, claimed.Image);
            RecordingCommands.BarrierCall planned = Assert.IsType<RecordingCommands.BarrierCall>(calls[1]);
            Assert.Equal(entry.Image, Assert.Single(planned.Images).Image);
            RecordingCommands.CopyBufferCall copy = Assert.IsType<RecordingCommands.CopyBufferCall>(calls[2]);
            RecordingCommands.BarrierCall last = Assert.IsType<RecordingCommands.BarrierCall>(calls[3]);
            VkMemoryBarrier2 hostRead = Assert.Single(last.Memory);
            Assert.Equal((VkPipelineStageFlags2.HostBit, VkAccessFlags2.HostReadBit), (hostRead.DstStageMask, hostRead.DstAccessMask));
            Assert.Equal([canary.Commands, canary.Commands, canary.Commands], new[] { planned.Commands, copy.Commands, last.Commands });
            Assert.Equal(errors + 1, d.Device.ValidationErrors);
            d.Device.Destroy(BackendObjectKind.Texture, texture);
            d.Device.Destroy(BackendObjectKind.Buffer, source.Id);
            d.Device.Destroy(BackendObjectKind.Buffer, readback.Id);
        }
    }

    // The counts are the device's instance's, which only grow: a deliberate error shows in both.
    [Fact]
    public void Statistics_RealDevice_MirrorTheInstance()
    {
        foreach (GpuDevices.Adapter adapter in fixture.Raw.Presenting())
        {
            using TestDevice d = new(fixture.Raw.Instance, adapter);
            VulkanInstance instance = fixture.Raw.Instance;
            Assert.Equal((instance.ValidationErrors, instance.ValidationWarnings), (d.Device.ValidationErrors, d.Device.ValidationWarnings));
            long errors = d.Device.ValidationErrors;

            d.Device.InjectValidationError();
            Assert.True(d.Device.BeginFrame(0).IsSuccess && d.Device.Execute(Empty(0)).IsSuccess && d.Device.WaitForFrame(0).IsSuccess, d.Name);

            Assert.Equal(errors + 1, d.Device.ValidationErrors);
            Assert.Equal((instance.ValidationErrors, instance.ValidationWarnings), (d.Device.ValidationErrors, d.Device.ValidationWarnings));
        }
    }

    // A canary image that can't be created is one Error line and nothing pending: the next frame reports nothing, and a
    // later injection still fires once.
    [Fact]
    public void Canary_FailedImage_LoggedAndNothingPending()
    {
        foreach (GpuDevices.Adapter adapter in fixture.Raw.Presenting())
        {
            using TestDevice d = new(fixture.Raw.Instance, adapter);
            long errors = d.Device.ValidationErrors;
            VulkanFaultInjector faults = new();
            faults.FailNth(VulkanCall.CreateImage, 1, VkResult.ErrorOutOfDeviceMemory);
            d.Gate.Faults = faults;

            d.Device.InjectValidationError();

            d.Gate.Faults = null;
            Assert.False(StillArmed(faults, VulkanCall.CreateImage), $"{d.Name}: the canary image was never made");
            Assert.Single(d.Log.Entries, e => e.Level == LogLevel.Error && e.Message.StartsWith("validation canary not injected: ", StringComparison.Ordinal));
            Assert.True(d.Device.BeginFrame(0).IsSuccess && d.Device.Execute(Empty(0)).IsSuccess && d.Device.WaitForFrame(0).IsSuccess, d.Name);
            Assert.Equal(errors, d.Device.ValidationErrors);
            d.Device.InjectValidationError();
            Assert.True(d.Device.BeginFrame(0).IsSuccess && d.Device.Execute(Empty(0)).IsSuccess && d.Device.WaitForFrame(0).IsSuccess, d.Name);
            Assert.Equal(errors + 1, d.Device.ValidationErrors);
        }
    }
}
