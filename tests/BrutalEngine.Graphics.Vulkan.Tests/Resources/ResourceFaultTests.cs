using System;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Memory;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Resources;

/// <summary>
/// Injected <c>vkCreateImageView</c> and <c>vkCreateSampler</c> failures through the fault injector, on real devices of
/// one shared validated instance (<see cref="GpuResourceFixture"/>) and over a scripted seam, which pins how many native
/// calls ran whatever adapters the host has.
/// </summary>
public sealed class ResourceFaultTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    // The factory, the injected result, its kind and whether the gate is marked lost: nothing is created,
    // and the fault fires once, so the next creation reaches the driver.
    [Theory]
    [Trait("Category", "Gpu")]
    [InlineData("view", VkResult.ErrorOutOfDeviceMemory, ErrorKind.OutOfMemory, false)]
    [InlineData("view", VkResult.ErrorOutOfHostMemory, ErrorKind.OutOfMemory, false)]
    [InlineData("view", VkResult.ErrorDeviceLost, ErrorKind.Unavailable, true)]
    [InlineData("view", VkResult.ErrorInitializationFailed, ErrorKind.Native, false)]
    [InlineData("sampler", VkResult.ErrorOutOfDeviceMemory, ErrorKind.OutOfMemory, false)]
    [InlineData("sampler", VkResult.ErrorOutOfHostMemory, ErrorKind.OutOfMemory, false)]
    [InlineData("sampler", VkResult.ErrorDeviceLost, ErrorKind.Unavailable, true)]
    [InlineData("sampler", VkResult.ErrorUnknown, ErrorKind.Native, false)]
    public void CreateViewOrSampler_Injected_MapsKind(string factory, VkResult code, ErrorKind kind, bool lost)
    {
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        foreach (GpuResourceFixture.Gpu gpu in fixture.Gpus)
        {
            TextureFactory textures = new(gpu.Core, gpu.Vma, gpu.Gate, default);
            ulong texture = textures.Create(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = 16, Height = 16, Usage = TextureUsage.Sampled }).Value;
            Assert.True(textures.Table.TryGet(texture, out TextureFactory.Entry entry));
            VulkanCallGate gate = new();
            ViewSamplerScriptedTests.Kind real = Real(factory, gpu, gate, entry);
            VulkanFaultInjector faults = new();
            faults.FailNth(real.Call, 1, code);
            gate.Faults = faults;

            Result<ulong> result = real.Create("injected");

            Assert.Equal(new EngineError(kind, real.Failed, (int)code), result.Error);
            Assert.Equal((lost, 0), (gate.IsLost, real.Count()));
            Assert.True(real.Destroy(real.Create("after").Value));
            Assert.True(textures.Destroy(texture));
        }

        Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
    }

    // Occurrence 1 replaces the first call, which never reaches the native seam; occurrence 2 the second, after one call.
    [Theory]
    [InlineData("view", 1)]
    [InlineData("view", 2)]
    [InlineData("sampler", 1)]
    [InlineData("sampler", 2)]
    public void CreateViewOrSampler_InjectedOccurrence_SkipsOnlyThatCall(string kind, int occurrence)
    {
        VulkanCallGate gate = new();
        RecordingViews native = new();
        ViewSamplerScriptedTests.Kind factory = ViewSamplerScriptedTests.Of(kind, native, gate);
        VulkanFaultInjector faults = new();
        faults.FailNth(factory.Call, occurrence, VkResult.ErrorOutOfDeviceMemory);
        gate.Faults = faults;
        for (int i = 1; i < occurrence; i++)
        {
            Assert.True(factory.Create("first").IsSuccess);
        }

        Result<ulong> result = factory.Create("injected");

        Assert.Equal(new EngineError(ErrorKind.OutOfMemory, factory.Failed, (int)VkResult.ErrorOutOfDeviceMemory), result.Error);
        Assert.Equal((occurrence - 1, occurrence - 1, occurrence - 1), (native.CreateCalls, factory.Count(), native.ObjectNames.Count));
        Assert.True(factory.Create(null).IsSuccess);
        Assert.Equal(occurrence, native.CreateCalls);
    }

    // The real constructors reach the device, so a disposed one throws.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Constructors_DisposedDevice_Throw()
    {
        VulkanDeviceCore core = GpuAllocators.CreateDevice(fixture.Instance, GpuDevices.Suitable(fixture.Instance)[^1], withoutBudget: false);
        core.Dispose();

        Assert.Throws<ObjectDisposedException>(() => new ViewFactory(core, new VulkanCallGate()));
        Assert.Throws<ObjectDisposedException>(() => new SamplerFactory(core, new VulkanCallGate()));
    }

    // A factory of a real device, through its public constructor: views are 2D views of the texture.
    private static ViewSamplerScriptedTests.Kind Real(string kind, GpuResourceFixture.Gpu gpu, VulkanCallGate gate, TextureFactory.Entry texture) => kind switch
    {
        "view" => ViewSamplerScriptedTests.Of(new ViewFactory(gpu.Core, gate), texture),
        "sampler" => ViewSamplerScriptedTests.Of(new SamplerFactory(gpu.Core, gate)),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not one of ViewSamplerScriptedTests.Kinds."),
    };
}
