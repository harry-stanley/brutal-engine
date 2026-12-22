using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Rendering2D.Internal.Rendering;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Rendering;

/// <summary>
/// The sprite objects on the fake backend: what is made, in which order, and what a failure, Dispose or a device loss
/// leaves. Losing a real device can't be forced from here, so the recovery rows run on the fake only. The expected values
/// are the design note's (docs/design/rendering2d.md, sections 4 and 10).
/// </summary>
public sealed class SpriteGpuObjectsTests
{
    // What the backend is asked for, in order: the texture's default view and the staging buffer of its one texel come
    // from the device itself.
    private static readonly Type[] _creations =
    [
        typeof(ShaderModuleDescription), typeof(ShaderModuleDescription),
        typeof(BindGroupLayoutDescription), typeof(PipelineLayoutDescription),
        typeof(SamplerDescription), typeof(SamplerDescription),
        typeof(TextureDescription), typeof(TextureViewDescription), typeof(BufferDescription),
        typeof(GraphicsPipelineDescription), typeof(GraphicsPipelineDescription), typeof(GraphicsPipelineDescription), typeof(GraphicsPipelineDescription),
    ];

    /// <summary>Each creation, by its index above.</summary>
    public static TheoryData<int> Steps => [.. Enumerable.Range(0, 13)];

    [Fact]
    public void Create_MakesObjectsInOrder()
    {
        using RendererRig rig = new();

        using SpriteGpuObjects objects = SpriteGpuObjects.Create(rig.Device).Value;

        RecordingBackend made = rig.Recorder;
        Assert.Equal(_creations, made.Created.Select(description => description.GetType()));

        // SPIR-V's execution models (SPIR-V specification, 3.3): Vertex 0, Fragment 4.
        Assert.All(made.All<ShaderModuleDescription>(), module => Assert.Equal(ShaderCodeFormat.SpirV, Assert.Single(module.Code.ToArray()).Format));
        Assert.Equal([0u, 4u], made.ShaderCodes.Select(code => Instructions(code, 15).Single()[1]));

        BindGroupLayoutDescription group = Assert.Single(made.All<BindGroupLayoutDescription>());
        Assert.Equal(
            [new BindGroupLayoutEntry(0, ShaderStages.Fragment, BindingType.SampledTexture, 1), new BindGroupLayoutEntry(1, ShaderStages.Fragment, BindingType.Sampler, 1)],
            group.Entries.ToArray());
        PipelineLayoutDescription layout = Assert.Single(made.All<PipelineLayoutDescription>());
        Assert.Equal([objects.BindGroupLayout], layout.BindGroupLayouts.ToArray());
        Assert.Equal(new PushConstantRange(ShaderStages.Vertex | ShaderStages.Fragment, 64), layout.PushConstants);

        SamplerDescription sampler = new() { AddressU = AddressMode.ClampToEdge, AddressV = AddressMode.ClampToEdge };
        Assert.Equal(
            [
                sampler with { MinFilter = Filter.Nearest, MagFilter = Filter.Nearest, DebugName = "Rendering2D nearest sampler" },
                sampler with { MinFilter = Filter.Linear, MagFilter = Filter.Linear, DebugName = "Rendering2D linear sampler" },
            ],
            made.All<SamplerDescription>());
        TextureDescription white = new()
        {
            Format = TextureFormat.Rgba8UnormSrgb,
            Width = 1,
            Height = 1,
            Usage = TextureUsage.Sampled | TextureUsage.CopyDestination,
            DebugName = "Rendering2D white texture",
        };
        Assert.Equal(white, Assert.Single(made.All<TextureDescription>()));

        // The objects hold each sampler under its own name, and the texture's default view.
        Assert.NotEqual(objects.NearestSampler, objects.LinearSampler);
        Assert.Equal(objects.WhiteTexture, rig.Device.GetDefaultView(made.All<TextureViewDescription>()[0].Texture));
        Assert.Equal(12, rig.Device.Statistics.LiveObjects);
    }

