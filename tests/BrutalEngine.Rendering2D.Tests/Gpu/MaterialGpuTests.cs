using System;
using System.IO;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Materials;
using BrutalEngine.Rendering2D.Tests.Materials;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Gpu;

/// <summary>Custom materials on a real device, with validation on.</summary>
[Trait("Category", "Gpu")]
[Collection(nameof(DriverResidency))]
public sealed class MaterialGpuTests(ITestOutputHelper output)
{
    // The bindings of Shaders/dissolve.slang: name, set, binding, type, count, stages.
    private static readonly (string, ushort, ushort, byte, ushort, ushort)[] _bindings =
    [
        ("spriteTexture", 0, 0, (byte)BindingType.SampledTexture, 1, 2),
        ("parameters", 1, 0, (byte)BindingType.UniformBuffer, 1, 2),
        ("noise", 1, 1, (byte)BindingType.SampledTexture, 1, 2),
        ("materialSampler", 1, 5, (byte)BindingType.Sampler, 1, 2),
    ];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CommittedShader_BecomesAMaterial(bool hasBindings) => GpuRig.OnDevice(output, (device, logger) =>
    {
        using Renderer2D renderer = Renderer2D.Create(new Renderer2DOptions { Device = device, Logger = logger }).Value;
        using MaterialSet2D set = MaterialSet2D.Create(new MaterialSet2DOptions { Renderer = renderer }).Value;
        int live = device.Statistics.LiveObjects;

        // Without them, the driver gets the empty layout of a shader that binds nothing in set 1.
        byte[] payload = new ShaderPayloadBuilder
        {
            EntryPoints = [("dissolve", 2, 0, 0, 0, File.ReadAllBytes(CookedShader()))],
            Bindings = hasBindings ? _bindings : [],
        }.Build();
        Shader2D shader = set.CreateShader(payload, "dissolve.slang").Value;
        Material material = set.CreateMaterial(new MaterialOptions2D
        {
            Kind = MaterialKind.Custom,
            Shader = shader,
            EntryPoint = "dissolve",
            Parameters = hasBindings ? [new() { Name = "edge", Max = 1f }] : [],
            Textures = hasBindings ? [new() { Name = "noise" }] : [],
            Name = "Dissolve",
        }).Value;

        Assert.True(set.TryGet(material.Handle, out Material? found));
        Assert.Same(material, found);
        Assert.Equal(live + (hasBindings ? 4 : 2), device.Statistics.LiveObjects);

        // Destroyed while a frame can still use them; the shader's module goes with the material.
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        shader.Dispose();
        material.Dispose();
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        Assert.True(device.WaitIdle().IsSuccess);
        Assert.Equal(live, device.Statistics.LiveObjects);
    });

    // The committed SPIR-V, which the cook job compares with a new cook.
    private static string CookedShader()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BrutalEngine.slnx")))
            {
                return Path.Combine(directory.FullName, "tests", "BrutalEngine.Rendering2D.Tests", "Shaders", "dissolve.dissolve.spv");
            }
        }

        throw new InvalidOperationException("BrutalEngine.slnx not found above " + AppContext.BaseDirectory);
    }
}
