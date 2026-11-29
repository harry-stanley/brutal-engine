using System;
using System.Text;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

/// <summary>
/// The set layout factory: its rules over a scripted native seam (one call per layout on every host), and every binding
/// type on every suitable real adapter, through one shared validated instance (<see cref="GpuResourceFixture"/>).
/// PipelineLayoutFactoryTests checks the layouts against a cooked shader under validation.
/// </summary>
public sealed unsafe class SetLayoutFactoryTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    private const string CreateFailed = "vkCreateDescriptorSetLayout failed";

    // VkDescriptorType by BindingType value, from the Vulkan specification (BindingTypeMappingTests has the names).
    private static readonly int[] _descriptorTypes = [6, 7, 7, 2, 3, 0];

    // VkShaderStageFlags by the ShaderStages value 0 to 7, from the Vulkan specification.
    private static readonly uint[] _stageFlags = [0x0, 0x1, 0x10, 0x11, 0x20, 0x21, 0x30, 0x31];

    // A native result, the kind section 13 gives it (no override for this call), and whether the gate is marked lost.
    public static TheoryData<VkResult, ErrorKind, bool> Failures => new()
    {
        { VkResult.ErrorOutOfHostMemory, ErrorKind.OutOfMemory, false },
        { VkResult.ErrorOutOfDeviceMemory, ErrorKind.OutOfMemory, false },
        { VkResult.ErrorDeviceLost, ErrorKind.Unavailable, true },
        { VkResult.ErrorUnknown, ErrorKind.Native, false },
    };

    [Fact]
    [Trait("Category", "Gpu")]
    public void Create_EveryBindingType_Succeeds()
    {
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        BindGroupLayoutDescription[] descriptions =
        [
            Layout(Entries(6), "every type"),
            Layout(Entries(SetLayoutFactory.StackBindings + 1), "past the stack"),
            Layout([], "empty"),
        ];
        foreach (GpuResourceFixture.Gpu gpu in fixture.Gpus)
        {
            SetLayoutFactory factory = new(gpu.Core, gpu.Gate);
            foreach (BindGroupLayoutDescription description in descriptions)
            {
                Result<ulong> result = factory.Create(description);

                Assert.True(result.IsSuccess, $"{gpu.Name} {description.DebugName}: {result}");
                Assert.True(factory.Table.TryGet(result.Value, out SetLayoutFactory.Entry entry));
                Assert.NotEqual(0, entry.Layout.VkHandle);
                Assert.Equal(description.DebugName, entry.Name);
                Assert.True(factory.Destroy(result.Value));
            }

            Assert.Equal(0, factory.Table.Count);
        }

        Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
    }

    // Up to the stack's size and one past it, so both binding buffers are filled the same way.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(SetLayoutFactory.StackBindings)]
    [InlineData(SetLayoutFactory.StackBindings + 1)]
    public void Create_Entries_FillOneBindingEach(int count)
    {
        RecordingLayouts native = new();
        SetLayoutFactory factory = Factory(native);
        BindGroupLayoutEntry[] entries = Entries(count);

        Result<ulong> result = factory.Create(Layout(entries, "filled"));

        Assert.True(result.IsSuccess, result.ToString());
        Assert.Equal(1, native.CreateCalls);
        Assert.Equal((0u, (nint)0, count), native.LastSetHeader);
        Assert.Equal(count, native.LastBindings.Length);
        for (int i = 0; i < count; i++)
        {
            VkDescriptorSetLayoutBinding binding = native.LastBindings[i];
            BindGroupLayoutEntry entry = entries[i];
            Assert.Equal((entry.Binding, _descriptorTypes[(int)entry.Type], entry.Count, _stageFlags[(int)entry.Visibility]), (binding.Binding, (int)binding.DescriptorType, binding.DescriptorCount, (uint)binding.StageFlags));
            Assert.True(binding.ImmutableSamplers == null);
        }

        Assert.True(factory.Table.TryGet(result.Value, out SetLayoutFactory.Entry kept));
        Assert.Equal(new SetLayoutFactory.Entry(native.CreatedSets[0], "filled"), kept);
    }

    // Each field's rejected values, in the second entry after a valid first one.
    [Theory]
    [InlineData(-1, 1, 0, 1, "description.Entries.Binding")]
    [InlineData(int.MinValue, 1, 0, 1, "description.Entries.Binding")]
    [InlineData(3, 0, 0, 1, "description.Entries.Count")]
    [InlineData(3, -1, 0, 1, "description.Entries.Count")]
    [InlineData(3, 1, -1, 1, "type")]
    [InlineData(3, 1, 6, 1, "type")]
    [InlineData(3, 1, 0, 1 << 3, "stages")]
    [InlineData(3, 1, 0, int.MinValue, "stages")]
    public void Create_InvalidEntry_ThrowsBeforeAnyCall(int binding, int count, int type, int visibility, string parameter)
    {
        VulkanFaultInjector faults = new();
        faults.FailNth(VulkanCall.CreateDescriptorSetLayout, 1, VkResult.ErrorOutOfHostMemory);
        RecordingLayouts native = new();
        SetLayoutFactory factory = Factory(native, new VulkanCallGate { Faults = faults });
        BindGroupLayoutEntry[] entries = [new(0, ShaderStages.Compute, BindingType.UniformBuffer), new(binding, (ShaderStages)visibility, (BindingType)type, count)];

        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => factory.Create(Layout(entries)));

        Assert.Equal(parameter, error.ParamName);
        Assert.Equal((0, 0), (native.CreateCalls, factory.Table.Count));
        Assert.Equal(ErrorKind.OutOfMemory, factory.Create(Layout(entries[..1])).Error.Kind);
    }

    // The lowest valid binding number and count are accepted.
    [Fact]
    public void Create_BindingZeroCountOne_IsAccepted()
    {
        RecordingLayouts native = new();

        Assert.True(Factory(native).Create(Layout([new(0, ShaderStages.None, BindingType.Sampler, 1)])).IsSuccess);

        Assert.Equal((0, 0, 1, 0u), (native.LastBindings[0].Binding, (int)native.LastBindings[0].DescriptorType, native.LastBindings[0].DescriptorCount, (uint)native.LastBindings[0].StageFlags));
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public void Create_NativeFailure_ReturnsTheGatesError(VkResult code, ErrorKind kind, bool lost)
    {
        RecordingLayouts native = new() { Result = code };
        VulkanCallGate gate = new();
        SetLayoutFactory factory = Factory(native, gate);

        Result<ulong> result = factory.Create(Layout(Entries(2), "failed"));

        Assert.Equal(new EngineError(kind, CreateFailed, (int)code), result.Error);
        Assert.Equal(lost, gate.IsLost);
        Assert.Equal((1, 0), (native.CreateCalls, factory.Table.Count));
        Assert.Empty(native.Destroyed);
        Assert.Empty(native.ObjectNames);
    }

    // Occurrence 1 makes no native call; occurrence 2 fails the second layout after the first reached the driver.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Create_InjectedFault_SkipsTheCall(int occurrence)
    {
        VulkanFaultInjector faults = new();
        faults.FailNth(VulkanCall.CreateDescriptorSetLayout, occurrence, VkResult.ErrorOutOfDeviceMemory);
        RecordingLayouts native = new();
        SetLayoutFactory factory = Factory(native, new VulkanCallGate { Faults = faults });
        for (int i = 1; i < occurrence; i++)
        {
            Assert.True(factory.Create(Layout(Entries(1))).IsSuccess);
        }

        Result<ulong> result = factory.Create(Layout(Entries(1), "injected"));

        Assert.Equal(new EngineError(ErrorKind.OutOfMemory, CreateFailed, (int)VkResult.ErrorOutOfDeviceMemory), result.Error);
        Assert.Equal((occurrence - 1, occurrence - 1), (native.CreateCalls, factory.Table.Count));
        Assert.Empty(native.ObjectNames);
        Assert.True(factory.Create(Layout(Entries(1))).IsSuccess);
        Assert.Equal(occurrence, native.CreateCalls);
    }

    [Fact]
    public void Create_TableExhausted_DestroysTheNewLayoutAndThrows()
    {
        RecordingLayouts native = new();
        SetLayoutFactory factory = Factory(native, table: new ObjectTable<SetLayoutFactory.Entry>(maxSlots: 1));
        Assert.True(factory.Create(Layout(Entries(1))).IsSuccess);

        Assert.Throws<InvalidOperationException>(() => factory.Create(Layout(Entries(1), "second")));

        Assert.Equal(2, native.CreateCalls);
        Assert.Equal([(ulong)native.CreatedSets[1].VkHandle], native.Destroyed);
        Assert.Equal(1, factory.Table.Count);
        Assert.Empty(native.ObjectNames);
    }

    [Theory]
    [InlineData("sprite group \u00E9", true, 1)]
    [InlineData(null, true, 0)]
    [InlineData("", true, 0)]
    [InlineData("unnamed", false, 0)]
    public void Create_Name_AppliedOnceWhenGivenAndEnabled(string? name, bool naming, int names)
    {
        RecordingLayouts native = new();
        SetLayoutFactory factory = Factory(native, naming: naming);

        ulong id = factory.Create(Layout(Entries(1), name)).Value;

        Assert.Equal(names, native.ObjectNames.Count);
        if (names == 1)
        {
            Assert.Equal((VkObjectType.DescriptorSetLayout, (ulong)native.CreatedSets[0].VkHandle, name), native.ObjectNames[0]);
        }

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

        Assert.True(Factory(native).Create(Layout(Entries(1), name)).IsSuccess);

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
        SetLayoutFactory factory = Factory(native);
        ulong first = factory.Create(Layout(Entries(1))).Value;
        ulong second = factory.Create(Layout(Entries(1))).Value;
        ulong id = live ? first : neverIssued;

        Assert.Equal(live, factory.Destroy(id));
        Assert.False(factory.Destroy(id));

        Assert.Equal(live ? [(ulong)native.CreatedSets[0].VkHandle] : [], native.Destroyed);
        Assert.Equal(!live, factory.Table.TryGet(first, out _));
        Assert.True(factory.Table.TryGet(second, out _));
    }

    [Fact]
    public void Constructor_NullArguments_Throw()
    {
        RecordingLayouts native = new();
        VulkanCallGate gate = new();
        DebugNames.Naming naming = new(true, gate, default);
        ObjectTable<SetLayoutFactory.Entry> table = new();

        Assert.Throws<ArgumentNullException>("native", () => new SetLayoutFactory(null!, naming, gate, table));
        Assert.Throws<ArgumentNullException>("naming", () => new SetLayoutFactory(native, null!, gate, table));
        Assert.Throws<ArgumentNullException>("gate", () => new SetLayoutFactory(native, naming, null!, table));
        Assert.Throws<ArgumentNullException>("table", () => new SetLayoutFactory(native, naming, gate, null!));
        Assert.Throws<ArgumentNullException>("core", () => new SetLayoutFactory(null!, gate));
    }

    // count entries cycling through every binding type and stage set, with gaps in the binding numbers and counts 1 to 3.
    internal static BindGroupLayoutEntry[] Entries(int count)
    {
        var entries = new BindGroupLayoutEntry[count];
        for (int i = 0; i < count; i++)
        {
            entries[i] = new BindGroupLayoutEntry((i * 3) + 1, (ShaderStages)((i % 7) + 1), (BindingType)(i % 6), (i % 3) + 1);
        }

        return entries;
    }

    internal static BindGroupLayoutDescription Layout(BindGroupLayoutEntry[] entries, string? name = null) => new() { Entries = entries, DebugName = name };

    private static SetLayoutFactory Factory(RecordingLayouts native, VulkanCallGate? gate = null, ObjectTable<SetLayoutFactory.Entry>? table = null, bool naming = true)
    {
        gate ??= new VulkanCallGate();
        return new SetLayoutFactory(native, new DebugNames.Naming(naming, gate, default), gate, table ?? new ObjectTable<SetLayoutFactory.Entry>());
    }
}