    [Theory]
    [InlineData(0, TextureFormat.Rgba8UnormSrgb, false)]
    [InlineData(1, TextureFormat.Rgba8UnormSrgb, true)]
    [InlineData(2, TextureFormat.Bgra8UnormSrgb, false)]
    [InlineData(3, TextureFormat.Bgra8UnormSrgb, true)]
    public void Pipelines_MatchTheNote(int index, TextureFormat format, bool opaque)
    {
        using RendererRig rig = new();
        using SpriteGpuObjects objects = SpriteGpuObjects.Create(rig.Device).Value;

        GraphicsPipelineDescription pipeline = rig.Recorder.All<GraphicsPipelineDescription>()[index];

        // Premultiplied alpha: the source as it is, plus the target times what the source's alpha leaves.
        BlendComponent over = new(BlendFactor.One, BlendFactor.OneMinusSourceAlpha, BlendOperation.Add);
        Assert.Equal([new ColorTargetState(format, opaque ? null : new BlendState(over, over), ColorWriteMask.All)], pipeline.ColorTargets.ToArray());

        // The note's instance table without MaterialData (location 5, offset 44), which the shader doesn't read.
        VertexBufferLayout instances = Assert.Single(pipeline.VertexBuffers.ToArray());
        Assert.Equal((48, VertexStepMode.Instance), (instances.Stride, instances.StepMode));
        Assert.Equal(
            [
                new VertexAttribute(0, VertexFormat.Float32x2, 0),
                new VertexAttribute(1, VertexFormat.Float32x2, 8),
                new VertexAttribute(2, VertexFormat.Float32x2, 16),
                new VertexAttribute(3, VertexFormat.Float32x4, 24),
                new VertexAttribute(4, VertexFormat.Unorm8x4, 40),
            ],
            instances.Attributes.ToArray());

        // A flipped sprite turns its triangles over, so nothing is culled.
        Assert.Equal((PrimitiveTopology.TriangleList, CullMode.None, null, 1), (pipeline.Topology, pipeline.Raster.CullMode, pipeline.Depth, pipeline.SampleCount));
        Assert.Equal((objects.PipelineLayout, "main", "main"), (pipeline.Layout, pipeline.Vertex.EntryPoint, pipeline.Fragment!.Value.EntryPoint));
        Assert.NotEqual(pipeline.Vertex.Module, pipeline.Fragment.Value.Module);
        Assert.Equal($"Rendering2D {(opaque ? "opaque" : "sprite")} pipeline ({format})", pipeline.DebugName);

        // Four pipelines, one per format and blending.
        GraphicsPipelineHandle[] all = Pipelines(objects);
        Assert.Equal(4, all.Distinct().Count());
        Assert.All(all, made => Assert.False(made.IsNull));
    }

    [Theory]
    [InlineData(TextureFormat.Rgba8Unorm)]
    [InlineData(TextureFormat.Bgra8Unorm)]
    [InlineData(TextureFormat.Undefined)]
    public void GetPipeline_OtherFormat_Throws(TextureFormat format)
    {
        using RendererRig rig = new();
        using SpriteGpuObjects objects = SpriteGpuObjects.Create(rig.Device).Value;

        ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(() => objects.GetPipeline(format, opaque: false));

        Assert.Equal(("format", format), (e.ParamName, e.ActualValue));
    }

