using System;
using System.Numerics;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Conformance.FrameGraph;
using BrutalEngine.Graphics.Conformance.Passes;
using BrutalEngine.Graphics.Conformance.Uploads;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.BindGroups;

/// <summary>
/// The Bind groups category (docs/design/graphics.md section 15, section 8 for the rules): persistent and frame
/// lifetimes, layout mismatch, stale-resource binding and offset alignment, each through sample.slang (a sampled texture,
/// a sampler and a uniform block the fragment reads) or compute.slang (a storage buffer the dispatch writes), so every
/// binding the GPU is given is really read or written.
/// </summary>
[Trait("Category", "Gpu")]
public sealed class BindGroupTests
{
    private static readonly int[] _white = [255, 255, 255, 255];
    private static readonly int[] _gray = [51, 102, 153, 255];

    // One persistent group used in two frames: its texture is rewritten between them, and each frame's sample shows the
    // texture's content at that frame, so the group binds the resource, not a copy of it.
    [Fact]
    public void Persistent_BindsItsResourcesInEveryFrame() => ConformanceFixture.Run(fixture =>
    {
        using var kit = new FrameKit(fixture.Device);
        TextureHandle texture = kit.Texture(TextureUsage.CopyDestination | TextureUsage.Sampled, "material");
        BindGroupHandle group = kit.SampleGroup(texture, new BufferBinding(kit.IdentityTint), "persistent");
        BufferHandle readback = kit.Readback(2);
        byte[] first = FrameKit.Quadrants(_white, _gray, _gray, _white);
        byte[] second = FrameKit.Quadrants(_gray, _white, _white, _gray);

        for (int frame = 0; frame < 2; frame++)
        {
            UploadKit.Succeeded(fixture.Device.WriteTexture(new TextureWrite { Target = new TextureLocation(texture), Region = new TextureRegion(0, 0, FrameKit.Extent, FrameKit.Extent) }, frame == 0 ? first : second));
            Assert.Equal(FrameStatus.Ready, fixture.Device.BeginFrame(out CommandList commands));
            kit.Sample(commands, group);
            kit.CopyTarget(commands, readback, frame);
            Assert.Equal(FrameStatus.Ready, fixture.Device.SubmitFrame(commands));
        }

        byte[][] images = kit.ReadImages(readback, 2);
        FrameKit.AssertQuadrants(images[0], _white, _gray, _gray, _white);
        FrameKit.AssertQuadrants(images[1], _gray, _white, _white, _gray);
    });

    // A frame group binding a transient uniform allocation (its tint) samples like a persistent one in its frame; in the
    // next frame it is stale. Creating one with no frame open, or a persistent group over a transient allocation, throws.
    [Fact]
    public void Frame_ValidOnlyInItsFrame() => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice device = fixture.Device;
        using var kit = new FrameKit(device);
        TextureHandle texture = kit.Texture(TextureUsage.CopyDestination | TextureUsage.Sampled, "white");
        UploadKit.Succeeded(device.WriteTexture(new TextureWrite { Target = new TextureLocation(texture), Region = new TextureRegion(0, 0, FrameKit.Extent, FrameKit.Extent) }, FrameKit.Quadrants(_white, _white, _white, _white)));
        var tint = new Tint(new Vector4(0.2f, 0.4f, 0.6f, 1), new Vector4(0.2f, 0, 0, 0));
        BufferHandle readback = kit.Readback();
        TextureViewHandle view = device.GetDefaultView(texture);
        var textureEntry = BindGroupEntry.FromTexture(0, view);
        var samplerEntry = BindGroupEntry.FromSampler(1, kit.Sampler);

