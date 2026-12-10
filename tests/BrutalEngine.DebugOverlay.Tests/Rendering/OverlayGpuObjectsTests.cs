using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.DebugOverlay.Internal;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Rendering;

/// <summary>
/// The overlay's GPU objects at <c>Create</c> and <c>Dispose</c> (docs/design/debug-overlay.md section 4, "Pipelines and
/// the shader"; section 1, "Creation").
/// </summary>
public sealed class OverlayGpuObjectsTests
{
    // SPIR-V's execution models (SPIR-V spec 3.3): Vertex 0, Fragment 4.
    private const uint VertexModel = 0;
    private const uint FragmentModel = 4;

    [Fact]
    public void Create_CreatesDeclaredObjects()
    {
        using var rig = new GpuRig();

        using Overlay overlay = rig.Create();

        // Two modules, each the embedded SPIR-V 1.6 of one stage, whose entry point the pipelines name.
        Assert.Equal(2, rig.Backend.ShaderModules.Count);
        (byte[] vertex, ShaderCodeFormat vertexFormat, int vertexEntries, string? vertexName) = rig.Backend.ShaderModules[0];
        (byte[] fragment, ShaderCodeFormat fragmentFormat, int fragmentEntries, string? fragmentName) = rig.Backend.ShaderModules[1];
        Assert.Equal((ShaderCodeFormat.SpirV, 1, "DebugOverlay vertex shader"), (vertexFormat, vertexEntries, vertexName));
        Assert.Equal((ShaderCodeFormat.SpirV, 1, "DebugOverlay fragment shader"), (fragmentFormat, fragmentEntries, fragmentName));
        Assert.Equal([(VertexModel, OverlayGpuObjects.EntryPoint)], EntryPoints(vertex));
        Assert.Equal([(FragmentModel, OverlayGpuObjects.EntryPoint)], EntryPoints(fragment));

        // Bind group 0: the texture at binding 0 and the sampler at binding 1, both read by the fragment stage.
        BindGroupLayoutDescription group = Assert.Single(rig.Backend.BindGroupLayouts);
        Assert.Equal(
            [new BindGroupLayoutEntry(0, ShaderStages.Fragment, BindingType.SampledTexture, 1), new BindGroupLayoutEntry(1, ShaderStages.Fragment, BindingType.Sampler, 1)],
            group.Entries.ToArray());
        Assert.Equal("DebugOverlay bind group layout", group.DebugName);

        // One pipeline layout of that group and one 24-byte vertex-stage push-constant range.
        OverlayGpuObjects gpu = overlay.Gpu!;
        PipelineLayoutDescription layout = Assert.Single(rig.Backend.PipelineLayouts);
        Assert.Equal([gpu.BindGroupLayout], layout.BindGroupLayouts.ToArray());
        Assert.Equal(new PushConstantRange(ShaderStages.Vertex, 24), layout.PushConstants);
        Assert.Equal("DebugOverlay pipeline layout", layout.DebugName);

        // One linear, clamp-to-edge sampler.
        SamplerDescription sampler = Assert.Single(rig.Backend.Samplers);
        Assert.Equal(
            new SamplerDescription { MinFilter = Filter.Linear, MagFilter = Filter.Linear, AddressU = AddressMode.ClampToEdge, AddressV = AddressMode.ClampToEdge, DebugName = "DebugOverlay sampler" },
            sampler);

        // Pipelines wait for their first request; the five objects are live, and the overlay holds each.
        Assert.Empty(rig.Backend.GraphicsPipelines);
        Assert.Equal(5, rig.LiveObjects);
        Assert.Equal(5, rig.Backend.LastFake.LiveObjectCount);
        Assert.False(gpu.VertexModule.IsNull || gpu.FragmentModule.IsNull || gpu.BindGroupLayout.IsNull || gpu.PipelineLayout.IsNull || gpu.Sampler.IsNull);
    }

    /// <summary>Each creation <c>Create</c> makes, failing after every one before it succeeded.</summary>
    public static TheoryData<string, FakeBackendOperation, int> Creations => new()
    {
        { "vertex module", FakeBackendOperation.CreateShaderModule, 0 },
        { "fragment module", FakeBackendOperation.CreateShaderModule, 1 },
        { "bind group layout", FakeBackendOperation.CreateBindGroupLayout, 0 },
        { "pipeline layout", FakeBackendOperation.CreatePipelineLayout, 0 },
        { "sampler", FakeBackendOperation.CreateSampler, 0 },
    };

    [Theory]
    [MemberData(nameof(Creations))]
    public void Create_ObjectCreationFails_UndoesEverything(string failing, FakeBackendOperation operation, int skip)
    {
        using var rig = new GpuRig();
        var scripted = new EngineError(ErrorKind.OutOfMemory, $"scripted failure of the {failing}", 7);
        rig.Backend.FailAfter(operation, skip, scripted);

        Result<Overlay> result = rig.TryCreate();

        // The device's error, unchanged, with nothing left behind.
        Assert.Equal(scripted, result.Error);
        AssertNothingLeft(rig);
    }

