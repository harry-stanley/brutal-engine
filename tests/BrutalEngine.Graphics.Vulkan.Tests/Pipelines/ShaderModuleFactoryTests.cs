using System;
using System.Collections.Generic;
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
/// The shader module factory: its rules over a scripted native seam (one call per module on every host, so the
/// occurrence-numbered fault rows hold everywhere), and the cooked test shaders on every suitable real adapter, through
/// one shared validated instance (<see cref="GpuResourceFixture"/>).
/// </summary>
public sealed unsafe class ShaderModuleFactoryTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    private const string CreateFailed = "vkCreateShaderModule failed";

    // A future format's value: the front end rejects it, the backend skips every entry that isn't SPIR-V.
    private const ShaderCodeFormat OtherFormat = (ShaderCodeFormat)1;

    // Four words that start like SPIR-V; the scripted seam never parses them.
    private static readonly byte[] _words = [0x03, 0x02, 0x23, 0x07, 0x00, 0x06, 0x01, 0x00, 1, 2, 3, 4, 5, 6, 7, 8];

    // A native result, the kind section 9 gives it for this call, and whether the gate is marked lost.
    public static TheoryData<VkResult, ErrorKind, bool> Failures => new()
    {
        { VkResult.ErrorInvalidShaderNV, ErrorKind.InvalidData, false },
        { VkResult.ErrorUnknown, ErrorKind.InvalidData, false },
        { VkResult.ErrorInitializationFailed, ErrorKind.InvalidData, false },
        { VkResult.ErrorOutOfHostMemory, ErrorKind.OutOfMemory, false },
        { VkResult.ErrorOutOfDeviceMemory, ErrorKind.OutOfMemory, false },
        { VkResult.ErrorDeviceLost, ErrorKind.Unavailable, true },
    };

    [Theory]
    [Trait("Category", "Gpu")]
    [InlineData(false)]
    [InlineData(true)]
    public void Create_CookedSpirv_Succeeds(bool misaligned)
    {
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        foreach (GpuResourceFixture.Gpu gpu in fixture.Gpus)
        {
            ShaderModuleFactory factory = new(gpu.Core, gpu.Gate);
            List<ulong> ids = [];
            foreach (string name in TestShaders.All)
            {
                ShaderModuleDescription description = TestShaders.Module(name, name);
                if (misaligned)
                {
                    description = description with { Code = new ShaderCode[] { new(ShaderCodeFormat.SpirV, Misaligned(TestShaders.Load(name))) } };
                }

                Result<ulong> result = factory.Create(description);

                Assert.True(result.IsSuccess, $"{gpu.Name} {name}: {result}");
                Assert.True(factory.Table.TryGet(result.Value, out ShaderModuleFactory.Entry entry));
                Assert.NotEqual(0, entry.Module.VkHandle);
                Assert.Equal(name, entry.Name);
                ids.Add(result.Value);
            }

            Assert.Equal(3, factory.Table.Count);
            foreach (ulong id in ids)
            {
                Assert.True(factory.Destroy(id));
            }

            Assert.Equal(0, factory.Table.Count);
        }

        Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
    }

    [Theory]
    [Trait("Category", "Gpu")]
    [InlineData(VkResult.ErrorInvalidShaderNV)]
    [InlineData(VkResult.ErrorUnknown)]
    public void Create_DriverRejects_IsInvalidData(VkResult code)
    {
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        foreach (GpuResourceFixture.Gpu gpu in fixture.Gpus)
        {
            VulkanFaultInjector faults = new();
            faults.FailNth(VulkanCall.CreateShaderModule, 1, code);
            VulkanCallGate gate = new() { Faults = faults };
            ShaderModuleFactory factory = new(gpu.Core, gate);

            Result<ulong> rejected = factory.Create(TestShaders.Module(TestShaders.Compute, "rejected"));

            Assert.Equal(new EngineError(ErrorKind.InvalidData, CreateFailed, (int)code), rejected.Error);
            Assert.False(gate.IsLost);
            Assert.Equal(0, factory.Table.Count);

            // The fault fired once: the same code then reaches the driver, which accepts it.
            Result<ulong> accepted = factory.Create(TestShaders.Module(TestShaders.Compute, "accepted"));
            Assert.True(accepted.IsSuccess, $"{gpu.Name}: {accepted}");
            Assert.True(factory.Destroy(accepted.Value));
        }

        Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Create_NoSpirvEntry_IsUnsupported(int otherEntries)
    {
        VulkanFaultInjector faults = new();
        faults.FailNth(VulkanCall.CreateShaderModule, 1, VkResult.ErrorOutOfHostMemory);
        RecordingModules native = new();
        ShaderModuleFactory factory = Factory(native, new VulkanCallGate { Faults = faults });
        var code = new ShaderCode[otherEntries];
        Array.Fill(code, new ShaderCode(OtherFormat, _words));

        Result<ulong> result = factory.Create(new ShaderModuleDescription { Code = code, DebugName = "no spir-v" });

        Assert.Equal(new EngineError(ErrorKind.Unsupported, "The shader module has no SPIR-V code, the only format the Vulkan backend consumes"), result.Error);
        Assert.Equal((0, 0), (native.CreateCalls, factory.Table.Count));
        Assert.Empty(native.ObjectNames);

        // Refused before the gate, so the fault is still pending for the next module with SPIR-V.
        Assert.Equal(ErrorKind.OutOfMemory, factory.Create(Module(_words)).Error.Kind);
    }

    // The SPIR-V entry alone, after another format's entry, and before one.
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(0, 2)]
    public void Create_SpirvEntry_PassesItsBytesOnly(int spirvIndex, int entries)
    {
        var code = new ShaderCode[entries];
        Array.Fill(code, new ShaderCode(OtherFormat, new byte[] { 9, 9, 9, 9 }));
        code[spirvIndex] = new ShaderCode(ShaderCodeFormat.SpirV, _words);
        RecordingModules native = new();
        ShaderModuleFactory factory = Factory(native);

        Result<ulong> result = factory.Create(new ShaderModuleDescription { Code = code, DebugName = "entry" });

        Assert.True(result.IsSuccess, result.ToString());
        Assert.Equal(1, native.CreateCalls);
        Assert.Equal(_words, native.LastCode);
        Assert.Equal((0u, (nint)0), native.LastHeader);
        Assert.True(factory.Table.TryGet(result.Value, out ShaderModuleFactory.Entry entry));
        Assert.Equal(new ShaderModuleFactory.Entry(native.LastCreated, "entry"), entry);
        Assert.Equal(1, factory.Table.Count);
    }

    // Byte offsets 0 to 3 into a pinned array, whose start is 8-byte aligned: only offset 0 is passed as it is.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Create_CodeOffset_PassesAlignedWords(int offset)
    {
        byte[] storage = GC.AllocateArray<byte>(_words.Length + 3, pinned: true);
        _words.CopyTo(storage, offset);
        RecordingModules native = new();

        Assert.True(Factory(native).Create(Module(storage.AsMemory(offset, _words.Length))).IsSuccess);

        Assert.True(native.LastCodeAligned);
        Assert.Equal(_words, native.LastCode);
        fixed (byte* start = storage)
        {
            Assert.Equal(offset == 0, native.LastCodePointer == (nint)start);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(6)]
    [InlineData(15)]
    public void Create_CodeNotWholeWords_ThrowsBeforeAnyCall(int length)
    {
        VulkanFaultInjector faults = new();
        faults.FailNth(VulkanCall.CreateShaderModule, 1, VkResult.ErrorOutOfHostMemory);
        RecordingModules native = new();
        ShaderModuleFactory factory = Factory(native, new VulkanCallGate { Faults = faults });

        ArgumentException error = Assert.Throws<ArgumentException>(() => factory.Create(Module(_words.AsMemory(0, length))));

        Assert.Equal("description", error.ParamName);
        Assert.Contains("whole, positive number of 4-byte words", error.Message, StringComparison.Ordinal);
        Assert.Equal((0, 0), (native.CreateCalls, factory.Table.Count));
        Assert.Equal(ErrorKind.OutOfMemory, factory.Create(Module(_words)).Error.Kind);
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public void Create_NativeFailure_ReturnsTheGatesError(VkResult code, ErrorKind kind, bool lost)
    {
        RecordingModules native = new() { Result = code };
        VulkanCallGate gate = new();
        ShaderModuleFactory factory = Factory(native, gate);

        Result<ulong> result = factory.Create(Module(_words, "failed"));

        Assert.Equal(new EngineError(kind, CreateFailed, (int)code), result.Error);
        Assert.Equal(lost, gate.IsLost);
        Assert.Equal((1, 0), (native.CreateCalls, factory.Table.Count));
        Assert.Empty(native.Destroyed);
        Assert.Empty(native.ObjectNames);
    }

    // Occurrence 1 makes no native call; occurrence 2 fails the second module after the first reached the driver.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Create_InjectedFault_SkipsTheCall(int occurrence)
    {
        VulkanFaultInjector faults = new();
        faults.FailNth(VulkanCall.CreateShaderModule, occurrence, VkResult.ErrorInvalidShaderNV);
        RecordingModules native = new();
        ShaderModuleFactory factory = Factory(native, new VulkanCallGate { Faults = faults });
        for (int i = 1; i < occurrence; i++)
        {
            Assert.True(factory.Create(Module(_words)).IsSuccess);
        }

        Result<ulong> result = factory.Create(Module(_words, "injected"));

        Assert.Equal(new EngineError(ErrorKind.InvalidData, CreateFailed, (int)VkResult.ErrorInvalidShaderNV), result.Error);
        Assert.Equal((occurrence - 1, occurrence - 1), (native.CreateCalls, factory.Table.Count));
        Assert.Empty(native.ObjectNames);
        Assert.True(factory.Create(Module(_words)).IsSuccess);
        Assert.Equal(occurrence, native.CreateCalls);
    }

    [Fact]
    public void Create_TableExhausted_DestroysTheNewModuleAndThrows()
    {
        RecordingModules native = new();
        ShaderModuleFactory factory = Factory(native, table: new ObjectTable<ShaderModuleFactory.Entry>(maxSlots: 1));
        Assert.True(factory.Create(Module(_words)).IsSuccess);

        Assert.Throws<InvalidOperationException>(() => factory.Create(Module(_words, "second")));

        Assert.Equal(2, native.CreateCalls);
        Assert.Equal([native.LastCreated], native.Destroyed);
        Assert.Equal(1, factory.Table.Count);
        Assert.Empty(native.ObjectNames);
    }

    [Fact]
    public void Create_Name_AppliedOnceToTheModule()
    {
        RecordingModules native = new();
        ShaderModuleFactory factory = Factory(native);

        ulong id = factory.Create(Module(_words, "sprite shader \u00E9")).Value;

        Assert.Equal([(VkObjectType.ShaderModule, (ulong)native.LastCreated.VkHandle, "sprite shader \u00E9")], native.ObjectNames);
        Assert.True(factory.Destroy(id));
        Assert.Single(native.ObjectNames);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("unnamed", false)]
    public void Create_NoNameOrNoNaming_NamesNothing(string? name, bool naming)
    {
        RecordingModules native = new();
        ShaderModuleFactory factory = Factory(native, naming: naming);

        ulong id = factory.Create(Module(_words, name)).Value;

        Assert.Empty(native.ObjectNames);
        Assert.True(factory.Table.TryGet(id, out ShaderModuleFactory.Entry entry));
        Assert.Equal(name, entry.Name);
    }

    // ASCII bytes before one character, then the bytes kept of a name that continues with "zz".
    [Theory]
    [InlineData(254, "\u20AC", 254)] // a 3-byte character straddling byte 255: dropped
    [InlineData(252, "\u20AC", 255)] // a 3-byte character ending at byte 254: kept, exactly the limit
    public void Create_LongName_IsCutAtACharacterBoundary(int prefix, string character, int expected)
    {
        string name = new string('a', prefix) + character + "zz";
        string kept = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(name), 0, expected);
        RecordingModules native = new();

        Assert.True(Factory(native).Create(Module(_words, name)).IsSuccess);

        Assert.Equal(kept, Assert.Single(native.ObjectNames).Name);
    }

    [Fact]
    public void Destroy_LiveId_DestroysTheModuleOnce()
    {
        RecordingModules native = new();
        ShaderModuleFactory factory = Factory(native);
        ulong first = factory.Create(Module(_words)).Value;
        VkShaderModule created = native.LastCreated;
        ulong second = factory.Create(Module(_words)).Value;

        Assert.True(factory.Destroy(first));
        Assert.False(factory.Destroy(first));

        Assert.Equal([created], native.Destroyed);
        Assert.False(factory.Table.TryGet(first, out _));
        Assert.True(factory.Table.TryGet(second, out _));
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(5UL)]
    [InlineData((1UL << 32) | 9)]
    public void Destroy_NeverIssuedId_DestroysNothing(ulong id)
    {
        RecordingModules native = new();
        ShaderModuleFactory factory = Factory(native);
        _ = factory.Create(Module(_words));

        Assert.False(factory.Destroy(id));

        Assert.Empty(native.Destroyed);
        Assert.Equal(1, factory.Table.Count);
    }

    [Fact]
    public void Constructor_NullArguments_Throw()
    {
        RecordingModules native = new();
        VulkanCallGate gate = new();
        DebugNames.Naming naming = new(true, gate, default);
        ObjectTable<ShaderModuleFactory.Entry> table = new();

        Assert.Throws<ArgumentNullException>("native", () => new ShaderModuleFactory(null!, naming, gate, table));
        Assert.Throws<ArgumentNullException>("naming", () => new ShaderModuleFactory(native, null!, gate, table));
        Assert.Throws<ArgumentNullException>("gate", () => new ShaderModuleFactory(native, naming, null!, table));
        Assert.Throws<ArgumentNullException>("table", () => new ShaderModuleFactory(native, naming, gate, null!));
        Assert.Throws<ArgumentNullException>("core", () => new ShaderModuleFactory(null!, gate));
    }

    // The bytes one past a pinned array's 8-byte-aligned start, so the factory's copy path runs.
    private static ReadOnlyMemory<byte> Misaligned(byte[] code)
    {
        byte[] storage = GC.AllocateArray<byte>(code.Length + 1, pinned: true);
        code.CopyTo(storage, 1);
        return storage.AsMemory(1, code.Length);
    }

    private static ShaderModuleDescription Module(ReadOnlyMemory<byte> code, string? name = null) =>
        new() { Code = new ShaderCode[] { new(ShaderCodeFormat.SpirV, code) }, DebugName = name };

    private static ShaderModuleFactory Factory(RecordingModules native, VulkanCallGate? gate = null, ObjectTable<ShaderModuleFactory.Entry>? table = null, bool naming = true)
    {
        gate ??= new VulkanCallGate();
        return new ShaderModuleFactory(native, new DebugNames.Naming(naming, gate, default), gate, table ?? new ObjectTable<ShaderModuleFactory.Entry>());
    }
}
