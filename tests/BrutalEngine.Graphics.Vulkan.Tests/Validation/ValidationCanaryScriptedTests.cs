using System;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Vma;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Memory;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Memory;
using BrutalEngine.Graphics.Vulkan.Tests.Recording;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using BrutalEngine.Graphics.Vulkan.Validation;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Validation;

/// <summary>
/// The canary over scripted seams: what it creates, what it records and when, its failures and its disposal. The GPU rows
/// (<see cref="ValidationCanaryTests"/>) observe the layer's reports.
/// </summary>
public sealed class ValidationCanaryScriptedTests
{
    private static readonly VkCommandBuffer _commands = new(0x7500);

    [Fact]
    public void Record_NothingInjected_RecordsNothing()
    {
        RecordingTextures textures = new();
        using ValidationCanary canary = new(textures, new VulkanCallGate());
        RecordingCommands native = new();

        canary.Record(native, _commands);

        Assert.Empty(native.Calls);
        Assert.Equal(0, textures.CreateCalls);
        Assert.False(canary.IsPending);
    }

    // The image the remarks describe, created by the first injection only.
    [Fact]
    public void Inject_FirstCall_CreatesCanaryImageOnce()
    {
        RecordingTextures textures = new();
        using ValidationCanary canary = new(textures, new VulkanCallGate());

        Assert.True(canary.Inject().IsSuccess);
        Assert.True(canary.Inject().IsSuccess);

        Assert.Equal(1, textures.CreateCalls);
        Assert.Equal(textures.LastCreated.Image.VkHandle, canary.Image.VkHandle);
        Assert.True(canary.IsPending);
        VkImageCreateInfo info = textures.LastInfo;
        Assert.Equal(
            (VkImageType._2D, VkFormat.R8G8B8A8UNorm, 1, 1, 1, 1, 1, VkSampleCountFlags._1Bit, VkImageTiling.Optimal, VkImageUsageFlags.SampledBit, VkSharingMode.Exclusive, VkImageLayout.Undefined),
            (info.ImageType, info.Format, info.Extent.Width, info.Extent.Height, info.Extent.Depth, info.MipLevels, info.ArrayLayers, info.Samples, info.Tiling, info.Usage, info.SharingMode, info.InitialLayout));
        VmaAllocationCreateInfo expected = MemoryPlacement.For(BackendMemory.DeviceLocal);
        VmaAllocationCreateInfo placement = textures.LastPlacement;
        Assert.Equal((expected.Usage, expected.Flags, expected.RequiredFlags, expected.PreferredFlags), (placement.Usage, placement.Flags, placement.RequiredFlags, placement.PreferredFlags));
    }

    // The violation: one image barrier on the canary image claiming SHADER_READ_ONLY_OPTIMAL, to GENERAL, over its one
    // subresource, with nothing else in the call.
    [Fact]
    public void Record_AfterInjection_RecordsWrongOldLayoutBarrier()
    {
        RecordingTextures textures = new();
        using ValidationCanary canary = new(textures, new VulkanCallGate());
        RecordingCommands native = new();
        Assert.True(canary.Inject().IsSuccess);

        canary.Record(native, _commands);

        RecordingCommands.BarrierCall call = Assert.IsType<RecordingCommands.BarrierCall>(Assert.Single(native.Calls));
        Assert.Equal((_commands.VkHandle, default(VkDependencyFlags), true, 0, 0), (call.Commands.VkHandle, call.Flags, call.NullNext, call.Memory.Length, call.Buffers.Length));
        VkImageMemoryBarrier2 barrier = Assert.Single(call.Images);
        Assert.Equal(canary.Image.VkHandle, barrier.Image.VkHandle);
        Assert.Equal((VkImageLayout.ShaderReadOnlyOptimal, VkImageLayout.General), (barrier.OldLayout, barrier.NewLayout));
        Assert.Equal(
            (VkPipelineStageFlags2.AllCommandsBit, VkAccessFlags2.MemoryWriteBit, VkPipelineStageFlags2.AllCommandsBit, VkAccessFlags2.MemoryReadBit | VkAccessFlags2.MemoryWriteBit),
            (barrier.SrcStageMask, barrier.SrcAccessMask, barrier.DstStageMask, barrier.DstAccessMask));
        Assert.Equal((VK.QUEUE_FAMILY_IGNORED, VK.QUEUE_FAMILY_IGNORED), (barrier.SrcQueueFamilyIndex, barrier.DstQueueFamilyIndex));
        VkImageSubresourceRange range = barrier.SubresourceRange;
        Assert.Equal((VkImageAspectFlags.ColorBit, 0, 1, 0, 1), (range.AspectMask, range.BaseMipLevel, range.LevelCount, range.BaseArrayLayer, range.LayerCount));
        Assert.False(canary.IsPending);
    }