    [Theory]
    [MemberData(nameof(Creations))]
    public void Create_ObjectCreationThrows_UndoesEverything(string failing, FakeBackendOperation operation, int skip)
    {
        using var rig = new GpuRig();
        var thrown = new InvalidOperationException($"scripted exception from the {failing}");
        rig.Backend.ThrowAfter(operation, skip, thrown);

        Assert.Same(thrown, Assert.Throws<InvalidOperationException>(() => rig.TryCreate()));
        AssertNothingLeft(rig);
    }

    [Fact]
    public void Dispose_LeavesDeviceLeakFree()
    {
        using var rig = new GpuRig();
        using Overlay overlay = rig.Create();
        OverlayGpuObjects gpu = overlay.Gpu!;
        Assert.True(gpu.Pipelines.GetOrCreate(TextureFormat.Bgra8UnormSrgb, out _).IsSuccess);
        Assert.True(gpu.Pipelines.GetOrCreate(TextureFormat.Rgba16Float, out _).IsSuccess);
        Assert.Equal(7, rig.LiveObjects);

        overlay.Dispose();

        // Every object and both pipelines are destroyed, pipelines first, the rest newest first.
        Assert.Equal(0, rig.LiveObjects);
        Assert.Equal(0, rig.Backend.LastFake.LiveObjectCount);
        rig.Device.ThrowIfLeaks();
        Assert.Equal(
            [BackendObjectKind.GraphicsPipeline, BackendObjectKind.GraphicsPipeline, BackendObjectKind.Sampler, BackendObjectKind.PipelineLayout, BackendObjectKind.BindGroupLayout, BackendObjectKind.ShaderModule, BackendObjectKind.ShaderModule],
            rig.Destroyed().Select(d => d.Kind));
        Assert.Null(overlay.Gpu);

        // The owner is unregistered: a recovery makes nothing for the disposed overlay.
        int modules = rig.Backend.ShaderModules.Count;
        rig.LoseAndRecover();
        Assert.Equal(modules, rig.Backend.ShaderModules.Count);
        Assert.Equal(0, rig.LiveObjects);

        // A second Dispose destroys nothing more.
        int destroyed = rig.Destroyed().Length;
        overlay.Dispose();
        Assert.Equal(destroyed, rig.Destroyed().Length);
    }

    [Fact]
    public void Dispose_DeviceDisposedFirst_ThrowsAfterReleasingTheRest()
    {
        using var rig = new GpuRig();
        using Overlay overlay = rig.Create();
        nint context = overlay.Context;
        rig.Device.Dispose();

        Assert.Throws<ObjectDisposedException>(overlay.Dispose);

        // The context is still destroyed (the clipboard buffer's release is checked when the rig is disposed), and the
        // overlay counts as disposed.
        Assert.Equal([context], rig.Host.Native.Destroyed);
        Assert.Equal(0, overlay.Context);
        overlay.Dispose();
    }

    // After a failed Create: every object created before the failure destroyed, newest first, nothing live on the device,
    // no ImGui context and no owner registration (a recovery makes nothing). The rig's disposal checks the allocator.
    private static void AssertNothingLeft(GpuRig rig)
    {
        Assert.Equal(Enumerable.Reverse(rig.CreatedIds()), rig.Destroyed().Select(d => d.Id));
        Assert.Equal((0, 0), (rig.LiveObjects, rig.Backend.LastFake.LiveObjectCount));
        nint context = Assert.Single(rig.Host.Native.Created);
        Assert.Equal([context], rig.Host.Native.Destroyed);
        int modules = rig.Backend.ShaderModules.Count;
        rig.LoseAndRecover();
        Assert.Equal((modules, 0), (rig.Backend.ShaderModules.Count, rig.LiveObjects));
    }

    // The (execution model, name) of each OpEntryPoint (opcode 15) in a SPIR-V module, after checking its header: the
    // magic number and version 1.6 (word 1, 0x00010600).
    private static List<(uint Model, string Name)> EntryPoints(byte[] code)
    {
        uint[] words = new uint[code.Length / 4];
        Buffer.BlockCopy(code, 0, words, 0, words.Length * 4);
        Assert.Equal(0x07230203u, words[0]);
        Assert.Equal(0x00010600u, words[1]);
        var entries = new List<(uint, string)>();
        for (int i = 5; i < words.Length; i += (int)(words[i] >> 16))
        {
            if ((words[i] & 0xFFFF) == 15)
            {
                int start = (i + 3) * 4;
                int end = Array.IndexOf(code, (byte)0, start);
                entries.Add((words[i + 1], Encoding.UTF8.GetString(code, start, end - start)));
            }
        }

        return entries;
    }
}
