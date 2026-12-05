using System;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Tests.Device;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Graphics.Tests.Pipelines;

/// <summary>
/// Creating bind groups through the device, against the fake backend (docs/design/graphics.md sections 1 and 8): the
/// checks against the layout and the live resources, frame groups' lifetime and allocation, and persistent groups'
/// resource tracking. The project turns background garbage collection off, which AllocationMeasurementTests guards, so
/// the allocation count is exact.
/// </summary>
public sealed class BindGroupTests : IDisposable
{
    private const FormatSupport AllSupport = (FormatSupport)511;

    private readonly DeviceFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void FrameGroup_Rules(int framesInFlight)
    {
        GraphicsDevice device = _fixture.Create(_fixture.Options() with { FramesInFlight = framesInFlight });
        FakeBackendDevice backend = _fixture.BackendDevice;
        SamplerHandle sampler = device.CreateSampler(new SamplerDescription()).Value;
        BindGroupLayoutHandle layout = device.CreateBindGroupLayout(SamplerLayout()).Value;
        BindGroupEntry[] entries = [BindGroupEntry.FromSampler(0, sampler)];
        // Frames before, so the group's frame uses the last slot, not slot 0.
        for (int frame = 0; frame < framesInFlight - 1; frame++)
        {
            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList earlier));
            Assert.Equal(FrameStatus.Ready, device.SubmitFrame(earlier));
        }

        // Only in an open frame: outside one it throws before any backend call.
        int callsBefore = backend.Calls.Count;
        InvalidOperationException outside = Assert.Throws<InvalidOperationException>(() => device.CreateBindGroup(FrameGroup(layout, entries)));
        Assert.Contains("CreateBindGroup", outside.Message, StringComparison.Ordinal);
        Assert.Equal(callsBefore, backend.Calls.Count);

        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        BindGroupHandle group = device.CreateBindGroup(FrameGroup(layout, entries) with { DebugName = "ignored" }).Value;
        FakeBackendCall create = backend.Calls[^1];
        Assert.Equal((FakeBackendOperation.CreateBindGroup, framesInFlight - 1), (create.Operation, create.FrameSlot));
        Assert.Equal(create.Id, backend.Objects.GetId(group));
        Assert.DoesNotContain(backend.Calls, call => call.Operation == FakeBackendOperation.SetDebugName && call.Id == create.Id);
        device.ThrowIfBindGroupUnusable(group);
        // Not a leak, not counted, and not destroyable: it is released with its frame.
        int live = device.Statistics.LiveObjects;
        Assert.Equal(2, live);
        ArgumentException destroy = Assert.Throws<ArgumentException>(() => device.Destroy(group));
        Assert.Equal("bindGroup", destroy.ParamName);
        Assert.Contains("frame group", destroy.Message, StringComparison.Ordinal);
        device.ThrowIfBindGroupUnusable(group);

        // Stale once its frame is submitted, before its slot comes round again.
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        Assert.Throws<StaleHandleException>(() => device.ThrowIfBindGroupUnusable(group));
        Assert.Throws<StaleHandleException>(() => device.Destroy(group));
        Assert.Throws<StaleHandleException>(() => backend.Objects.GetId(group));

        // Never sent to Destroy: not as frames reuse its slot, not at WaitIdle, not at Dispose.
        for (int frame = 0; frame < framesInFlight + 1; frame++)
        {
            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList later));
            Assert.Equal(FrameStatus.Ready, device.SubmitFrame(later));
        }

        Assert.True(device.WaitIdle().IsSuccess);
        device.Destroy(layout);
        device.Destroy(sampler);
        device.ThrowIfLeaks();
        device.Dispose();
        Assert.DoesNotContain(backend.Calls, call => call.Operation == FakeBackendOperation.Destroy && call.Id == create.Id);
    }

    [Fact]
    public void FrameGroup_LostDuringItsFrame_RefusedThenStaleAtSubmit()
    {
        GraphicsDevice device = _fixture.Create();
        FakeBackendDevice backend = _fixture.BackendDevice;
        SamplerHandle sampler = device.CreateSampler(new SamplerDescription()).Value;
        BindGroupLayoutHandle layout = device.CreateBindGroupLayout(SamplerLayout()).Value;
        BindGroupEntry[] entries = [BindGroupEntry.FromSampler(0, sampler)];
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        BindGroupHandle group = device.CreateBindGroup(FrameGroup(layout, entries)).Value;
        _fixture.Script.FailNext(FakeBackendOperation.CreateSampler, new EngineError(ErrorKind.Unavailable, "lost", nativeCode: -4));
        _ = device.CreateSampler(new SamplerDescription());
        int callsAfterLoss = backend.Calls.Count;

        Result<BindGroupHandle> refused = device.CreateBindGroup(FrameGroup(layout, entries));

        Assert.Equal((ErrorKind.Unavailable, -4), (refused.Error.Kind, refused.Error.NativeCode));
        Assert.Equal("GraphicsDevice.CreateBindGroup: the device is lost.", refused.Error.Message);
        Assert.Equal(callsAfterLoss, backend.Calls.Count);
        device.ThrowIfBindGroupUnusable(group);
        Assert.Equal(FrameStatus.DeviceLost, device.SubmitFrame(commands));
        Assert.Throws<StaleHandleException>(() => device.ThrowIfBindGroupUnusable(group));
    }

    [Fact]
    public void FrameGroups_ManyInOneFrame_EachUsableThenEachStaleAtSubmit()
    {
        GraphicsDevice device = _fixture.Create();
        SamplerHandle sampler = device.CreateSampler(new SamplerDescription()).Value;
        BindGroupLayoutHandle layout = device.CreateBindGroupLayout(SamplerLayout()).Value;
        BindGroupEntry[] entries = [BindGroupEntry.FromSampler(0, sampler)];
        // Past the tracking list's first 16 and past its first doubling.
        var groups = new BindGroupHandle[40];
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));

        for (int i = 0; i < groups.Length; i++)
        {
            groups[i] = device.CreateBindGroup(FrameGroup(layout, entries)).Value;
        }

        foreach (BindGroupHandle group in groups)
        {
            device.ThrowIfBindGroupUnusable(group);
        }

        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        foreach (BindGroupHandle group in groups)
        {
            Assert.Throws<StaleHandleException>(() => device.ThrowIfBindGroupUnusable(group));
        }

        device.Destroy(layout);
        device.Destroy(sampler);
    }

    [Theory]
    [InlineData("misaligned uniform offset")]
    [InlineData("frame group with no frame open")]
    public void CreateBindGroup_OnLostDevice_MisuseStillThrows(string row)
    {
        GraphicsDevice device = _fixture.Create();
        BufferHandle uniform = device.CreateBuffer(new BufferDescription { Size = 4096, Usage = BufferUsage.Uniform }).Value;
        BindGroupLayoutHandle layout = device.CreateBindGroupLayout(new BindGroupLayoutDescription
        {
            Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Vertex, BindingType.UniformBuffer) },
        }).Value;
        _fixture.Script.FailNext(FakeBackendOperation.CreateSampler, new EngineError(ErrorKind.Unavailable, "lost", nativeCode: -4));
        _ = device.CreateSampler(new SamplerDescription());
        Assert.True(device.IsLost);
        int callsAfterLoss = _fixture.BackendDevice.Calls.Count;
        bool misaligned = row == "misaligned uniform offset";
        BindGroupEntry[] entries = [BindGroupEntry.FromBuffer(0, new BufferBinding(uniform, misaligned ? 16 : 0, 16))];
        BindGroupLifetime lifetime = misaligned ? BindGroupLifetime.Persistent : BindGroupLifetime.Frame;

        Exception thrown = Assert.ThrowsAny<Exception>(() => device.CreateBindGroup(new BindGroupDescription { Layout = layout, Entries = entries, Lifetime = lifetime }));

        Assert.IsType(misaligned ? typeof(ArgumentException) : typeof(InvalidOperationException), thrown);
        Assert.Equal(callsAfterLoss, _fixture.BackendDevice.Calls.Count);
    }

    [Fact]
    public void FrameGroup_DoesNotAllocate()
    {
        _fixture.Script.RecordCalls = false;
        GraphicsDevice device = _fixture.Create();
        BufferHandle uniforms = device.CreateBuffer(new BufferDescription { Size = 1024, Usage = BufferUsage.Uniform }).Value;
        TextureHandle texture = device.CreateTexture(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = 4, Height = 4, Usage = TextureUsage.Sampled }).Value;
        SamplerHandle sampler = device.CreateSampler(new SamplerDescription()).Value;
        BindGroupLayoutHandle layout = device.CreateBindGroupLayout(new BindGroupLayoutDescription
        {
            Entries = new BindGroupLayoutEntry[]
            {
                new(0, ShaderStages.Vertex, BindingType.UniformBuffer),
                new(1, ShaderStages.Fragment, BindingType.SampledTexture),
                new(2, ShaderStages.Fragment, BindingType.Sampler),
                new(3, ShaderStages.Vertex, BindingType.UniformBuffer),
            },
        }).Value;
        var entries = new BindGroupEntry[4];
        entries[0] = BindGroupEntry.FromBuffer(0, new BufferBinding(uniforms, 256, 256));
        entries[1] = BindGroupEntry.FromTexture(1, device.GetDefaultView(texture));
        entries[2] = BindGroupEntry.FromSampler(2, sampler);
        Assert.Equal(0, RunFrames(device, layout, entries, 8, expectLost: false));

        long before = GC.GetAllocatedBytesForCurrentThread();
        int steadyMismatches = RunFrames(device, layout, entries, 1000, expectLost: false);
        long steady = GC.GetAllocatedBytesForCurrentThread() - before;

        // A lost device refuses frame groups without allocating too.
        _fixture.Script.FailNext(FakeBackendOperation.CreateSampler, new EngineError(ErrorKind.Unavailable, "lost", nativeCode: -4));
        _ = device.CreateSampler(new SamplerDescription());
        Assert.Equal(0, RunFrames(device, layout, entries, 2, expectLost: true));
        before = GC.GetAllocatedBytesForCurrentThread();
        int lostMismatches = RunFrames(device, layout, entries, 100, expectLost: true);
        long lost = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal((0, 0), (steadyMismatches, lostMismatches));
        Assert.Equal((0L, 0L), (steady, lost));

        // Each frame allocates a transient (unless lost) and creates 4 frame groups; returns how many calls didn't do what
        // the phase expects, so nothing in the measured window asserts.
        static int RunFrames(GraphicsDevice device, BindGroupLayoutHandle layout, BindGroupEntry[] entries, int frames, bool expectLost)
        {
            int mismatches = 0;
            for (int frame = 0; frame < frames; frame++)
            {
                _ = device.BeginFrame(out CommandList commands);
                if (expectLost)
                {
                    entries[3] = BindGroupEntry.FromBuffer(3, entries[0].Buffer with { Offset = 512 });
                }
                else
                {
                    mismatches += commands.AllocateTransient(64, TransientUsage.Uniform, out TransientAllocation allocation).IsSuccess ? 0 : 1;
                    entries[3] = BindGroupEntry.FromTransient(3, allocation, 64);
                }

                for (int i = 0; i < 4; i++)
                {
                    Result<BindGroupHandle> group = device.CreateBindGroup(new BindGroupDescription { Layout = layout, Entries = entries, Lifetime = BindGroupLifetime.Frame });
                    mismatches += group.IsFailure == expectLost ? 0 : 1;
                }

                _ = device.SubmitFrame(commands);
            }

            return mismatches;
        }
    }

    public static TheoryData<string> DestroyedResources() => ["Buffer", "TextureView", "Sampler", "Texture"];

    [Theory]
    [MemberData(nameof(DestroyedResources))]
    public void PersistentGroup_TracksDestroyedResource(string destroyed)
    {
        GraphicsDevice device = _fixture.Create();
        BufferHandle buffer = device.CreateBuffer(new BufferDescription { Size = 256, Usage = BufferUsage.Uniform, DebugName = "Constants" }).Value;
        TextureHandle texture = device.CreateTexture(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = 4, Height = 4, Usage = TextureUsage.Sampled, DebugName = "Atlas" }).Value;
        TextureViewHandle view = device.CreateTextureView(new TextureViewDescription { Texture = texture, DebugName = "Atlas mip 0" }).Value;
        SamplerHandle sampler = device.CreateSampler(new SamplerDescription { DebugName = "Linear" }).Value;
        BindGroupLayoutHandle layout = device.CreateBindGroupLayout(new BindGroupLayoutDescription
        {
            Entries = new BindGroupLayoutEntry[]
            {
                new(0, ShaderStages.Vertex, BindingType.UniformBuffer),
                new(1, ShaderStages.Fragment, BindingType.SampledTexture),
                new(2, ShaderStages.Fragment, BindingType.Sampler),
            },
        }).Value;
        BindGroupHandle group = device.CreateBindGroup(new BindGroupDescription
        {
            Layout = layout,
            Entries = [BindGroupEntry.FromBuffer(0, new BufferBinding(buffer)), BindGroupEntry.FromTexture(1, view), BindGroupEntry.FromSampler(2, sampler)],
            DebugName = "Material",
        }).Value;
        device.ThrowIfBindGroupUnusable(group);
        device.Destroy(layout);
        device.ThrowIfBindGroupUnusable(group);

        string expected;
        switch (destroyed)
        {
            case "Buffer":
                device.Destroy(buffer);
                // A new buffer takes the freed slot under a new generation; the group still sees its own as gone.
                buffer = device.CreateBuffer(new BufferDescription { Size = 256, Usage = BufferUsage.Uniform }).Value;
                expected = "binding 0 element 0 references Buffer Handle(0:1) 'Constants'";
                break;
            case "TextureView":
                device.Destroy(view);
                view = device.CreateTextureView(new TextureViewDescription { Texture = texture }).Value;
                expected = "binding 1 element 0 references TextureView Handle(1:1) 'Atlas mip 0'";
                break;
            case "Sampler":
                device.Destroy(sampler);
                sampler = device.CreateSampler(new SamplerDescription()).Value;
                expected = "binding 2 element 0 references Sampler Handle(0:1) 'Linear'";
                break;
            default:
                // Destroying the texture destroys its views with it.
                device.Destroy(texture);
                texture = default;
                expected = "binding 1 element 0 references TextureView Handle(1:1) 'Atlas mip 0'";
                break;
        }

        StaleHandleException stale = Assert.Throws<StaleHandleException>(() => device.ThrowIfBindGroupUnusable(group));

        Assert.StartsWith("BindGroup 'Material': ", stale.Message, StringComparison.Ordinal);
        Assert.Contains(expected, stale.Message, StringComparison.Ordinal);
        device.Destroy(group);
        device.Destroy(buffer);
        device.Destroy(sampler);
        if (!texture.IsNull)
        {
            device.Destroy(texture);
        }

        device.ThrowIfLeaks();
    }

    [Fact]
    public void ThrowIfBindGroupUnusable_NullOrDestroyedGroup_Throws()
    {
        GraphicsDevice device = _fixture.Create();
        SamplerHandle sampler = device.CreateSampler(new SamplerDescription()).Value;
        BindGroupLayoutHandle layout = device.CreateBindGroupLayout(SamplerLayout()).Value;
        BindGroupHandle group = device.CreateBindGroup(new BindGroupDescription { Layout = layout, Entries = [BindGroupEntry.FromSampler(0, sampler)] }).Value;
        device.Destroy(group);

        Assert.Equal("bindGroup", Assert.Throws<ArgumentException>(() => device.ThrowIfBindGroupUnusable(default)).ParamName);
        Assert.Throws<StaleHandleException>(() => device.ThrowIfBindGroupUnusable(group));
        device.Destroy(layout);
        device.Destroy(sampler);
    }

    public static TheoryData<string, Type?, string?> Rules() => new()
    {
        // Row, the exception (null: created), and a part of its message.
        { "valid", null, null },
        { "array fully filled in another order", null, null },
        { "range ends at the buffer's end", null, null },
        { "size 0 binds to the end", null, null },
        { "binding not in the layout", typeof(ArgumentException), "Entries[0] names binding 9, which the layout doesn't have" },
        { "texture entry for a uniform binding", typeof(ArgumentException), "is a Texture entry, but binding 0 is a UniformBuffer" },
        { "buffer entry for a sampler binding", typeof(ArgumentException), "is a Buffer entry, but binding 3 is a Sampler" },
        { "sampler entry for a sampled texture binding", typeof(ArgumentException), "is a Sampler entry, but binding 1 is a SampledTexture" },
        { "uniform buffer without Uniform usage", typeof(ArgumentException), "binds a buffer without Uniform usage (it has Storage) to a UniformBuffer binding" },
        { "storage buffer without Storage usage", typeof(ArgumentException), "binds a buffer without Storage usage (it has Uniform) to a StorageBuffer binding" },
        { "read-only storage buffer without Storage usage", typeof(ArgumentException), "to a ReadOnlyStorageBuffer binding" },
        { "sampled texture without Sampled usage", typeof(ArgumentException), "without Sampled usage (it has Storage) to a SampledTexture binding" },
        { "storage texture without Storage usage", typeof(ArgumentException), "without Storage usage (it has Sampled) to a StorageTexture binding" },
        { "element beyond the count", typeof(ArgumentOutOfRangeException), "element 2 is beyond binding 1's count of 2" },
        { "range past the buffer", typeof(ArgumentOutOfRangeException), "range at offset 3840, size 512 isn't inside its 4096-byte buffer" },
        { "offset at the buffer's end", typeof(ArgumentOutOfRangeException), "range at offset 4096, size 0" },
        { "negative offset", typeof(ArgumentOutOfRangeException), "range at offset -256" },
        { "negative size", typeof(ArgumentOutOfRangeException), "size -1" },
        { "last array element left empty", typeof(ArgumentException), "leave binding 1 element 1 (SampledTexture) empty" },
        { "first binding left empty", typeof(ArgumentException), "leave binding 0 element 0 (UniformBuffer) empty" },
        { "transient allocation in a persistent group", typeof(ArgumentException), "is a transient allocation, which only a Frame group of its frame may hold" },
        { "destroyed buffer", typeof(StaleHandleException), null },
        { "destroyed view", typeof(StaleHandleException), null },
        { "destroyed sampler", typeof(StaleHandleException), null },
        { "null layout", typeof(ArgumentException), null },
        { "destroyed layout", typeof(StaleHandleException), null },
        { "lifetime out of range", typeof(ArgumentOutOfRangeException), "BindGroupLifetime" },
        { "same binding and element twice", typeof(ArgumentException), "must not repeat a binding and array element" },
        { "empty entry after valid ones", typeof(ArgumentException), null },
    };

    [Theory]
    [MemberData(nameof(Rules))]
    public void BindGroupRules_Table(string row, Type? expected, string? message)
    {
        _fixture.Script.FormatSupport = static _ => AllSupport;
        // Over the counting decorator, which sees a CreateBindGroup call even when the fake's own checks reject it.
        var counting = new CountingBackend(_fixture.Backend);
        GraphicsDevice device = _fixture.Create(counting);
        CountingBackendDevice counted = counting.LastDevice!;
        FakeBackendDevice backend = _fixture.BackendDevice;
        Handle destroyed = default;
        BufferHandle uniform = device.CreateBuffer(new BufferDescription { Size = 4096, Usage = BufferUsage.Uniform }).Value;
        BufferHandle storage = device.CreateBuffer(new BufferDescription { Size = 4096, Usage = BufferUsage.Storage }).Value;
        TextureViewHandle sampled = device.CreateTextureView(new TextureViewDescription { Texture = device.CreateTexture(Texture(TextureUsage.Sampled)).Value }).Value;
        TextureViewHandle storageView = device.GetDefaultView(device.CreateTexture(Texture(TextureUsage.Storage)).Value);
        SamplerHandle sampler = device.CreateSampler(new SamplerDescription()).Value;
        BindGroupLayoutHandle layout = device.CreateBindGroupLayout(new BindGroupLayoutDescription
        {
            Entries = new BindGroupLayoutEntry[]
            {
                new(0, ShaderStages.Vertex, BindingType.UniformBuffer),
                new(1, ShaderStages.Fragment, BindingType.SampledTexture, Count: 2),
                new(3, ShaderStages.Fragment, BindingType.Sampler),
                new(4, ShaderStages.Compute, BindingType.StorageBuffer),
                new(5, ShaderStages.Compute, BindingType.ReadOnlyStorageBuffer),
                new(6, ShaderStages.Compute, BindingType.StorageTexture),
            },
        }).Value;
        BindGroupEntry[] valid =
        [
            BindGroupEntry.FromBuffer(0, new BufferBinding(uniform, 256, 256)),
            BindGroupEntry.FromTexture(1, sampled),
            BindGroupEntry.FromTexture(1, sampled, arrayElement: 1),
            BindGroupEntry.FromSampler(3, sampler),
            BindGroupEntry.FromBuffer(4, new BufferBinding(storage)),
            BindGroupEntry.FromBuffer(5, new BufferBinding(storage, 512, 16)),
            BindGroupEntry.FromTexture(6, storageView),
        ];
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        Assert.True(commands.AllocateTransient(64, TransientUsage.Uniform, out TransientAllocation transient).IsSuccess);
        var transientEntry = BindGroupEntry.FromTransient(0, transient, 64);
        BindGroupLayoutHandle groupLayout = layout;
        BindGroupLifetime lifetime = BindGroupLifetime.Persistent;
        BindGroupEntry[] entries = row switch
        {
            "array fully filled in another order" => [valid[2], valid[6], valid[0], valid[5], valid[1], valid[4], valid[3]],
            "range ends at the buffer's end" => Replace(0, BindGroupEntry.FromBuffer(0, new BufferBinding(uniform, 3840, 256))),
            "size 0 binds to the end" => Replace(0, BindGroupEntry.FromBuffer(0, new BufferBinding(uniform, 3840))),
            "binding not in the layout" => [BindGroupEntry.FromSampler(9, sampler), .. valid[1..]],
            "texture entry for a uniform binding" => Replace(0, BindGroupEntry.FromTexture(0, sampled)),
            "buffer entry for a sampler binding" => Replace(3, BindGroupEntry.FromBuffer(3, new BufferBinding(uniform))),
            "sampler entry for a sampled texture binding" => Replace(1, BindGroupEntry.FromSampler(1, sampler)),
            "uniform buffer without Uniform usage" => Replace(0, BindGroupEntry.FromBuffer(0, new BufferBinding(storage))),
            "storage buffer without Storage usage" => Replace(4, BindGroupEntry.FromBuffer(4, new BufferBinding(uniform))),
            "read-only storage buffer without Storage usage" => Replace(5, BindGroupEntry.FromBuffer(5, new BufferBinding(uniform))),
            "sampled texture without Sampled usage" => Replace(1, BindGroupEntry.FromTexture(1, storageView)),
            "storage texture without Storage usage" => Replace(6, BindGroupEntry.FromTexture(6, sampled)),
            "element beyond the count" => Replace(2, BindGroupEntry.FromTexture(1, sampled, arrayElement: 2)),
            "range past the buffer" => Replace(0, BindGroupEntry.FromBuffer(0, new BufferBinding(uniform, 3840, 512))),
            "offset at the buffer's end" => Replace(0, BindGroupEntry.FromBuffer(0, new BufferBinding(uniform, 4096))),
            "negative offset" => Replace(0, BindGroupEntry.FromBuffer(0, new BufferBinding(uniform, -256, 16))),
            "negative size" => Replace(0, BindGroupEntry.FromBuffer(0, new BufferBinding(uniform, 0, -1))),
            "last array element left empty" => [.. valid.Where((_, i) => i != 2)],
            "first binding left empty" => valid[1..],
            "transient allocation in a persistent group" => Replace(0, transientEntry),
            "destroyed buffer" => Destroyed(storage.Value, () => device.Destroy(storage)),
            "destroyed view" => Destroyed(sampled.Value, () => device.Destroy(sampled)),
            "destroyed sampler" => Destroyed(sampler.Value, () => device.Destroy(sampler)),
            "empty entry after valid ones" => [.. valid, default],
            "same binding and element twice" => [.. valid, valid[3]],
            _ => valid,
        };
        groupLayout = row switch
        {
            "null layout" => default,
            "destroyed layout" => DestroyedLayout(),
            _ => layout,
        };
        lifetime = row == "lifetime out of range" ? (BindGroupLifetime)2 : lifetime;
        int callsBefore = counted.CreateBindGroupCalls;
        int liveBefore = backend.LiveObjectCount;

        BindGroupHandle created = default;
        Exception? thrown = Record.Exception(() => created = device.CreateBindGroup(new BindGroupDescription { Layout = groupLayout, Entries = entries, Lifetime = lifetime, DebugName = "Rows" }).Value);

        if (expected is null)
        {
            Assert.Null(thrown);
            device.ThrowIfBindGroupUnusable(created);
        }
        else
        {
            Assert.NotNull(thrown);
            Assert.IsType(expected, thrown);
            if (message is not null)
            {
                Assert.Contains(message, thrown.Message, StringComparison.Ordinal);
                Assert.Contains("debug name 'Rows'", thrown.Message, StringComparison.Ordinal);
            }

            if (thrown is ArgumentException argument)
            {
                Assert.Equal("description", argument.ParamName);
            }

            if (thrown is StaleHandleException stale)
            {
                Assert.Equal(destroyed, stale.Handle);
            }

            // Refused by the device: nothing reached the backend's CreateBindGroup.
            Assert.Equal(callsBefore, counted.CreateBindGroupCalls);
            Assert.Equal(liveBefore, backend.LiveObjectCount);
        }

        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        BindGroupEntry[] Replace(int index, BindGroupEntry entry)
        {
            BindGroupEntry[] copy = [.. valid];
            copy[index] = entry;
            return copy;
        }

        BindGroupEntry[] Destroyed(Handle handle, Action destroy)
        {
            destroy();
            destroyed = handle;
            return valid;
        }

        BindGroupLayoutHandle DestroyedLayout()
        {
            BindGroupLayoutHandle dead = device.CreateBindGroupLayout(SamplerLayout()).Value;
            device.Destroy(dead);
            destroyed = dead.Value;
            return dead;
        }
    }

    private static TextureDescription Texture(TextureUsage usage) =>
        new() { Format = TextureFormat.Rgba8Unorm, Width = 4, Height = 4, Usage = usage };

    private static BindGroupLayoutDescription SamplerLayout() =>
        new() { Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Fragment, BindingType.Sampler) } };

    private static BindGroupDescription FrameGroup(BindGroupLayoutHandle layout, BindGroupEntry[] entries) =>
        new() { Layout = layout, Entries = entries, Lifetime = BindGroupLifetime.Frame };
}