    [Fact]
    public void Record_TwoInjections_RecordsOneBarrier()
    {
        using ValidationCanary canary = new(new RecordingTextures(), new VulkanCallGate());
        RecordingCommands native = new();
        Assert.True(canary.Inject().IsSuccess && canary.Inject().IsSuccess);

        canary.Record(native, _commands);
        canary.Record(native, _commands);

        Assert.Single(native.Calls);
    }

    // Each injection after a recorded one is recorded again, on the same image.
    [Fact]
    public void Record_InjectionAfterRecord_RecordsAgain()
    {
        RecordingTextures textures = new();
        using ValidationCanary canary = new(textures, new VulkanCallGate());
        RecordingCommands native = new();

        for (int i = 0; i < 3; i++)
        {
            Assert.True(canary.Inject().IsSuccess);
            canary.Record(native, _commands);
        }

        Assert.Equal(3, native.Calls.Count);
        Assert.All(native.Calls, call => Assert.Equal(canary.Image.VkHandle, ((RecordingCommands.BarrierCall)call).Images[0].Image.VkHandle));
        Assert.Equal(1, textures.CreateCalls);
    }

    // A failed creation changes nothing: no image, nothing pending, nothing recorded or destroyed; the next injection
    // tries again and succeeds.
    [Theory]
    [InlineData(VkResult.ErrorOutOfDeviceMemory, ErrorKind.OutOfMemory)]
    [InlineData(VkResult.ErrorDeviceLost, ErrorKind.Unavailable)]
    [InlineData(VkResult.ErrorInitializationFailed, ErrorKind.Native)]
    public void Inject_CreateFails_ReturnsErrorAndChangesNothing(VkResult code, ErrorKind kind)
    {
        RecordingTextures textures = new();
        VulkanFaultInjector faults = new();
        faults.FailNth(VulkanCall.CreateImage, 1, code);
        VulkanCallGate gate = new() { Faults = faults };
        ValidationCanary canary = new(textures, gate);
        RecordingCommands native = new();

        Result failed = canary.Inject();

        Assert.Equal(kind, failed.Error.Kind);
        Assert.Equal(code == VkResult.ErrorDeviceLost, gate.IsLost);
        Assert.Equal(0, textures.CreateCalls);
        Assert.False(canary.IsPending);
        Assert.Equal(0, canary.Image.VkHandle);
        canary.Record(native, _commands);
        Assert.Empty(native.Calls);
        Assert.True(canary.Inject().IsSuccess);
        Assert.Equal(1, textures.CreateCalls);
        canary.Dispose();
        Assert.Single(textures.Destroyed);
    }

    [Fact]
    public void Inject_DriverFails_ReturnsNativeCode()
    {
        RecordingTextures textures = new() { CreateResult = VkResult.ErrorOutOfHostMemory };
        using ValidationCanary canary = new(textures, new VulkanCallGate());

        Result failed = canary.Inject();

        Assert.Equal((ErrorKind.OutOfMemory, (int)VkResult.ErrorOutOfHostMemory), (failed.Error.Kind, failed.Error.NativeCode));
        Assert.Equal(1, textures.CreateCalls);
        Assert.False(canary.IsPending);
        Assert.Equal(0, canary.Image.VkHandle);
    }

