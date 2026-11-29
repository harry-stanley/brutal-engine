using System;
using System.Text;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Memory;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

/// <summary>
/// The compute pipeline factory: on every suitable real adapter through one shared validated instance
/// (<see cref="GpuResourceFixture"/>), a pipeline from the cooked bindings shader on its layout, created and destroyed
/// under validation, and its rules over a scripted seam (one call per pipeline on every host).
/// </summary>
public sealed unsafe class ComputePipelineFactoryTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    // VK_STRUCTURE_TYPE_COMPUTE_PIPELINE_CREATE_INFO, VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO and
    // VK_SHADER_STAGE_COMPUTE_BIT.
    private const int ComputeCreateInfoType = 29;
    private const int StageCreateInfoType = 18;
    private const uint ComputeBit = 0x20;

    // Entry point names around the stack buffer's 255 bytes before the NUL (ASCII prefix, one more character): each must
    // reach the driver whole, never cut. Slang names every entry point it emits "main".
    public static TheoryData<int, string> EntryPoints => new()
    {
        { 0, "main" },
        { 255, string.Empty },        // exactly the stack buffer with its NUL
        { 256, string.Empty },        // one byte over: an array
        { 252, "\u20AC" },            // a 3-byte character ending at byte 254: on the stack
        { 254, "\u20AC" },            // a 3-byte character straddling byte 255: an array, and not cut
        { 253, "\U0001F600" },        // a 4-byte character straddling byte 255
        { 3, "\uD800" },              // an unpaired surrogate, sent as U+FFFD
    };

    [Fact]
    [Trait("Category", "Gpu")]
    public void Create_Succeeds()
    {
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        foreach (GpuResourceFixture.Gpu gpu in fixture.Gpus)
        {
            using RealPipelines real = new(gpu.Core, gpu.Gate);
            ComputePipelineFactory factory = real.ComputeFactory();

            Result<ulong> result = factory.Create(Description("bindings pipeline"), real.ComputeLayout, real.Compute);

            Assert.True(result.IsSuccess, $"{gpu.Name}: {result}");
            Assert.True(factory.Table.TryGet(result.Value, out PipelineCache.Entry entry));
            Assert.NotEqual(0, entry.Pipeline.VkHandle);
            Assert.True(real.Layouts.Table.TryGet(real.ComputeLayout, out PipelineLayoutFactory.Entry layout));
            Assert.Equal(new PipelineCache.Entry(entry.Pipeline, layout.Layout, "bindings pipeline"), entry);
            Assert.True(factory.Destroy(result.Value));
            Assert.Equal(0, factory.Table.Count);
        }

        Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
    }

    // AC4: after one warm-up round of the same calls, 100 creations allocate nothing (the table has its slots, the name
    // is on the stack, the debug name is applied from a stack buffer). Gpu-traited, so no dynamic coverage
    // instrumentation reaches it.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Create_100_DoesNotAllocate()
    {
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        foreach (GpuResourceFixture.Gpu gpu in fixture.Gpus)
        {
            using RealPipelines real = new(gpu.Core, gpu.Gate);
            ComputePipelineFactory factory = real.ComputeFactory();
            ComputePipelineDescription description = Description("measured");
            ulong[] ids = new ulong[100];
            Assert.True(CreateAll(factory, description, real, ids), gpu.Name);
            DestroyAll(factory, ids);

            long before = GC.GetAllocatedBytesForCurrentThread();
            bool created = CreateAll(factory, description, real, ids);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            DestroyAll(factory, ids);
            Assert.True(created, gpu.Name);
            Assert.Equal(0, allocated);
        }

        Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
    }

    // Each pipeline on its own device: created, destroyed through the factory, the cache disposed, then the device
    // destroyed, whose leak report would raise a validation error for a pipeline or cache left alive.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Destroy_OwnDevice_LeavesNothingAlive()
    {
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        foreach (GpuDevices.Adapter adapter in GpuDevices.Suitable(fixture.Instance))
        {
            VulkanDeviceCore core = GpuAllocators.CreateDevice(fixture.Instance, adapter, withoutBudget: false);
            try
            {
                RealPipelines real = new(core, new VulkanCallGate());
                ComputePipelineFactory factory = real.ComputeFactory();
                Result<ulong> result = factory.Create(Description("own device"), real.ComputeLayout, real.Compute);
                Assert.True(result.IsSuccess, $"{adapter.Candidate.Name}: {result}");

                Assert.True(factory.Destroy(result.Value));
                real.Dispose();
            }
            finally
            {
                core.Dispose();
            }
        }

        Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
    }

    // Every field of the create info and its stage against the specification's values.
    [Fact]
    public void Create_Info_PinsEveryField()
    {
        ScriptedPipelines scripted = new();
        ComputePipelineFactory factory = scripted.ComputeFactory();

        Assert.True(factory.Create(Description("pinned"), scripted.Layout, scripted.Compute).IsSuccess);

        (VkComputePipelineCreateInfo info, string name, uint flags, uint stageFlags) = scripted.Native.LastCompute!.Value;
        Assert.Equal(ComputeCreateInfoType, *(int*)&info);
        Assert.True(info.Next == null);
        Assert.Equal(0u, flags);
        VkPipelineShaderStageCreateInfo stage = info.Stage;
        Assert.Equal(StageCreateInfoType, *(int*)&stage);
        Assert.True(stage.Next == null);
        Assert.Equal(0u, stageFlags);
        Assert.Equal(ComputeBit, (uint)stage.Stage);
        Assert.Equal(ScriptedPipelines.ComputeHandle, stage.Module.VkHandle);
        Assert.Equal("main", name);
        Assert.True(stage.SpecializationInfo == null);
        Assert.Equal(ScriptedPipelines.LayoutHandle, info.Layout.VkHandle);
        Assert.Equal(0, info.BasePipelineHandle.VkHandle);
        Assert.Equal(0, info.BasePipelineIndex);
        Assert.Equal([scripted.Cache.Handle], scripted.Native.CachesGiven);
        Assert.Equal(1, factory.Table.Count);
    }

    [Theory]
    [MemberData(nameof(EntryPoints))]
    public void Create_EntryPoint_ReachesTheDriverWhole(int asciiPrefix, string tail)
    {
        string entry = new string('m', asciiPrefix) + tail;
        ScriptedPipelines scripted = new();
        ComputePipelineFactory factory = scripted.ComputeFactory();

        Assert.True(factory.Create(Description(null) with { Compute = new ShaderStage(default, entry) }, scripted.Layout, scripted.Compute).IsSuccess);

        Assert.Equal(Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(entry)), scripted.Native.LastCompute!.Value.Name);
    }

    // The stack path at its limit allocates nothing, after one warm-up creation; the seam only counts.
    [Theory]
    [InlineData(4)]
    [InlineData(PipelineCache.StackNameBytes - 1)]
    public void Create_EntryPointOnTheStack_AllocatesNothing(int bytes)
    {
        ScriptedPipelines scripted = new(copies: false);
        ComputePipelineFactory factory = scripted.ComputeFactory();
        ComputePipelineDescription description = Description("measured") with { Compute = new ShaderStage(default, new string('m', bytes)) };
        Assert.True(factory.Destroy(factory.Create(description, scripted.Layout, scripted.Compute).Value));

        long before = GC.GetAllocatedBytesForCurrentThread();
        Result<ulong> result = factory.Create(description, scripted.Layout, scripted.Compute);
        bool destroyed = factory.Destroy(result.Value);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(result.IsSuccess && destroyed);
        Assert.Equal(0, allocated);
        Assert.Equal(2, scripted.Native.ComputeCalls);
    }

    // The layout and the module, each a zero, never-issued or destroyed id: nothing reaches the driver, and an armed
    // fault stays pending.
    [Theory]
    [InlineData("layout", 0UL)]
    [InlineData("layout", 77UL)]
    [InlineData("layout", ulong.MaxValue)]
    [InlineData("module", 0UL)]
    [InlineData("module", 77UL)]
    [InlineData("module", ulong.MaxValue)]
    public void Create_NotALiveObject_ThrowsBeforeAnyCall(string which, ulong id)
    {
        ScriptedPipelines scripted = new();
        ComputePipelineFactory factory = scripted.ComputeFactory();
        ulong given = id == ulong.MaxValue ? (which == "layout" ? scripted.StaleLayout : scripted.StaleModule) : id;
        scripted.Faults.FailNth(VulkanCall.CreateComputePipelines, 1, VkResult.ErrorOutOfHostMemory);

        ArgumentException error = Assert.Throws<ArgumentException>(() => which == "layout"
            ? factory.Create(Description(null), given, scripted.Compute)
            : factory.Create(Description(null), scripted.Layout, given));

        Assert.Equal(which, error.ParamName);
        Assert.Contains(which == "layout" ? "isn't a live pipeline layout of this device" : "isn't a live shader module of this device", error.Message, StringComparison.Ordinal);
        Assert.Equal((0, 0), (scripted.Native.ComputeCalls, factory.Table.Count));
        Assert.True(scripted.Gate.TryTakeFault(VulkanCall.CreateComputePipelines, out _));
    }

    // default(ShaderStage) has a null entry point: rejected under its own name before any native call, with an armed
    // fault still pending.
    [Fact]
    public void Create_NullEntryPoint_ThrowsBeforeAnyCall()
    {
        ScriptedPipelines scripted = new();
        ComputePipelineFactory factory = scripted.ComputeFactory();
        scripted.Faults.FailNth(VulkanCall.CreateComputePipelines, 1, VkResult.ErrorOutOfHostMemory);

        Assert.Throws<ArgumentNullException>("description.Compute.EntryPoint", () => factory.Create(Description(null) with { Compute = default }, scripted.Layout, scripted.Compute));

        Assert.Equal((0, 0), (scripted.Native.ComputeCalls, factory.Table.Count));
        Assert.True(scripted.Gate.TryTakeFault(VulkanCall.CreateComputePipelines, out _));
    }

    [Fact]
    public void Create_NullDescription_Throws()
    {
        ScriptedPipelines scripted = new();

        Assert.Throws<ArgumentNullException>("description", () => scripted.ComputeFactory().Create(null!, scripted.Layout, scripted.Compute));
        Assert.Equal(0, scripted.Native.ComputeCalls);
    }

    [Theory]
    [InlineData("compute \u00E9", true, 1)]
    [InlineData(null, true, 0)]
    [InlineData("", true, 0)]
    [InlineData("unnamed", false, 0)]
    public void Create_Name_AppliedOnceWhenGivenAndEnabled(string? name, bool naming, int names)
    {
        ScriptedPipelines scripted = new(naming);
        ComputePipelineFactory factory = scripted.ComputeFactory();

        ulong id = factory.Create(Description(name), scripted.Layout, scripted.Compute).Value;

        Assert.Equal(names, scripted.Native.ObjectNames.Count);
        if (names == 1)
        {
            Assert.Equal((VkObjectType.Pipeline, (ulong)scripted.Native.LastCreated.VkHandle, name), scripted.Native.ObjectNames[0]);
        }

        Assert.True(factory.Table.TryGet(id, out PipelineCache.Entry entry));
        Assert.Equal(new PipelineCache.Entry(scripted.Native.LastCreated, new VkPipelineLayout(ScriptedPipelines.LayoutHandle), name), entry);
        Assert.True(factory.Destroy(id));
        Assert.Equal(names, scripted.Native.ObjectNames.Count);
    }

    // ASCII bytes before one character, then the bytes of the debug name kept, of a name that continues with "zz".
    [Theory]
    [InlineData(254, "\u20AC", 254)]
    [InlineData(252, "\u20AC", 255)]
    public void Create_LongName_IsCutAtACharacterBoundary(int prefix, string character, int expected)
    {
        string name = new string('a', prefix) + character + "zz";
        ScriptedPipelines scripted = new();

        Assert.True(scripted.ComputeFactory().Create(Description(name), scripted.Layout, scripted.Compute).IsSuccess);

        Assert.Equal(Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(name), 0, expected), Assert.Single(scripted.Native.ObjectNames).Name);
    }

    [Fact]
    public void Create_TableExhausted_DestroysTheNewPipelineAndThrows()
    {
        ScriptedPipelines scripted = new();
        ComputePipelineFactory factory = scripted.ComputeFactory(new ObjectTable<PipelineCache.Entry>(maxSlots: 1));
        Assert.True(factory.Create(Description(null), scripted.Layout, scripted.Compute).IsSuccess);

        Assert.Throws<InvalidOperationException>(() => factory.Create(Description("second"), scripted.Layout, scripted.Compute));

        Assert.Equal(2, scripted.Native.ComputeCalls);
        Assert.Equal([scripted.Native.LastCreated], scripted.Native.Destroyed);
        Assert.Equal(1, factory.Table.Count);
        Assert.Empty(scripted.Native.ObjectNames);
    }

    [Theory]
    [InlineData(0UL, false)]
    [InlineData(5UL, false)]
    [InlineData((1UL << 32) | 9, false)]
    [InlineData(0UL, true)]
    public void Destroy_DestroysALivePipelineOnce(ulong neverIssued, bool live)
    {
        ScriptedPipelines scripted = new();
        ComputePipelineFactory factory = scripted.ComputeFactory();
        ulong first = factory.Create(Description(null), scripted.Layout, scripted.Compute).Value;
        VkPipeline created = scripted.Native.LastCreated;
        ulong second = factory.Create(Description(null), scripted.Layout, scripted.Compute).Value;
        ulong id = live ? first : neverIssued;

        Assert.Equal(live, factory.Destroy(id));
        Assert.False(factory.Destroy(id));

        Assert.Equal(live ? [created] : [], scripted.Native.Destroyed);
        Assert.Equal(!live, factory.Table.TryGet(first, out _));
        Assert.True(factory.Table.TryGet(second, out _));
        Assert.Empty(scripted.Native.DestroyedCaches);
    }

    [Fact]
    public void Constructor_NullArguments_Throw()
    {
        ScriptedPipelines scripted = new();

        Assert.Throws<ArgumentNullException>("cache", () => new ComputePipelineFactory(null!, scripted.Modules, scripted.Layouts));
        Assert.Throws<ArgumentNullException>("modules", () => new ComputePipelineFactory(scripted.Cache, null!, scripted.Layouts));
        Assert.Throws<ArgumentNullException>("layouts", () => new ComputePipelineFactory(scripted.Cache, scripted.Modules, null!));
    }

    // The front end's handles never reach the factory: the ids stand for them, so default handles do here.
    internal static ComputePipelineDescription Description(string? name) =>
        new() { Layout = default, Compute = new ShaderStage(default, "main"), DebugName = name };

    private static bool CreateAll(ComputePipelineFactory factory, ComputePipelineDescription description, RealPipelines real, ulong[] ids)
    {
        bool ok = true;
        for (int i = 0; i < ids.Length; i++)
        {
            Result<ulong> result = factory.Create(description, real.ComputeLayout, real.Compute);
            ok &= result.IsSuccess;
            ids[i] = result.IsSuccess ? result.Value : 0;
        }

        return ok;
    }

    private static void DestroyAll(ComputePipelineFactory factory, ulong[] ids)
    {
        for (int i = 0; i < ids.Length; i++)
        {
            Assert.True(factory.Destroy(ids[i]));
        }
    }
}