    [Theory]
    [MemberData(nameof(Steps))]
    public void FailureAtEachStep_UndoesTheRest(int step)
    {
        using RendererRig rig = new();
        rig.Recorder.FailAt = step;

        Result<SpriteGpuObjects> created = SpriteGpuObjects.Create(rig.Device);

        // A creation that succeeds by mistake is disposed, so the rig's leak check doesn't hide this row's own failure.
        _ = created.TryGetValue(out SpriteGpuObjects? unexpected);
        using (unexpected)
        {
            Assert.Equal(rig.Recorder.Error, created.Error);
            AssertUndone(rig, step);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(12)]
    public void Create_DeviceThrows_UndoesTheRest(int step)
    {
        using RendererRig rig = new();
        rig.Recorder.FailAt = step;
        rig.Recorder.Exception = new InvalidOperationException("Thrown by the test.");

        Assert.Same(rig.Recorder.Exception, Assert.Throws<InvalidOperationException>(() => SpriteGpuObjects.Create(rig.Device)));
        AssertUndone(rig, step);
    }

    [Fact]
    public void Dispose_DestroysEachOnceNewestFirst()
    {
        using RendererRig rig = new();
        SpriteGpuObjects objects = SpriteGpuObjects.Create(rig.Device).Value;

        objects.Dispose();
        objects.Dispose();

        Assert.Equal(0, rig.Device.Statistics.LiveObjects);
        ulong[] created = CreatedIds(rig);
        Assert.Equal(12, created.Length);
        Assert.Equal(created.Reverse(), DestroyedIds(rig));
    }

    [Fact]
    public void Loss_RecreatesEverything()
    {
        using RendererRig rig = new();
        SpriteGpuObjects? objects = null;
        (int LiveObjects, bool Forgotten) seen = default;

        // Registered before the objects, so the recovery calls it right after their OnDeviceLost.
        using GpuOwnerRegistration probe = rig.Device.RegisterOwner(new LossProbe(device =>
            seen = (device.Statistics.LiveObjects, objects!.PipelineLayout.IsNull && objects.GetPipeline(TextureFormat.Bgra8UnormSrgb, opaque: true).IsNull)));
        using SpriteGpuObjects made = SpriteGpuObjects.Create(rig.Device).Value;
        objects = made;
        TextureViewHandle white = objects.WhiteTexture;
        rig.LoseDevice();
        Assert.Equal(default, objects.WhiteTexture);

        Assert.True(rig.Device.Recover().IsSuccess);

        // The loss forgot every handle and destroyed nothing itself; then everything was made again, in the same order.
        Assert.Equal((12, true), seen);
        RecordingBackend recorder = rig.Recorder;
        Assert.Equal([.. _creations, .. _creations], recorder.Created.Select(description => description.GetType()));
        Assert.Equal(recorder.ShaderCodes[..2], recorder.ShaderCodes[2..]);
        Assert.Equal(recorder.All<SamplerDescription>()[..2], recorder.All<SamplerDescription>()[2..]);
        Assert.Equal(recorder.All<TextureDescription>()[0], recorder.All<TextureDescription>()[1]);
        Assert.Equal(
            recorder.All<GraphicsPipelineDescription>()[..4].Select(pipeline => pipeline.DebugName),
            recorder.All<GraphicsPipelineDescription>()[4..].Select(pipeline => pipeline.DebugName));

        // The pipelines and a bind group take the new handles; the device refuses an old one.
        Assert.All(recorder.All<GraphicsPipelineDescription>()[4..], pipeline => Assert.Equal(objects.PipelineLayout, pipeline.Layout));
        Assert.NotEqual(white, objects.WhiteTexture);
        Result<BindGroupHandle> group = rig.Device.CreateBindGroup(new BindGroupDescription
        {
            Layout = objects.BindGroupLayout,
            Entries = [BindGroupEntry.FromTexture(0, objects.WhiteTexture), BindGroupEntry.FromSampler(1, objects.NearestSampler)],
        });
        Assert.True(group.IsSuccess, group.ToString());
        rig.Device.Destroy(group.Value);
        Assert.Equal(12, rig.Device.Statistics.LiveObjects);
    }

    [Theory]
    [MemberData(nameof(Steps))]
    public void FailedRecovery_IsReturned(int step)
    {
        using RendererRig rig = new();
        using SpriteGpuObjects objects = SpriteGpuObjects.Create(rig.Device).Value;
        rig.LoseDevice();
        rig.Recorder.FailAt = _creations.Length + step;

        Assert.Equal(rig.Recorder.Error, rig.Device.Recover().Error);

        // What the recovery made is gone again, so Dispose has nothing to destroy: a stale handle would throw.
        Assert.Equal(0, rig.Device.Statistics.LiveObjects);
        Assert.Equal(
            (default, default, default, default, default),
            (objects.BindGroupLayout, objects.PipelineLayout, objects.NearestSampler, objects.LinearSampler, objects.WhiteTexture));
        Assert.All(Pipelines(objects), pipeline => Assert.True(pipeline.IsNull));
        int calls = rig.Backend.LastDevice!.Calls.Count;
        objects.Dispose();
        Assert.Equal(calls, rig.Backend.LastDevice.Calls.Count);
    }

    [Fact]
    public void FailedRecovery_NextOneMakesEverything()
    {
        using RendererRig rig = new();
        using SpriteGpuObjects objects = SpriteGpuObjects.Create(rig.Device).Value;
        rig.LoseDevice();
        rig.Recorder.FailAt = _creations.Length + 11;
        Assert.True(rig.Device.Recover().IsFailure);

        rig.LoseDevice();
        Assert.True(rig.Device.Recover().IsSuccess);

        Assert.Equal(12, rig.Device.Statistics.LiveObjects);
        Assert.False(objects.WhiteTexture.IsNull);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dispose_Unregisters(bool lost)
    {
        using RendererRig rig = new();
        SpriteGpuObjects objects = SpriteGpuObjects.Create(rig.Device).Value;
        if (lost)
        {
            rig.LoseDevice();
        }

        objects.Dispose();
        objects.Dispose();

        // Also on the lost device, which would report what is left to it as leaks.
        Assert.Equal(0, rig.Device.Statistics.LiveObjects);
        AssertNotRegistered(rig);
    }

    [Fact]
    public void PushData_HasTheShadersLayout()
    {
        Assert.Equal((64, 64), (SpritePushData.Size, Unsafe.SizeOf<SpritePushData>()));
        Assert.Equal(
            [0, 24, 48],
            new[] { nameof(SpritePushData.WorldToClip), nameof(SpritePushData.Model), nameof(SpritePushData.Color) }
                .Select(property => (int)Marshal.OffsetOf<SpritePushData>($"<{property}>k__BackingField")));

        // The cooked shader reads its three members at the same offsets: OpMemberDecorate (72) with Offset (35).
        using RendererRig rig = new();
        using SpriteGpuObjects objects = SpriteGpuObjects.Create(rig.Device).Value;
        Assert.Equal([0u, 24u, 48u], Instructions(rig.Recorder.ShaderCodes[0], 72).Where(words => words[3] == 35).Select(words => words[4]).Order());
    }

    private static GraphicsPipelineHandle[] Pipelines(SpriteGpuObjects objects) =>
    [
        objects.GetPipeline(TextureFormat.Rgba8UnormSrgb, false), objects.GetPipeline(TextureFormat.Rgba8UnormSrgb, true),
        objects.GetPipeline(TextureFormat.Bgra8UnormSrgb, false), objects.GetPipeline(TextureFormat.Bgra8UnormSrgb, true),
    ];

    // Nothing was tried after the failed creation, and nothing is left of those before it: the device has no object at
    // once, the backend's go newest first, and no owner is registered.
    private static void AssertUndone(RendererRig rig, int step)
    {
        Assert.Equal(_creations[..(step + 1)], rig.Recorder.Created.Select(description => description.GetType()));
        Assert.Equal(0, rig.Device.Statistics.LiveObjects);
        Assert.Equal(CreatedIds(rig).Reverse(), DestroyedIds(rig));
        AssertNotRegistered(rig);
    }

    // A loss, unless the device is lost already, and a recovery make nothing.
    private static void AssertNotRegistered(RendererRig rig)
    {
        int created = rig.Recorder.Created.Count;
        if (!rig.Device.IsLost)
        {
            rig.LoseDevice();
        }

        Assert.True(rig.Device.Recover().IsSuccess);
        Assert.Equal(created, rig.Recorder.Created.Count);
        Assert.Equal(0, rig.Device.Statistics.LiveObjects);
    }

    // The words of each instruction of one kind in a SPIR-V module, after checking its magic number and version 1.6.
    private static List<uint[]> Instructions(byte[] code, uint opcode)
    {
        uint[] words = MemoryMarshal.Cast<byte, uint>(code).ToArray();
        Assert.Equal((0x07230203u, 0x00010600u), (words[0], words[1]));
        List<uint[]> found = [];
        for (int i = 5; i < words.Length; i += (int)(words[i] >> 16))
        {
            if ((words[i] & 0xFFFF) == opcode)
            {
                found.Add(words[i..(i + (int)(words[i] >> 16))]);
            }
        }

        return found;
    }

    // The ids of the objects the fake device made for the front end, oldest first: all but the staging buffer, which is
    // the device's own.
    private static ulong[] CreatedIds(RendererRig rig) =>
    [
        .. rig.Backend.LastDevice!.Calls
            .Where(call => call is { Kind: not null and not BackendObjectKind.Buffer, Id: not 0 }
                && call.Operation is not (FakeBackendOperation.Destroy or FakeBackendOperation.SetDebugName))
            .Select(call => call.Id),
    ];

    // The ids the fake device destroyed, in order. The device keeps objects while a pending upload may still use them, so
    // enough frames run first to pass it.
    private static ulong[] DestroyedIds(RendererRig rig)
    {
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(FrameStatus.Ready, rig.Device.BeginFrame(out CommandList commands));
            Assert.Equal(FrameStatus.Ready, rig.Device.SubmitFrame(commands));
        }

        return
        [
            .. rig.Backend.LastDevice!.Calls
                .Where(call => call.Operation == FakeBackendOperation.Destroy && call.Kind != BackendObjectKind.Buffer)
                .Select(call => call.Id),
        ];
    }

    // An owner that looks at the device when it is lost.
    private sealed class LossProbe(Action<GraphicsDevice> onLost) : IGpuResourceOwner
    {
        public void OnDeviceLost(GraphicsDevice device) => onLost(device);

        public Result OnDeviceRecreated(GraphicsDevice device) => Result.Success;
    }
}