    [Fact]
    public void Dispose_AfterInjection_DestroysImageOnce()
    {
        RecordingTextures textures = new();
        ValidationCanary canary = new(textures, new VulkanCallGate());
        Assert.True(canary.Inject().IsSuccess);
        (VkImage Image, VmaAllocation Allocation) created = textures.LastCreated;

        canary.Dispose();
        canary.Dispose();

        (VkImage Image, VmaAllocation Allocation) destroyed = Assert.Single(textures.Destroyed);
        Assert.Equal((created.Image.VkHandle, created.Allocation.VkHandle), (destroyed.Image.VkHandle, destroyed.Allocation.VkHandle));
        Assert.Equal(0, canary.Image.VkHandle);
    }

    [Fact]
    public void Dispose_NothingInjected_DestroysNothing()
    {
        RecordingTextures textures = new();
        ValidationCanary canary = new(textures, new VulkanCallGate());

        canary.Dispose();

        Assert.Empty(textures.Destroyed);
    }

    [Fact]
    public void Inject_AfterDispose_Throws()
    {
        RecordingTextures textures = new();
        ValidationCanary canary = new(textures, new VulkanCallGate());
        canary.Dispose();

        Assert.Throws<ObjectDisposedException>(() => canary.Inject());
        Assert.Equal(0, textures.CreateCalls);
    }

    [Fact]
    public void Record_AfterDispose_Throws()
    {
        ValidationCanary canary = new(new RecordingTextures(), new VulkanCallGate());
        Assert.True(canary.Inject().IsSuccess);
        canary.Dispose();
        RecordingCommands native = new();

        Assert.Throws<ObjectDisposedException>(() => canary.Record(native, _commands));
        Assert.Empty(native.Calls);
    }

    [Fact]
    public void Record_NullNative_Throws()
    {
        using ValidationCanary canary = new(new RecordingTextures(), new VulkanCallGate());
        Assert.True(canary.Inject().IsSuccess);

        Assert.Equal("native", Assert.Throws<ArgumentNullException>(() => canary.Record(null!, _commands)).ParamName);
        Assert.True(canary.IsPending);
    }

    [Fact]
    public void Constructor_NullArguments_Throw()
    {
        Assert.Equal("native", Assert.Throws<ArgumentNullException>(() => new ValidationCanary(null!, new VulkanCallGate())).ParamName);
        Assert.Equal("gate", Assert.Throws<ArgumentNullException>(() => new ValidationCanary(new RecordingTextures(), null!)).ParamName);
        Assert.Equal("core", Assert.Throws<ArgumentNullException>(() => new ValidationCanary(null!, default, new VulkanCallGate())).ParamName);
    }

    // The constructor's documented misuse on a live device: a null VMA handle (refused by the texture seam it builds).
    [Fact]
    [Trait("Category", "Gpu")]
    public void Constructor_NullVma_Throws()
    {
        using GpuResourceFixture fixture = new();
        GpuResourceFixture.Gpu gpu = fixture.Gpus[0];

        Assert.Equal("vma", Assert.Throws<ArgumentException>(() => new ValidationCanary(gpu.Core, default, gpu.Gate)).ParamName);
    }

    // The constructor's documented misuse: a core disposed before the canary is made.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Constructor_DisposedCore_Throws()
    {
        using GpuResourceFixture fixture = new();
        GpuResourceFixture.Gpu gpu = fixture.Gpus[0];
        VulkanDeviceCore core = GpuAllocators.CreateDevice(fixture.Instance, GpuDevices.Suitable(fixture.Instance)[0], withoutBudget: false);
        core.Dispose();

        Assert.Throws<ObjectDisposedException>(() => new ValidationCanary(core, gpu.Vma, gpu.Gate));
    }
}
