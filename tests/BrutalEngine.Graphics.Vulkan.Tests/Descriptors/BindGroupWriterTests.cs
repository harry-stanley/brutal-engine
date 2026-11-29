using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Descriptors;
using BrutalEngine.Graphics.Vulkan.Frames;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using Xunit;
using Gpu = BrutalEngine.Graphics.Vulkan.Tests.Resources.GpuResourceFixture.Gpu;
using Resource = BrutalEngine.Graphics.Vulkan.Descriptors.BindGroupWriter.Resource;

namespace BrutalEngine.Graphics.Vulkan.Tests.Descriptors;

/// <summary>
/// The bind group writer (docs/design/graphics-vulkan.md section 8, "Writes"): its rules over a recording seam and
/// made-up tables, and on every suitable real adapter of one shared validated instance the one call and its image layouts,
/// a validation-clean dispatch of the cooked bindings shader with a persistent and a frame group (recorded with raw
/// commands), and 1,000 warm frames that allocate and write frame groups without a managed allocation.
/// </summary>
public sealed unsafe class BindGroupWriterTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    private const long WaitNanoseconds = 5_000_000_000;
    private static readonly nint _timeout = unchecked((nint)WaitNanoseconds);
    private static readonly VkDescriptorSet _set = new(0x6000);

    [Fact]
    [Trait("Category", "Gpu")]
    public void Write_ImageLayouts_AndOneCall()
    {
        OnEveryGpu(gpu =>
        {
            using BindingScene scene = new(gpu);
            using PersistentPools pools = new(gpu.Core, gpu.Gate);
            RecordingWrites native = new() { Inner = new BindGroupWriter.NativeWrites(gpu.Core.Device) };
            PersistentPools.PooledSet set = pools.Allocate(scene.SetLayout(0)).Value;

            Assert.True(new BindGroupWriter(native).Write(set.Set, BindingScene.Set0, scene.Set0Entries, scene.Tables).IsSuccess);

            // Types STORAGE_BUFFER 7, SAMPLED_IMAGE 2, SAMPLER 0, STORAGE_IMAGE 3; layouts SHADER_READ_ONLY_OPTIMAL 5 and
            // GENERAL 1 (the Vulkan specification's values); VK_WHOLE_SIZE is ~0.
            List<(VkWriteDescriptorSet Write, VkDescriptorBufferInfo? Buffer, VkDescriptorImageInfo? Image)> writes = Assert.Single(native.Recorded);
            Assert.Equal(1, native.Calls);
            Assert.Equal(
                [(0, 0, 7), (1, 0, 7), (2, 0, 2), (2, 1, 2), (3, 0, 0), (4, 0, 3)],
                writes.Select(w => (w.Write.DstBinding, w.Write.DstArrayElement, (int)w.Write.DescriptorType)));
            Assert.All(writes, w => Assert.Equal((set.Set, 1, (nint)0), (w.Write.DstSet, w.Write.DescriptorCount, (nint)w.Write.Next)));
            Assert.Equal((scene.Buffer(0).VkHandle, 0UL, ulong.MaxValue), Info(writes[0].Buffer));
            Assert.Equal((scene.Buffer(1).VkHandle, 256UL, 512UL), Info(writes[1].Buffer));
            Assert.Equal([(scene.ViewHandle(0).VkHandle, 0, 5), (scene.ViewHandle(1).VkHandle, 0, 5), (0, scene.SamplerHandle.VkHandle, 0), (scene.ViewHandle(2).VkHandle, 0, 1)], writes.Skip(2).Select(w => Info(w.Image)));
            Assert.All(writes, w => Assert.True(w.Buffer is null != w.Image is null, "each write points at exactly one info"));
            Assert.True(pools.Free(set).IsSuccess);
        });
    }

    [Fact]
    [Trait("Category", "Gpu")]
    public void Dispatch_WithWrittenGroup_IsValidationClean()
    {
        OnEveryGpu(gpu =>
        {
            using BindingScene scene = new(gpu);
            using PersistentPools persistent = new(gpu.Core, gpu.Gate);
            using FramePools frame = new(gpu.Core, gpu.Gate, 2, new HeapAllocator(), default);
            FrameSlots slots = FrameSlots.Create(gpu.Core, 2, new HeapAllocator(), gpu.Gate, frame).Value;
            RecordingWrites native = new() { Inner = new BindGroupWriter.NativeWrites(gpu.Core.Device), Copy = false };
            BindGroupWriter writer = new(native);
            PersistentPools.PooledSet group = persistent.Allocate(scene.SetLayout(0)).Value;
            Assert.True(writer.Write(group.Set, BindingScene.Set0, scene.Set0Entries, scene.Tables).IsSuccess);
            VkPipeline pipeline = CreatePipeline(gpu.Core.Device, scene);

            // Both slots twice: the persistent group in set 0, a frame group in set 1 written each frame.
            for (int i = 0; i < 4; i++)
            {
                int slot = i % 2;
                Assert.True(slots.Wait(slot, _timeout).IsSuccess && slots.Begin(slot).IsSuccess);
                Result<VkDescriptorSet> frameGroup = frame.Allocate(slot, scene.SetLayout(1));
                Assert.True(frameGroup.IsSuccess && writer.Write(frameGroup.Value, BindingScene.Set1, scene.Set1Entries, scene.Tables).IsSuccess);
                Result<CommandBuffer> commands = slots.BeginRecording(slot);
                Assert.True(commands.IsSuccess, commands.ToString());
                RecordDispatch(gpu.Core.Device, commands.Value.Handle, scene, pipeline, [group.Set, frameGroup.Value]);
                Assert.True(slots.Submit(slot, [], []).IsSuccess);
            }

            Assert.True(slots.WaitIdle(_timeout).IsSuccess);
            Assert.Equal(5, native.Calls);
            gpu.Core.Device.PInvoke.vkDestroyPipeline.Invoke(gpu.Core.Device.Handle, pipeline, null);
            Assert.True(persistent.Free(group).IsSuccess);
            slots.Dispose();
        });
    }

    // AC4: per frame a frame group of each layout, allocated and written, over 1,000 warm frames.
    [Fact]
    [Trait("Category", "Gpu")]
    public void WarmFrames_AllocateAndWrite_DoNotAllocate()
    {
        OnEveryGpu(gpu =>
        {
            using BindingScene scene = new(gpu);
            using FramePools pools = new(gpu.Core, gpu.Gate, 2, new HeapAllocator(), default);
            FrameSlots slots = FrameSlots.Create(gpu.Core, 2, new HeapAllocator(), gpu.Gate, pools).Value;
            BindGroupWriter writer = new(gpu.Core);
            BindGroupWriter.Tables tables = scene.Tables;
            Resource[] set0 = scene.Set0Entries, set1 = scene.Set1Entries;
            (VkDescriptorSetLayout layout0, VkDescriptorSetLayout layout1) = (scene.SetLayout(0), scene.SetLayout(1));

            // The warm-up is the measured frame, once per slot (the one-time costs: the slots' pools and arrays, the JIT).
            bool ok = true;
            long start = 0;
            for (int i = 0; i < 1_002; i++)
            {
                if (i == 2)
                {
                    start = GC.GetAllocatedBytesForCurrentThread();
                }

                int slot = i % 2;
                ok &= slots.Wait(slot, _timeout).IsSuccess && slots.Begin(slot).IsSuccess;
                Result<VkDescriptorSet> first = pools.Allocate(slot, layout0);
                Result<VkDescriptorSet> second = pools.Allocate(slot, layout1);
                ok &= first.IsSuccess && second.IsSuccess;
                ok &= writer.Write(first.IsSuccess ? first.Value : default, BindingScene.Set0, set0, tables).IsSuccess;
                ok &= writer.Write(second.IsSuccess ? second.Value : default, BindingScene.Set1, set1, tables).IsSuccess;
                ok &= slots.BeginRecording(slot).IsSuccess && slots.Submit(slot, [], []).IsSuccess;
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.True(ok, "a frame call failed");
            Assert.Equal(0L, allocated);
            Assert.True(slots.WaitIdle(_timeout).IsSuccess);
            slots.Dispose();
        });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(BindGroupWriter.StackEntries)]
    [InlineData(BindGroupWriter.StackEntries + 1)]
    public void Write_AtAndPastTheStackLimit_WritesEveryEntryOnce(int count)
    {
        (BindGroupWriter.Tables tables, ulong[] buffers, ulong[] views, _) = FakeTables(count);
        BindGroupLayoutEntry[] layout = [new(5, ShaderStages.Fragment, BindingType.UniformBuffer, count + 1), new(2, ShaderStages.Fragment, BindingType.StorageTexture, count + 1)];

        // Buffers and textures alternate, so each info index differs from its write's and from the other kind's.
        Resource[] entries = [.. Enumerable.Range(0, count).Select(i => i % 2 == 0
            ? new Resource(BindGroupEntryKind.Buffer, 5, i, buffers[i], 16 * i, 4 + i)
            : new Resource(BindGroupEntryKind.Texture, 2, i, views[i]))];
        RecordingWrites native = new();

        Assert.True(new BindGroupWriter(native).Write(_set, layout, entries, tables).IsSuccess);

        List<(VkWriteDescriptorSet Write, VkDescriptorBufferInfo? Buffer, VkDescriptorImageInfo? Image)> writes = Assert.Single(native.Recorded);
        Assert.Equal(count, writes.Count);
        for (int i = 0; i < count; i++)
        {
            Assert.Equal((_set, i % 2 == 0 ? 5 : 2, i, 1), (writes[i].Write.DstSet, writes[i].Write.DstBinding, writes[i].Write.DstArrayElement, writes[i].Write.DescriptorCount));
            Assert.Equal(i % 2 == 0 ? (6, (nint)(0x100 + i), (ulong)(16 * i), (ulong)(4 + i), true) : (3, (nint)(0x200 + i), 0UL, 1UL, false), Described(writes[i]));
        }
    }

    // A buffer entry of size 0 binds the rest of the buffer; a sampler entry is written with no view and layout.
    [Fact]
    public void Write_WholeBufferAndSampler_AreWrittenAsGiven()
    {
        (BindGroupWriter.Tables tables, ulong[] buffers, _, ulong[] samplers) = FakeTables(2);
        BindGroupLayoutEntry[] layout = [new(0, ShaderStages.Compute, BindingType.ReadOnlyStorageBuffer), new(1, ShaderStages.Compute, BindingType.Sampler, 2)];
        RecordingWrites native = new();

        Assert.True(new BindGroupWriter(native).Write(_set, layout, [new(BindGroupEntryKind.Buffer, 0, 0, buffers[1], 64), new(BindGroupEntryKind.Sampler, 1, 1, samplers[1])], tables).IsSuccess);

        List<(VkWriteDescriptorSet Write, VkDescriptorBufferInfo? Buffer, VkDescriptorImageInfo? Image)> writes = Assert.Single(native.Recorded);
        Assert.Equal((7, (nint)0x101, 64UL, ulong.MaxValue, true), Described(writes[0]));
        Assert.Equal(((VkDescriptorType)0, (nint)0, (nint)0x301, (VkImageLayout)0), (writes[1].Write.DescriptorType, writes[1].Image!.Value.ImageView.VkHandle, writes[1].Image!.Value.Sampler.VkHandle, writes[1].Image!.Value.ImageLayout));
    }

    // Each entry fails after a valid one; the binding in the layout that each kind fits is 0 (buffer), 1 (texture), 2 (sampler).
    [Theory]
    [InlineData(BindGroupEntryKind.Buffer, 0, 99, BindGroupWriter.StaleResource)] // never issued
    [InlineData(BindGroupEntryKind.Buffer, 0, -2, BindGroupWriter.StaleResource)] // destroyed
    [InlineData(BindGroupEntryKind.Texture, 1, 0, BindGroupWriter.StaleResource)] // zero
    [InlineData(BindGroupEntryKind.Texture, 1, -2, BindGroupWriter.StaleResource)]
    [InlineData(BindGroupEntryKind.Sampler, 2, -2, BindGroupWriter.StaleResource)]
    [InlineData(BindGroupEntryKind.Sampler, 2, 0, BindGroupWriter.StaleResource)]
    [InlineData(BindGroupEntryKind.Buffer, 7, -1, BindGroupWriter.Mismatch)] // a binding the layout doesn't have
    [InlineData(BindGroupEntryKind.Texture, 0, -1, BindGroupWriter.Mismatch)] // a view on the uniform buffer binding
    [InlineData(BindGroupEntryKind.Buffer, 2, -1, BindGroupWriter.Mismatch)] // a buffer on the sampler binding
    [InlineData(BindGroupEntryKind.Sampler, 1, -1, BindGroupWriter.Mismatch)] // a sampler on the sampled image binding
    [InlineData(BindGroupEntryKind.Texture, 3, -1, BindGroupWriter.Mismatch)]
    public void Write_StaleOrMismatchedEntry_IsNativeWithNoCall(BindGroupEntryKind kind, int binding, long id, string message)
    {
        (BindGroupWriter.Tables tables, ulong[] buffers, ulong[] views, ulong[] samplers) = FakeTables(2);
        ulong[] ids = kind switch { BindGroupEntryKind.Buffer => buffers, BindGroupEntryKind.Texture => views, _ => samplers };
        Assert.True(kind switch { BindGroupEntryKind.Buffer => tables.Buffers.TryRemove(ids[1], out _), BindGroupEntryKind.Texture => tables.Views.TryRemove(ids[1], out _), _ => tables.Samplers.TryRemove(ids[1], out _) });
        RecordingWrites native = new();
        Resource bad = new(kind, binding, 0, id switch { -1 => ids[0], -2 => ids[1], _ => (ulong)id });

        Result result = new BindGroupWriter(native).Write(_set, Layout, [new(BindGroupEntryKind.Buffer, 0, 0, buffers[0]), bad], tables);

        Assert.Equal(new EngineError(ErrorKind.Native, message), result.Error);
        Assert.Equal(0, native.Calls);
    }

    // Up to the stack's size, on success and on both failures, after a warm-up; one past it builds arrays.
    [Fact]
    public void Write_AllocatesNothingUpToTheStackLimit()
    {
        (BindGroupWriter.Tables tables, ulong[] buffers, _, _) = FakeTables(BindGroupWriter.StackEntries + 1);
        BindGroupLayoutEntry[] layout = [new(0, ShaderStages.Vertex, BindingType.StorageBuffer, BindGroupWriter.StackEntries + 1)];
        Resource[] entries = [.. buffers.Select((id, i) => new Resource(BindGroupEntryKind.Buffer, 0, i, id))];
        Resource[] stale = [entries[0], entries[1] with { Id = 77 }];
        Resource[] mismatched = [entries[0], entries[1] with { Binding = 3 }];
        BindGroupWriter writer = new(new RecordingWrites { Copy = false });
        ReadOnlySpan<Resource> limit = entries.AsSpan(0, BindGroupWriter.StackEntries);
        bool ok = writer.Write(_set, layout, limit, tables).IsSuccess && writer.Write(_set, layout, stale, tables).IsFailure && writer.Write(_set, layout, mismatched, tables).IsFailure;

        long before = GC.GetAllocatedBytesForCurrentThread();
        ok &= writer.Write(_set, layout, limit, tables).IsSuccess;
        ok &= writer.Write(_set, layout, stale, tables).Error.Message == BindGroupWriter.StaleResource;
        ok &= writer.Write(_set, layout, mismatched, tables).Error.Message == BindGroupWriter.Mismatch;
        long atLimit = GC.GetAllocatedBytesForCurrentThread() - before;
        before = GC.GetAllocatedBytesForCurrentThread();
        ok &= writer.Write(_set, layout, entries, tables).IsSuccess;
        long pastLimit = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(ok);
        Assert.Equal(0L, atLimit);
        Assert.True(pastLimit > 0, "a group past the stack limit builds its writes in arrays, as documented");
    }

    [Fact]
    public void Constructor_NullArguments_Throw()
    {
        Assert.Equal("native", Assert.Throws<ArgumentNullException>(() => new BindGroupWriter((BindGroupWriter.INative)null!)).ParamName);
        Assert.Equal("core", Assert.Throws<ArgumentNullException>(() => new BindGroupWriter((BrutalEngine.Graphics.Vulkan.Devices.VulkanDeviceCore)null!)).ParamName);
    }

    private static BindGroupLayoutEntry[] Layout => [new(0, ShaderStages.Vertex, BindingType.UniformBuffer), new(1, ShaderStages.Vertex, BindingType.SampledTexture), new(2, ShaderStages.Vertex, BindingType.Sampler), new(3, ShaderStages.Vertex, BindingType.StorageBuffer)];

    // Tables with count made-up buffers (handles 0x100 + i), views (0x200 + i) and samplers (0x300 + i).
    private static (BindGroupWriter.Tables Tables, ulong[] Buffers, ulong[] Views, ulong[] Samplers) FakeTables(int count)
    {
        ObjectTable<BufferFactory.Entry> buffers = new();
        ObjectTable<ViewFactory.Entry> views = new();
        ObjectTable<SamplerFactory.Entry> samplers = new();
        ulong[] b = [.. Enumerable.Range(0, Math.Max(count, 2)).Select(i => buffers.Add(new BufferFactory.Entry(new VkBuffer(0x100 + i), default, BackendMemory.DeviceLocal, null)))];
        ulong[] v = [.. Enumerable.Range(0, Math.Max(count, 2)).Select(i => views.Add(new ViewFactory.Entry(new VkImageView(0x200 + i), default)))];
        ulong[] s = [.. Enumerable.Range(0, Math.Max(count, 2)).Select(i => samplers.Add(new SamplerFactory.Entry(new VkSampler(0x300 + i), default)))];
        return (new BindGroupWriter.Tables(buffers, views, samplers), b, v, s);
    }

    // A write's type, its info's handle, offset and range (a buffer) or 0 and its layout as the range (an image), and whether it is a buffer write.
    private static (int, nint, ulong, ulong, bool) Described((VkWriteDescriptorSet Write, VkDescriptorBufferInfo? Buffer, VkDescriptorImageInfo? Image) write) =>
        write.Buffer is { } buffer
            ? ((int)write.Write.DescriptorType, buffer.Buffer.VkHandle, buffer.Offset.Value, buffer.Range.Value, write.Image is null)
            : ((int)write.Write.DescriptorType, write.Image!.Value.ImageView.VkHandle, 0UL, (ulong)write.Image.Value.ImageLayout, false);

    private static (nint, ulong, ulong) Info(VkDescriptorBufferInfo? info) => (info!.Value.Buffer.VkHandle, info.Value.Offset.Value, info.Value.Range.Value);

    private static (nint, nint, int) Info(VkDescriptorImageInfo? info) => (info!.Value.ImageView.VkHandle, info.Value.Sampler.VkHandle, (int)info.Value.ImageLayout);

    // A compute pipeline from the cooked module on the scene's layout. Slang names every entry point it emits "main".
    private static VkPipeline CreatePipeline(Device device, BindingScene scene)
    {
        // Sound: the name is a UTF-8 literal with its NUL, and the create info a local, both valid for the call.
        fixed (byte* entry = "main\0"u8)
        {
            VkComputePipelineCreateInfo info = new()
            {
                Stage = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.ComputeBit, Module = scene.Module, Name = entry },
                Layout = scene.PipelineLayout,
            };
            VkPipeline pipeline = default;
            Assert.Equal(VkResult.Success, device.PInvoke.vkCreateComputePipelines.Invoke(device.Handle, default, 1, &info, null, &pipeline));
            return pipeline;
        }
    }

    // Orders the frame after the previous one's shader work and puts the images in the layouts the writes name
    // (contents discarded), then binds both sets, pushes count 64 and scale 1, and dispatches one group of 64.
    private static void RecordDispatch(Device device, VkCommandBuffer commands, BindingScene scene, VkPipeline pipeline, VkDescriptorSet[] sets)
    {
        VkPipelineStageFlags2 compute = VkPipelineStageFlags2.ComputeShaderBit;
        VkAccessFlags2 storage = VkAccessFlags2.ShaderStorageReadBit | VkAccessFlags2.ShaderStorageWriteBit;
        VkImageMemoryBarrier2* images = stackalloc VkImageMemoryBarrier2[3];
        for (int i = 0; i < 3; i++)
        {
            images[i] = new VkImageMemoryBarrier2
            {
                SrcStageMask = compute,
                SrcAccessMask = i == 2 ? VkAccessFlags2.ShaderStorageWriteBit : VkAccessFlags2.None,
                DstStageMask = compute,
                DstAccessMask = i == 2 ? storage : VkAccessFlags2.ShaderSampledReadBit,
                OldLayout = VkImageLayout.Undefined,
                NewLayout = i == 2 ? VkImageLayout.General : VkImageLayout.ShaderReadOnlyOptimal,
                SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                Image = scene.Image(i),
                SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 },
            };
        }

        VkMemoryBarrier2 memory = new() { SrcStageMask = compute, SrcAccessMask = VkAccessFlags2.ShaderStorageWriteBit, DstStageMask = compute, DstAccessMask = storage };
        VkDependencyInfo dependency = new() { MemoryBarrierCount = 1, MemoryBarriers = &memory, ImageMemoryBarrierCount = 3, ImageMemoryBarriers = images };
        uint* push = stackalloc uint[2];
        push[0] = 64;
        push[1] = BitConverter.SingleToUInt32Bits(1f);

        // Sound: every pointer is to a stack local or a pinned array of this frame; the commands copy what they read.
        fixed (VkDescriptorSet* bound = sets)
        {
            device.PInvoke.vkCmdPipelineBarrier2.Invoke(commands, &dependency);
            device.PInvoke.vkCmdBindPipeline.Invoke(commands, VkPipelineBindPoint.Compute, pipeline);
            device.PInvoke.vkCmdBindDescriptorSets.Invoke(commands, VkPipelineBindPoint.Compute, scene.PipelineLayout, 0, sets.Length, bound, 0, null);
            device.PInvoke.vkCmdPushConstants.Invoke(commands, scene.PipelineLayout, VkShaderStageFlags.ComputeBit, 0, 8, push);
            device.PInvoke.vkCmdDispatch.Invoke(commands, 1, 1, 1);
        }
    }

    // Runs a row on every suitable adapter, checking the instance's validation counts didn't change.
    private void OnEveryGpu(Action<Gpu> body)
    {
        foreach (Gpu gpu in fixture.Gpus)
        {
            (long Errors, long Warnings) counts = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
            body(gpu);
            Assert.True(counts == (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings), $"{gpu.Name}: validation reported {fixture.Instance.ValidationErrors - counts.Errors} errors, {fixture.Instance.ValidationWarnings - counts.Warnings} warnings: {string.Join(" | ", fixture.Sink.Entries.TakeLast(3))}");
        }
    }
}
