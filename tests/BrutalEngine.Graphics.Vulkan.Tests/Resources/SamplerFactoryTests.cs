using System;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Memory;
using Xunit;
using static BrutalEngine.Graphics.Vulkan.Tests.Resources.SamplerMappingTests;

namespace BrutalEngine.Graphics.Vulkan.Tests.Resources;

/// <summary>
/// The sampler factory's own rules over a scripted native seam (<see cref="ViewSamplerScriptedTests"/> has the rules it
/// shares with the view factory), and on real devices, every suitable adapter of one shared validated instance (<see cref="GpuResourceFixture"/>,
/// started only by the <c>Gpu</c> rows), each comparing the validation counts before and after.
/// </summary>
public sealed class SamplerFactoryTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    private static readonly SamplerDescription _comparison = new() { MinFilter = Filter.Linear, MagFilter = Filter.Linear, Compare = CompareFunction.LessOrEqual, DebugName = "shadow" };

    // Restricted or not, with a comparison or without: only a restricted comparison is refused, before any native call.
    [Theory]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    public void Create_ComparisonUnderPortability_IsUnsupported(bool mutableComparisonSamplers, bool compare, bool created)
    {
        VulkanFaultInjector faults = new();
        faults.FailNth(VulkanCall.CreateSampler, 2, VkResult.ErrorUnknown);
        RecordingViews native = new();
        SamplerFactory factory = Factory(native, new VulkanCallGate { Faults = faults }, PortabilityRestrictions.None with { MutableComparisonSamplers = mutableComparisonSamplers });

        Result<ulong> result = factory.Create(compare ? _comparison : _comparison with { Compare = null });

        int calls = created ? 1 : 0;
        Assert.Equal((created, calls, calls, calls), (result.IsSuccess, native.CreateCalls, factory.Table.Count, native.ObjectNames.Count));
        if (created)
        {
            Assert.True(factory.Table.TryGet(result.Value, out SamplerFactory.Entry entry));
            Assert.Equal(new SamplerFactory.Entry(new VkSampler(native.LastCreated), compare ? _comparison : _comparison with { Compare = null }), entry);
        }
        else
        {
            Assert.Equal(new EngineError(ErrorKind.Unsupported, "The device's portability subset can't create a comparison sampler (mutableComparisonSamplers)"), result.Error);

            // The refusal took no fault occurrence: the second call is still the one that fails.
            Assert.True(factory.Create(new SamplerDescription()).IsSuccess);
            Assert.Equal(ErrorKind.Native, factory.Create(new SamplerDescription()).Error.Kind);
        }
    }

    // Every comparison, on every adapter, which has no portability subset: created, passing validation.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Create_ComparisonWithoutRestriction_Succeeds()
    {
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        foreach (GpuResourceFixture.Gpu gpu in fixture.Gpus)
        {
            Assert.True(gpu.Core.Portability.MutableComparisonSamplers, gpu.Name);
            SamplerFactory factory = new(gpu.Core, gpu.Gate);
            foreach (CompareFunction compare in Enum.GetValues<CompareFunction>())
            {
                CreateAndDestroy(gpu, factory, _comparison with { Compare = compare });
            }
        }

        Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
    }

    // On its own device per adapter, so the layer's report of objects still alive at vkDestroyDevice reaches the
    // counts: a sampler created and destroyed through the real calls leaves nothing behind.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Destroy_OwnDevice_LeavesNothingAtDeviceDestroy()
    {
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        foreach (GpuDevices.Adapter adapter in GpuDevices.Suitable(fixture.Instance))
        {
            VulkanDeviceCore core = GpuAllocators.CreateDevice(fixture.Instance, adapter, withoutBudget: false);
            try
            {
                SamplerFactory factory = new(core, new VulkanCallGate());
                Assert.True(factory.Destroy(factory.Create(_comparison).Value), adapter.Candidate.Name);
            }
            finally
            {
                core.Dispose();
            }
        }

        Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
    }

    // Every filter, address mode and border colour, and the device's largest anisotropy (enabled on every local adapter
    // and on CI's lavapipe) and one past it, clamped: created on every adapter, passing validation.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Create_EveryValue_SucceedsOnDevices()
    {
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        foreach (GpuResourceFixture.Gpu gpu in fixture.Gpus)
        {
            float limit = gpu.Core.Capabilities.Limits.MaxSamplerAnisotropy;
            Assert.True((gpu.Core.Capabilities.Features & GraphicsFeatures.SamplerAnisotropy) != 0 && limit > 1, gpu.Name);
            SamplerFactory factory = new(gpu.Core, gpu.Gate);
            for (int i = 0; i < 4; i++)
            {
                var filter = (Filter)(i & 1);
                CreateAndDestroy(gpu, factory, new SamplerDescription { MinFilter = filter, MagFilter = (Filter)(1 - (i & 1)), MipmapFilter = filter, AddressU = (AddressMode)i, AddressV = (AddressMode)(3 - i), BorderColor = (BorderColor)(i % 3), MaxAnisotropy = i < 2 ? limit : limit + 1 });
            }

            Assert.Equal(0, factory.Table.Count);
        }

        Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
    }

    // The mapping runs first: an undefined value throws before the restriction or the gate, whose fault stays pending.
    [Fact]
    public void Create_UndefinedValue_ThrowsBeforeAnyCall()
    {
        VulkanFaultInjector faults = new();
        faults.FailNth(VulkanCall.CreateSampler, 1, VkResult.ErrorOutOfHostMemory);
        RecordingViews native = new();
        SamplerFactory factory = Factory(native, new VulkanCallGate { Faults = faults }, PortabilityRestrictions.None with { MutableComparisonSamplers = false });

        Assert.Throws<ArgumentOutOfRangeException>("mode", () => factory.Create(_comparison with { AddressV = (AddressMode)4 }));

        Assert.Equal((0, 0), (native.CreateCalls, factory.Table.Count));
        Assert.Equal(ErrorKind.OutOfMemory, factory.Create(new SamplerDescription()).Error.Kind);
    }

    // The device's capabilities decide the anisotropy the native call gets.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Create_Capabilities_DecideTheAnisotropy(bool feature)
    {
        RecordingViews native = new();

        Assert.True(Factory(native, capabilities: Capabilities(feature, 4)).Create(new SamplerDescription { MaxAnisotropy = 16 }).IsSuccess);

        Assert.Equal((feature, feature ? 4f : 1f), ((bool)native.LastSampler.AnisotropyEnable, native.LastSampler.MaxAnisotropy));
    }

    [Fact]
    public void Constructor_NullArguments_Throw()
    {
        RecordingViews native = new();
        VulkanCallGate gate = new();
        DebugNames.Naming naming = new(true, gate, default);
        GraphicsCapabilities capabilities = Capabilities(true, 16);
        ObjectTable<SamplerFactory.Entry> table = new();
        PortabilityRestrictions none = PortabilityRestrictions.None;

        Assert.Throws<ArgumentNullException>("native", () => new SamplerFactory(null!, naming, gate, none, capabilities, table));
        Assert.Throws<ArgumentNullException>("naming", () => new SamplerFactory(native, null!, gate, none, capabilities, table));
        Assert.Throws<ArgumentNullException>("gate", () => new SamplerFactory(native, naming, null!, none, capabilities, table));
        Assert.Throws<ArgumentNullException>("capabilities", () => new SamplerFactory(native, naming, gate, none, null!, table));
        Assert.Throws<ArgumentNullException>("table", () => new SamplerFactory(native, naming, gate, none, capabilities, null!));
        Assert.Throws<ArgumentNullException>("core", () => new SamplerFactory(null!, gate));
    }

    internal static SamplerFactory Factory(RecordingViews native, VulkanCallGate? gate = null, PortabilityRestrictions? portability = null, GraphicsCapabilities? capabilities = null)
    {
        gate ??= new VulkanCallGate();
        return new SamplerFactory(native, new DebugNames.Naming(true, gate, default), gate, portability ?? PortabilityRestrictions.None, capabilities ?? Capabilities(true, 16), new ObjectTable<SamplerFactory.Entry>());
    }

    private static void CreateAndDestroy(GpuResourceFixture.Gpu gpu, SamplerFactory factory, in SamplerDescription description)
    {
        Result<ulong> result = factory.Create(description);
        Assert.True(result.IsSuccess, $"{gpu.Name} {description}: {result}");
        Assert.True(factory.Table.TryGet(result.Value, out SamplerFactory.Entry entry));
        Assert.False(entry.Sampler.IsNull());
        Assert.True(factory.Destroy(result.Value));
    }
}
