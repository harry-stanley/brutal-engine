using System;
using System.Text;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Shaders;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

/// <summary>
/// The pipeline layout factory: its rules over a scripted native seam (one call per layout on every host), and, on every
/// suitable real adapter through one shared validated instance (<see cref="GpuResourceFixture"/>), a layout of two set
/// layouts and a push-constant range that a compute pipeline from the cooked bindings shader accepts under validation.
/// </summary>
public sealed unsafe class PipelineLayoutFactoryTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    private const string CreateFailed = "vkCreatePipelineLayout failed";

    // A native result, the kind section 13 gives it (no override for this call), and whether the gate is marked lost.
    public static TheoryData<VkResult, ErrorKind, bool> Failures => new()
    {
        { VkResult.ErrorOutOfHostMemory, ErrorKind.OutOfMemory, false },
        { VkResult.ErrorOutOfDeviceMemory, ErrorKind.OutOfMemory, false },
        { VkResult.ErrorDeviceLost, ErrorKind.Unavailable, true },
        { VkResult.ErrorUnknown, ErrorKind.Native, false },
    };

    // What bindings.slang declares: set 0 with every binding type but the uniform buffer (two sampled textures), set 1
    // with the uniform buffer, and 8 bytes of push constants, all in the compute stage.
    private static BindGroupLayoutEntry[] Set0 =>
    [
        new(0, ShaderStages.Compute, BindingType.StorageBuffer),
        new(1, ShaderStages.Compute, BindingType.ReadOnlyStorageBuffer),
        new(2, ShaderStages.Compute, BindingType.SampledTexture, 2),
        new(3, ShaderStages.Compute, BindingType.Sampler),
        new(4, ShaderStages.Compute, BindingType.StorageTexture),
    ];

    private static BindGroupLayoutEntry[] Set1 => [new(0, ShaderStages.Compute, BindingType.UniformBuffer)];

    [Fact]
    [Trait("Category", "Gpu")]
    public void Create_SetsAndPushRange_Succeeds()
    {
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        foreach (GpuResourceFixture.Gpu gpu in fixture.Gpus)
        {
            SetLayoutFactory sets = new(gpu.Core, gpu.Gate);
            PipelineLayoutFactory factory = new(gpu.Core, sets.Table, gpu.Gate);
            ShaderModuleFactory modules = new(gpu.Core, gpu.Gate);
            ulong[] ids = [sets.Create(SetLayoutFactoryTests.Layout(Set0, "set 0")).Value, sets.Create(SetLayoutFactoryTests.Layout(Set1, "set 1")).Value];
            ulong module = modules.Create(TestShaders.Module(TestShaders.Compute, "bindings")).Value;

            Result<ulong> result = factory.Create(Description(2, new PushConstantRange(ShaderStages.Compute, 8), "bindings layout"), ids);

            Assert.True(result.IsSuccess, $"{gpu.Name}: {result}");
            Assert.True(factory.Table.TryGet(result.Value, out PipelineLayoutFactory.Entry entry));
            Assert.NotEqual(0, entry.Layout.VkHandle);
            Assert.Equal("bindings layout", entry.Name);

            // A pipeline from the shader accepts it: validation compares every binding's type and count and the push
            // range's stages and size with what the SPIR-V declares.
            Assert.True(modules.Table.TryGet(module, out ShaderModuleFactory.Entry shader));
            Assert.Equal(VkResult.Success, CreateAndDestroyComputePipeline(gpu.Core.Device, shader.Module, entry.Layout));
            Assert.True(modules.Destroy(module));
            Assert.True(sets.Destroy(ids[0]) && sets.Destroy(ids[1]));

            // No groups and no push constants make a layout too.
            Result<ulong> empty = factory.Create(Description(0, default, "empty"), []);
            Assert.True(empty.IsSuccess, $"{gpu.Name}: {empty}");
            Assert.True(factory.Destroy(result.Value) && factory.Destroy(empty.Value));
            Assert.Equal(0, factory.Table.Count);
        }

        Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
    }

    // Up to the stack's size and one past it; each set a distinct layout, so the order shows.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(PipelineLayoutFactory.StackSets)]
    [InlineData(PipelineLayoutFactory.StackSets + 1)]
    public void Create_Sets_GatheredInGroupOrder(int count)
    {
        RecordingLayouts native = new();
        (SetLayoutFactory sets, PipelineLayoutFactory factory) = Factories(native);
        ulong[] ids = SetLayouts(sets, count + 1)[1..];

        Result<ulong> result = factory.Create(Description(count, default, "sets"), ids);

        Assert.True(result.IsSuccess, result.ToString());
        Assert.Equal((0u, (nint)0, count), native.LastPipelineHeader);
        Assert.Equal(native.CreatedSets[1..], native.LastSets);
        Assert.Equal((0, true), (native.LastRanges.Ranges.Length, native.LastRanges.Null));
        Assert.True(factory.Table.TryGet(result.Value, out PipelineLayoutFactory.Entry entry));
        Assert.Equal(new PipelineLayoutFactory.Entry(native.LastPipelineLayout, "sets"), entry);
    }

    // VK_SHADER_STAGE_VERTEX_BIT 0x1, FRAGMENT_BIT 0x10, COMPUTE_BIT 0x20; size 4 is the smallest range, 0 declares none.
    [Theory]
    [InlineData(ShaderStages.Compute, 8, 0x20u)]
    [InlineData(ShaderStages.Vertex | ShaderStages.Fragment, 128, 0x11u)]
    [InlineData(ShaderStages.Vertex, 4, 0x1u)]
    [InlineData(ShaderStages.Vertex | ShaderStages.Fragment | ShaderStages.Compute, 256, 0x31u)]
    [InlineData(ShaderStages.None, 0, 0u)]
    [InlineData(ShaderStages.Fragment, 0, 0u)]
    public void Create_PushRange_OneRangeAtOffsetZero(ShaderStages stages, int size, uint flags)
    {
        RecordingLayouts native = new();
        (SetLayoutFactory sets, PipelineLayoutFactory factory) = Factories(native);

        Assert.True(factory.Create(Description(1, new PushConstantRange(stages, size)), SetLayouts(sets, 1)).IsSuccess);

        (VkPushConstantRange[] ranges, bool none) = native.LastRanges;
        Assert.Equal(size == 0, none);
        Assert.Equal(size == 0 ? 0 : 1, ranges.Length);
        if (size > 0)
        {
            Assert.Equal((flags, 0u, (uint)size), ((uint)ranges[0].StageFlags, ranges[0].Offset.Value, ranges[0].Size.Value));
        }
    }

    [Theory]
    [InlineData(-4, 0, "description.PushConstants.Size")]
    [InlineData(int.MinValue, 0, "description.PushConstants.Size")]
    [InlineData(8, 1 << 3, "stages")]
    [InlineData(8, -1, "stages")]
    public void Create_InvalidPushRange_ThrowsBeforeAnyCall(int size, int stages, string parameter)
    {
        (RecordingLayouts native, VulkanFaultInjector faults, SetLayoutFactory sets, PipelineLayoutFactory factory) = Faulted();
        ulong[] ids = SetLayouts(sets, 1);

        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => factory.Create(Description(1, new PushConstantRange((ShaderStages)(stages == 0 ? 4 : stages), size)), ids));

        Assert.Equal(parameter, error.ParamName);
        AssertNothingCalled(native, faults, factory, ids);
    }

    // Fewer and more ids than groups.
    [Theory]
    [InlineData(2, 1)]
    [InlineData(2, 3)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public void Create_IdCountDiffersFromGroups_ThrowsBeforeAnyCall(int groups, int ids)
    {
        (RecordingLayouts native, VulkanFaultInjector faults, SetLayoutFactory sets, PipelineLayoutFactory factory) = Faulted();
        ulong[] live = SetLayouts(sets, Math.Max(ids, 1));

        ArgumentException error = Assert.Throws<ArgumentException>(() => factory.Create(Description(groups, default), live.AsSpan(0, ids)));

        Assert.Equal("setLayouts", error.ParamName);
        Assert.Contains("one set layout id per bind group layout", error.Message, StringComparison.Ordinal);
        AssertNothingCalled(native, faults, factory, live[..1]);
    }

    // A zero, never-issued or destroyed id, first and after a live one.
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(0, 5)]
    [InlineData(1, (1L << 32) | 9)]
    [InlineData(0, -1)]
    [InlineData(1, -1)]
    public void Create_IdNotALiveSetLayout_ThrowsBeforeAnyCall(int position, long id)
    {
        (RecordingLayouts native, VulkanFaultInjector faults, SetLayoutFactory sets, PipelineLayoutFactory factory) = Faulted();
        ulong[] ids = SetLayouts(sets, 3);
        Assert.True(sets.Destroy(ids[2]));
        ulong[] given = [ids[0], ids[1]];
        given[position] = id == -1 ? ids[2] : (ulong)id;

        ArgumentException error = Assert.Throws<ArgumentException>(() => factory.Create(Description(2, default), given));

        Assert.Equal("setLayouts", error.ParamName);
        Assert.Contains($"setLayouts[{position}] isn't a live set layout of this device", error.Message, StringComparison.Ordinal);
        AssertNothingCalled(native, faults, factory, ids[..2]);
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public void Create_NativeFailure_ReturnsTheGatesError(VkResult code, ErrorKind kind, bool lost)
    {
        RecordingLayouts native = new();
        (SetLayoutFactory sets, _) = Factories(native);
        ulong[] ids = SetLayouts(sets, 1);
        RecordingLayouts failing = new() { Result = code };
        VulkanCallGate gate = new();
        PipelineLayoutFactory factory = new(failing, new DebugNames.Naming(true, gate, default), gate, sets.Table, new ObjectTable<PipelineLayoutFactory.Entry>());

        Result<ulong> result = factory.Create(Description(1, new PushConstantRange(ShaderStages.Vertex, 16), "failed"), ids);

        Assert.Equal(new EngineError(kind, CreateFailed, (int)code), result.Error);
        Assert.Equal(lost, gate.IsLost);
        Assert.Equal((1, 0), (failing.CreateCalls, factory.Table.Count));
        Assert.Empty(failing.Destroyed);
        Assert.Empty(failing.ObjectNames);
    }

    // Occurrence 1 makes no native call; occurrence 2 fails the second layout after the first reached the driver.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Create_InjectedFault_SkipsTheCall(int occurrence)
    {
        RecordingLayouts native = new();
        VulkanFaultInjector faults = new();
        (SetLayoutFactory sets, PipelineLayoutFactory factory) = Factories(native, new VulkanCallGate { Faults = faults });
        ulong[] ids = SetLayouts(sets, 1);
        faults.FailNth(VulkanCall.CreatePipelineLayout, occurrence, VkResult.ErrorOutOfHostMemory);
        for (int i = 1; i < occurrence; i++)
        {
            Assert.True(factory.Create(Description(1, default), ids).IsSuccess);
        }

        Result<ulong> result = factory.Create(Description(1, default, "injected"), ids);

        Assert.Equal(new EngineError(ErrorKind.OutOfMemory, CreateFailed, (int)VkResult.ErrorOutOfHostMemory), result.Error);
        Assert.Equal((1 + occurrence - 1, occurrence - 1), (native.CreateCalls, factory.Table.Count));
        Assert.True(factory.Create(Description(1, default), ids).IsSuccess);
        Assert.Equal(1 + occurrence, native.CreateCalls);
    }

    [Fact]
    public void Create_TableExhausted_DestroysTheNewLayoutAndThrows()
    {
        RecordingLayouts native = new();
        VulkanCallGate gate = new();
        SetLayoutFactory sets = new(native, new DebugNames.Naming(true, gate, default), gate, new ObjectTable<SetLayoutFactory.Entry>());
        PipelineLayoutFactory factory = new(native, new DebugNames.Naming(true, gate, default), gate, sets.Table, new ObjectTable<PipelineLayoutFactory.Entry>(maxSlots: 1));
        Assert.True(factory.Create(Description(0, default), []).IsSuccess);

        Assert.Throws<InvalidOperationException>(() => factory.Create(Description(0, default, "second"), []));

        Assert.Equal(2, native.CreateCalls);
        Assert.Equal([(ulong)native.LastPipelineLayout.VkHandle], native.Destroyed);
        Assert.Equal(1, factory.Table.Count);
        Assert.Empty(native.ObjectNames);
    }

    [Theory]
    [InlineData("sprite layout \u00E9", true, 1)]
    [InlineData(null, true, 0)]
    [InlineData("", true, 0)]
    [InlineData("unnamed", false, 0)]
    public void Create_Name_AppliedOnceWhenGivenAndEnabled(string? name, bool naming, int names)
    {
        RecordingLayouts native = new();
        VulkanCallGate gate = new();
        PipelineLayoutFactory factory = new(native, new DebugNames.Naming(naming, gate, default), gate, new ObjectTable<SetLayoutFactory.Entry>(), new ObjectTable<PipelineLayoutFactory.Entry>());

        ulong id = factory.Create(Description(0, default, name), []).Value;

        Assert.Equal(names, native.ObjectNames.Count);
        if (names == 1)
        {
            Assert.Equal((VkObjectType.PipelineLayout, (ulong)native.LastPipelineLayout.VkHandle, name), native.ObjectNames[0]);
        }

        Assert.True(factory.Table.TryGet(id, out PipelineLayoutFactory.Entry entry));
        Assert.Equal(name, entry.Name);
        Assert.True(factory.Destroy(id));
        Assert.Equal(names, native.ObjectNames.Count);
    }

    // ASCII bytes before one character, then the bytes kept of a name that continues with "zz".
    [Theory]
    [InlineData(254, "\u20AC", 254)] // a 3-byte character straddling byte 255: dropped
    [InlineData(252, "\u20AC", 255)] // a 3-byte character ending at byte 254: kept, exactly the limit
    public void Create_LongName_IsCutAtACharacterBoundary(int prefix, string character, int expected)
    {
        string name = new string('a', prefix) + character + "zz";
        RecordingLayouts native = new();
        (_, PipelineLayoutFactory factory) = Factories(native);

        Assert.True(factory.Create(Description(0, default, name), []).IsSuccess);

        Assert.Equal(Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(name), 0, expected), Assert.Single(native.ObjectNames).Name);
    }

    [Theory]
    [InlineData(0UL, false)]
    [InlineData(5UL, false)]
    [InlineData((1UL << 32) | 9, false)]
    [InlineData(0UL, true)]
    public void Destroy_DestroysALiveLayoutOnce(ulong neverIssued, bool live)
    {
        RecordingLayouts native = new();
        (_, PipelineLayoutFactory factory) = Factories(native);
        ulong first = factory.Create(Description(0, default), []).Value;
        VkPipelineLayout created = native.LastPipelineLayout;
        ulong second = factory.Create(Description(0, default), []).Value;
        ulong id = live ? first : neverIssued;

        Assert.Equal(live, factory.Destroy(id));
        Assert.False(factory.Destroy(id));

        Assert.Equal(live ? [(ulong)created.VkHandle] : [], native.Destroyed);
        Assert.Equal(!live, factory.Table.TryGet(first, out _));
        Assert.True(factory.Table.TryGet(second, out _));
    }

    [Fact]
    public void Constructor_NullArguments_Throw()
    {
        RecordingLayouts native = new();
        VulkanCallGate gate = new();
        DebugNames.Naming naming = new(true, gate, default);
        ObjectTable<SetLayoutFactory.Entry> sets = new();
        ObjectTable<PipelineLayoutFactory.Entry> table = new();

        Assert.Throws<ArgumentNullException>("native", () => new PipelineLayoutFactory(null!, naming, gate, sets, table));
        Assert.Throws<ArgumentNullException>("naming", () => new PipelineLayoutFactory(native, null!, gate, sets, table));
        Assert.Throws<ArgumentNullException>("gate", () => new PipelineLayoutFactory(native, naming, null!, sets, table));
        Assert.Throws<ArgumentNullException>("setLayouts", () => new PipelineLayoutFactory(native, naming, gate, null!, table));
        Assert.Throws<ArgumentNullException>("table", () => new PipelineLayoutFactory(native, naming, gate, sets, null!));
        Assert.Throws<ArgumentNullException>("core", () => new PipelineLayoutFactory(null!, sets, gate));
    }

    // The front end's handles never reach the factory: only the group count matters, so default handles stand in.
    private static PipelineLayoutDescription Description(int groups, PushConstantRange push, string? name = null) =>
        new() { BindGroupLayouts = new BindGroupLayoutHandle[groups], PushConstants = push, DebugName = name };

    private static ulong[] SetLayouts(SetLayoutFactory sets, int count)
    {
        ulong[] ids = new ulong[count];
        for (int i = 0; i < count; i++)
        {
            ids[i] = sets.Create(SetLayoutFactoryTests.Layout(SetLayoutFactoryTests.Entries(1))).Value;
        }

        return ids;
    }

    private static (SetLayoutFactory Sets, PipelineLayoutFactory Factory) Factories(RecordingLayouts native, VulkanCallGate? gate = null)
    {
        gate ??= new VulkanCallGate();
        DebugNames.Naming naming = new(true, gate, default);
        SetLayoutFactory sets = new(native, naming, gate, new ObjectTable<SetLayoutFactory.Entry>());
        return (sets, new PipelineLayoutFactory(native, naming, gate, sets.Table, new ObjectTable<PipelineLayoutFactory.Entry>()));
    }

    // A pipeline layout fault armed after the set layouts exist, so a check that throws first must leave it pending.
    private static (RecordingLayouts Native, VulkanFaultInjector Faults, SetLayoutFactory Sets, PipelineLayoutFactory Factory) Faulted()
    {
        RecordingLayouts native = new();
        VulkanFaultInjector faults = new();
        (SetLayoutFactory sets, PipelineLayoutFactory factory) = Factories(native, new VulkanCallGate { Faults = faults });
        return (native, faults, sets, factory);
    }

    // No pipeline layout call ran and nothing was added; the armed fault is still pending for the next valid creation.
    private static void AssertNothingCalled(RecordingLayouts native, VulkanFaultInjector faults, PipelineLayoutFactory factory, ulong[] liveIds)
    {
        int calls = native.CreateCalls;
        Assert.Equal(0, native.LastPipelineLayout.VkHandle);
        Assert.Equal(0, factory.Table.Count);
        faults.FailNth(VulkanCall.CreatePipelineLayout, 1, VkResult.ErrorOutOfHostMemory);
        Assert.Equal(ErrorKind.OutOfMemory, factory.Create(Description(liveIds.Length, default), liveIds).Error.Kind);
        Assert.Equal(calls, native.CreateCalls);
    }

    // vkCreateComputePipelines with the module's entry point on the layout, then vkDestroyPipeline; returns the creation's
    // result. Slang names every entry point it emits "main", whatever the source calls it.
    private static VkResult CreateAndDestroyComputePipeline(Device device, VkShaderModule module, VkPipelineLayout layout)
    {
        // Sound: the entry point name is a UTF-8 literal with its NUL, and the create info a local, both valid for the call.
        fixed (byte* entry = "main\0"u8)
        {
            VkComputePipelineCreateInfo info = new()
            {
                Stage = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.ComputeBit, Module = module, Name = entry },
                Layout = layout,
            };
            VkPipeline pipeline = default;
            VkResult result = device.PInvoke.vkCreateComputePipelines.Invoke(device.Handle, default, 1, &info, null, &pipeline);
            if (result == VkResult.Success)
            {
                device.PInvoke.vkDestroyPipeline.Invoke(device.Handle, pipeline, null);
            }

            return result;
        }
    }
}