        InvalidOperationException closed = Assert.Throws<InvalidOperationException>(() => device.CreateBindGroup(new BindGroupDescription
        {
            Layout = kit.SampleLayout,
            Entries = [textureEntry, samplerEntry, BindGroupEntry.FromBuffer(2, new BufferBinding(kit.IdentityTint))],
            Lifetime = BindGroupLifetime.Frame,
        }));
        Assert.Contains("a Frame group needs an open frame", closed.Message, StringComparison.Ordinal);
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        UploadKit.Succeeded(commands.AllocateTransient(Tint.Size, TransientUsage.Uniform, out TransientAllocation allocation));
        tint.ToBytes().CopyTo(allocation.Data);
        var transientEntry = BindGroupEntry.FromTransient(2, allocation, Tint.Size);
        ArgumentException persistent = Assert.Throws<ArgumentException>(() => device.CreateBindGroup(new BindGroupDescription { Layout = kit.SampleLayout, Entries = [textureEntry, samplerEntry, transientEntry], DebugName = "persistent over transient" }));
        Assert.Contains("persistent over transient", persistent.Message, StringComparison.Ordinal);
        BindGroupHandle group = PassKit.Created(device.CreateBindGroup(new BindGroupDescription { Layout = kit.SampleLayout, Entries = [textureEntry, samplerEntry, transientEntry], Lifetime = BindGroupLifetime.Frame }));
        kit.Sample(commands, group);
        kit.CopyTarget(commands, readback);
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out commands));
        RenderPassEncoder pass = kit.BeginSample(commands);
        Assert.Equal(group.Value, Assert.Throws<StaleHandleException>(() => pass.SetBindGroup(0, group)).Handle);
        pass.End();
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        PassKit.AssertPixel(kit.ReadImages(readback)[0], 32, 32, tint.Apply(_white));
    });

    // A group from another layout with the same entries doesn't match the pipeline's layout at SetBindGroup, and nor does
    // an index past it; each refusal records nothing, so the matching group then binds and the draw samples through it.
    // At creation, an entry of the wrong kind for its binding and a missing binding are refused, naming the group.
    [Fact]
    public void LayoutMismatch_IsRefused() => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice device = fixture.Device;
        using var kit = new FrameKit(device);
        TextureHandle texture = kit.Texture(TextureUsage.CopyDestination | TextureUsage.Sampled, "gray");
        UploadKit.Succeeded(device.WriteTexture(new TextureWrite { Target = new TextureLocation(texture), Region = new TextureRegion(0, 0, FrameKit.Extent, FrameKit.Extent) }, FrameKit.Quadrants(_gray, _gray, _gray, _gray)));
        BindGroupHandle matching = kit.SampleGroup(texture, new BufferBinding(kit.IdentityTint));
        BindGroupLayoutHandle twin = FrameKit.CreateSampleLayout(device, "twin layout");
        TextureViewHandle view = device.GetDefaultView(texture);
        BindGroupHandle foreign = PassKit.Created(device.CreateBindGroup(new BindGroupDescription
        {
            Layout = twin,
            Entries = [BindGroupEntry.FromTexture(0, view), BindGroupEntry.FromSampler(1, kit.Sampler), BindGroupEntry.FromBuffer(2, new BufferBinding(kit.IdentityTint))],
            DebugName = "twin group",
        }));
        BufferHandle readback = kit.Readback();

        ArgumentException wrongKind = Assert.Throws<ArgumentException>(() => device.CreateBindGroup(new BindGroupDescription
        {
            Layout = kit.SampleLayout,
            Entries = [BindGroupEntry.FromTexture(0, view), BindGroupEntry.FromSampler(1, kit.Sampler), BindGroupEntry.FromSampler(2, kit.Sampler)],
            DebugName = "sampler at a uniform",
        }));
        Assert.Contains("sampler at a uniform", wrongKind.Message, StringComparison.Ordinal);
        ArgumentException missing = Assert.Throws<ArgumentException>(() => device.CreateBindGroup(new BindGroupDescription
        {
            Layout = kit.SampleLayout,
            Entries = [BindGroupEntry.FromTexture(0, view), BindGroupEntry.FromSampler(1, kit.Sampler)],
            DebugName = "no uniform",
        }));
        Assert.Contains("no uniform", missing.Message, StringComparison.Ordinal);

        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        RenderPassEncoder pass = kit.BeginSample(commands);
        InvalidOperationException twinRefused = Assert.Throws<InvalidOperationException>(() => pass.SetBindGroup(0, foreign));
        Assert.Contains("bind group 'twin group' wasn't created from the bind group layout the pipeline layout has at index 0 (it has 1 group(s))", twinRefused.Message, StringComparison.Ordinal);
        InvalidOperationException pastRefused = Assert.Throws<InvalidOperationException>(() => pass.SetBindGroup(1, matching));
        Assert.Contains("bind group 'sample group' wasn't created from the bind group layout the pipeline layout has at index 1 (it has 1 group(s))", pastRefused.Message, StringComparison.Ordinal);
        pass.SetBindGroup(0, matching);
        pass.Draw(new DrawArguments(6));
        pass.End();
        kit.CopyTarget(commands, readback);
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        PassKit.AssertPixel(kit.ReadImages(readback)[0], 32, 32, _gray);
        device.Destroy(foreign);
        device.Destroy(twin);
    });

    // A persistent group whose uniform buffer (binding 2, after the texture and sampler entries, which stay live) is
    // destroyed can't be bound any more, and the message names the buffer; nothing is recorded, so the pass ends and the
    // frame submits clean. A new group over the destroyed buffer is refused naming its handle.
    [Fact]
    public void StaleResource_IsRefused() => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice device = fixture.Device;
        using var kit = new FrameKit(device);
        TextureHandle texture = kit.Texture(TextureUsage.CopyDestination | TextureUsage.Sampled, "gray");
        BufferHandle tint = UploadKit.CreateBuffer(device, Tint.Size, BufferUsage.Uniform | BufferUsage.CopyDestination, "doomed tint");
        TextureViewHandle view = device.GetDefaultView(texture);
        BindGroupHandle group = PassKit.Created(device.CreateBindGroup(new BindGroupDescription
        {
            Layout = kit.SampleLayout,
            Entries = [BindGroupEntry.FromTexture(0, view), BindGroupEntry.FromSampler(1, kit.Sampler), BindGroupEntry.FromBuffer(2, new BufferBinding(tint))],
            DebugName = "stale group",
        }));
        device.Destroy(tint);

        StaleHandleException created = Assert.Throws<StaleHandleException>(() => device.CreateBindGroup(new BindGroupDescription
        {
            Layout = kit.SampleLayout,
            Entries = [BindGroupEntry.FromTexture(0, view), BindGroupEntry.FromSampler(1, kit.Sampler), BindGroupEntry.FromBuffer(2, new BufferBinding(tint))],
        }));
        Assert.Equal(tint.Value, created.Handle);
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        RenderPassEncoder pass = kit.BeginSample(commands);
        StaleHandleException bound = Assert.Throws<StaleHandleException>(() => pass.SetBindGroup(0, group));
        Assert.Contains("doomed tint", bound.Message, StringComparison.Ordinal);
        pass.End();
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        device.Destroy(group);
    });

    // Uniform: a buffer holding the identity block at 0 and a tint at the first aligned offset at or past 32 bytes;
    // binding that offset draws with the tint. Storage: a dispatch's output bound at the first aligned offset at or past
    // 16 bytes lands there, the bytes before it stay zero. An offset of half the alignment is refused for each kind (on a
    // device whose alignment is 1, every offset is aligned: accepted).
    [Fact]
    public void OffsetAlignment_IsHonouredAndChecked() => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice device = fixture.Device;
        using var kit = new FrameKit(device);
        GraphicsLimits limits = device.Capabilities.Limits;
        long uniformOffset = AlignUp(Tint.Size, limits.MinUniformBufferOffsetAlignment);
        long storageOffset = AlignUp(16, limits.MinStorageBufferOffsetAlignment);
        const int StorageBytes = FrameKit.ComputeWords * 4;
        var tint = new Tint(new Vector4(0.5f, 0.25f, 1, 1), new Vector4(0, 0.2f, 0, 0));
        TextureHandle texture = kit.Texture(TextureUsage.CopyDestination | TextureUsage.Sampled, "white");
        UploadKit.Succeeded(device.WriteTexture(new TextureWrite { Target = new TextureLocation(texture), Region = new TextureRegion(0, 0, FrameKit.Extent, FrameKit.Extent) }, FrameKit.Quadrants(_white, _white, _white, _white)));
        BufferHandle uniform = kit.Buffer(uniformOffset + Tint.Size, BufferUsage.Uniform | BufferUsage.CopyDestination, "tints");
        UploadKit.Succeeded(device.WriteBuffer(uniform, 0, Tint.Identity.ToBytes()));
        UploadKit.Succeeded(device.WriteBuffer(uniform, uniformOffset, tint.ToBytes()));
        BufferHandle storage = kit.Buffer(storageOffset + StorageBytes, BufferUsage.Storage | BufferUsage.CopySource | BufferUsage.CopyDestination, "offset storage");
        UploadKit.Succeeded(device.WriteBuffer(storage, 0, new byte[storageOffset + StorageBytes]));
        BindGroupHandle sampled = kit.SampleGroup(texture, new BufferBinding(uniform, uniformOffset, Tint.Size));
        BindGroupHandle written = kit.StorageGroup(new BufferBinding(storage, storageOffset, StorageBytes));
        BufferHandle readback = kit.Readback(2);

        AssertMisalignedRefused(limits.MinUniformBufferOffsetAlignment, nameof(GraphicsLimits.MinUniformBufferOffsetAlignment), offset => kit.SampleGroup(texture, new BufferBinding(uniform, offset, Tint.Size), "misaligned uniform"));
        AssertMisalignedRefused(limits.MinStorageBufferOffsetAlignment, nameof(GraphicsLimits.MinStorageBufferOffsetAlignment), offset => kit.StorageGroup(new BufferBinding(storage, offset, StorageBytes)));
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        kit.Sample(commands, sampled);
        kit.CopyTarget(commands, readback);
        kit.Dispatch(commands, written, 4, 3, 2);
        commands.CopyBufferToBuffer(new BufferCopy { Source = storage, Destination = readback, DestinationOffset = FrameKit.ImageBytes, Size = storageOffset + StorageBytes });
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        byte[] read = UploadKit.Read(device, readback, 2 * FrameKit.ImageBytes);
        PassKit.AssertPixel(kit.ReadImages(readback)[0], 32, 32, tint.Apply(_white));
        ReadOnlySpan<byte> copied = read.AsSpan(FrameKit.ImageBytes, (int)storageOffset + StorageBytes);
        Assert.True(copied[..(int)storageOffset].IndexOfAnyExcept((byte)0) < 0, "the bytes before the storage offset were written");
        Assert.Equal(FrameKit.ExpectedGroups(4, 3, 2), MemoryMarshal.Cast<byte, uint>(copied[(int)storageOffset..]).ToArray());
    });

    // The first multiple of `alignment` at or past `minimum`.
    private static long AlignUp(long minimum, long alignment) => (minimum + alignment - 1) / alignment * alignment;

    // Creates a group at half the alignment (inside the buffer, so the range check passes), which must throw
    // ArgumentException naming the limit; an alignment of 1 makes every offset aligned, so the group is created.
    private static void AssertMisalignedRefused(long alignment, string limit, Func<long, BindGroupHandle> create)
    {
        long offset = Math.Max(1, alignment / 2);
        if (alignment > 1)
        {
            ArgumentException refused = Assert.Throws<ArgumentException>(() => create(offset));
            Assert.Contains($"isn't a multiple of the device's {limit} ({alignment})", refused.Message, StringComparison.Ordinal);
        }
        else
        {
            _ = create(offset);
        }
    }
}
