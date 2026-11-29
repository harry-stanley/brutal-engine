using System;
using System.Linq;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

/// <summary>
/// The pipeline cache: one per device, passed to every pipeline creation and destroyed once, on every suitable real
/// adapter through one shared validated instance (<see cref="GpuResourceFixture"/>) with a counting seam over the real
/// calls, and its rules over a scripted seam (one call per creation on every host).
/// </summary>
public sealed class PipelineCacheTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    private const string CreateFailed = "vkCreatePipelineCache failed";

    // VK_STRUCTURE_TYPE_PIPELINE_CACHE_CREATE_INFO.
    private const int CacheCreateInfoType = 17;

    // A native result, the kind section 13 gives it (no override for this call), and whether the gate is marked lost.
    public static TheoryData<VkResult, ErrorKind, bool> Failures => new()
    {
        { VkResult.ErrorOutOfHostMemory, ErrorKind.OutOfMemory, false },
        { VkResult.ErrorOutOfDeviceMemory, ErrorKind.OutOfMemory, false },
        { VkResult.ErrorDeviceLost, ErrorKind.Unavailable, true },
        { VkResult.ErrorUnknown, ErrorKind.Native, false },
    };

    // Three compute and three graphics pipelines, interleaved, through one cache that the counting seam saw created
    // once and given to every creation, then destroyed once by Dispose.
    [Fact]
    [Trait("Category", "Gpu")]
    public void OnePerDevice_PassedToEveryCreation()
    {
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        foreach (GpuResourceFixture.Gpu gpu in fixture.Gpus)
        {
            RecordingPipelines native = new() { Inner = new PipelineCache.NativePipelines(gpu.Core.Device) };
            RealPipelines real = new(gpu.Core, gpu.Gate, native);
            ComputePipelineFactory compute = real.ComputeFactory();
            GraphicsPipelineFactory graphics = real.GraphicsFactory();
            ulong[] ids = new ulong[6];
            for (int i = 0; i < ids.Length; i++)
            {
                Result<ulong> created = i % 2 == 0
                    ? compute.Create(ComputePipelineFactoryTests.Description("compute"), real.ComputeLayout, real.Compute)
                    : graphics.Create(GraphicsPipelineFactoryTests.FullState("graphics"), real.GraphicsObjects);
                Assert.True(created.IsSuccess, $"{gpu.Name}: {created}");
                ids[i] = created.Value;
            }

            Assert.Equal(1, native.CacheCreateCalls);
            Assert.NotEqual(0, native.CreatedCache.VkHandle);
            Assert.Equal(native.CreatedCache, real.Cache.Handle);
            Assert.Equal((3, 3), (native.ComputeCalls, native.GraphicsCalls));
            Assert.Equal(Enumerable.Repeat(native.CreatedCache, 6), native.CachesGiven);
            for (int i = 0; i < ids.Length; i++)
            {
                Assert.True(i % 2 == 0 ? compute.Destroy(ids[i]) : graphics.Destroy(ids[i]));
            }

            Assert.Empty(native.DestroyedCaches);
            real.Dispose();
            real.Cache.Dispose();
            Assert.Equal([native.CreatedCache], native.DestroyedCaches);
            Assert.Equal(1, native.CacheCreateCalls);
        }

        Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
    }

    // The real calls hand the device's cache to the driver: after one creation through the factory over the real seam,
    // the cache holds pipeline data. Only a driver that writes pipelines into caches can show it, so a control first
    // creates the same pipeline with a raw call into a fresh cache; an adapter whose control cache doesn't grow (llvmpipe
    // keeps no pipeline data) can't prove it, and the row says so. With no adapter able to, the row is skipped with
    // that reason rather than passing.
    [Fact]
    [Trait("Category", "Gpu")]
    public unsafe void Create_ThroughTheRealCalls_FillsTheDeviceCache()
    {
        (long errors, long warnings) = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        int proved = 0;
        foreach (GpuResourceFixture.Gpu gpu in fixture.Gpus)
        {
            using RealPipelines real = new(gpu.Core, gpu.Gate);
            Device device = gpu.Core.Device;
            Assert.True(real.Modules.Table.TryGet(real.Compute, out ShaderModuleFactory.Entry module));
            Assert.True(real.Layouts.Table.TryGet(real.ComputeLayout, out PipelineLayoutFactory.Entry layout));
            (nuint controlBefore, nuint controlAfter) = Control(device, module.Module, layout.Layout);
            if (controlAfter <= controlBefore)
            {
                TestContext.Current.TestOutputHelper?.WriteLine($"{gpu.Name}: can't prove it, a raw creation leaves a fresh cache at {controlBefore} -> {controlAfter} bytes");
                continue;
            }

            ComputePipelineFactory factory = real.ComputeFactory();
            nuint before = DataSize(device, real.Cache.Handle);
            Result<ulong> created = factory.Create(ComputePipelineFactoryTests.Description("cached"), real.ComputeLayout, real.Compute);
            nuint after = DataSize(device, real.Cache.Handle);

            Assert.True(created.IsSuccess, $"{gpu.Name}: {created}");
            Assert.True(factory.Destroy(created.Value));
            Assert.True(after > before, $"{gpu.Name}: the device cache stayed at {before} -> {after} bytes, while the control grew {controlBefore} -> {controlAfter}");
            TestContext.Current.TestOutputHelper?.WriteLine($"{gpu.Name}: device cache {before} -> {after} bytes (control {controlBefore} -> {controlAfter})");
            proved++;
        }

        Assert.Equal((errors, warnings), (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
        if (proved == 0)
        {
            Assert.Skip("No adapter's driver writes pipeline data into a pipeline cache, so none can show the cache reaching the driver.");
        }
    }

    // In memory only in M1: no flags, no chain and no initial data.
    [Fact]
    public unsafe void Create_InfoHasNoInitialData()
    {
        ScriptedPipelines scripted = new();

        VkPipelineCacheCreateInfo info = scripted.Native.LastCacheInfo;
        Assert.Equal(CacheCreateInfoType, *(int*)&info);
        Assert.True(info.Next == null);
        Assert.Equal(0u, (uint)info.Flags);
        Assert.Equal((nuint)0, info.InitialDataSize);
        Assert.True(info.InitialData == null);
        Assert.Equal(1, scripted.Native.CacheCreateCalls);
        Assert.Equal(RecordingPipelines.FirstHandle, scripted.Cache.Handle.VkHandle);
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public void Create_NativeFailure_ReturnsTheGatesError(VkResult code, ErrorKind kind, bool lost)
    {
        RecordingPipelines native = new() { CacheResult = code };
        VulkanCallGate gate = new();

        Result<PipelineCache> result = PipelineCache.Create(native, new DebugNames.Naming(true, gate, default), gate);

        Assert.Equal(new EngineError(kind, CreateFailed, (int)code), result.Error);
        Assert.Equal(lost, gate.IsLost);
        Assert.Equal(1, native.CacheCreateCalls);
        Assert.Empty(native.DestroyedCaches);
    }

    // An injected fault replaces the call: the seam never sees it, and the next creation reaches it.
    [Fact]
    public void Create_InjectedFault_SkipsTheCall()
    {
        RecordingPipelines native = new();
        VulkanFaultInjector faults = new();
        VulkanCallGate gate = new() { Faults = faults };
        DebugNames.Naming naming = new(true, gate, default);
        faults.FailNth(VulkanCall.CreatePipelineCache, 1, VkResult.ErrorDeviceLost);

        Result<PipelineCache> result = PipelineCache.Create(native, naming, gate);

        Assert.Equal(new EngineError(ErrorKind.Unavailable, CreateFailed, (int)VkResult.ErrorDeviceLost), result.Error);
        Assert.True(gate.IsLost);
        Assert.Equal(0, native.CacheCreateCalls);
        Assert.True(PipelineCache.Create(native, naming, gate).IsSuccess);
        Assert.Equal(1, native.CacheCreateCalls);
    }

    [Fact]
    public void Dispose_DestroysTheCacheOnce_ThenHandleThrows()
    {
        ScriptedPipelines scripted = new();
        VkPipelineCache handle = scripted.Cache.Handle;

        scripted.Cache.Dispose();
        scripted.Cache.Dispose();

        Assert.Equal([handle], scripted.Native.DestroyedCaches);
        Assert.Throws<ObjectDisposedException>(() => scripted.Cache.Handle);
    }

    // A disposed cache makes no pipeline: the factory throws before any native call, and an armed fault stays pending.
    [Fact]
    public void Create_DisposedCache_ComputeThrowsBeforeAnyCall()
    {
        ScriptedPipelines scripted = new();
        ComputePipelineFactory compute = scripted.ComputeFactory();
        scripted.Cache.Dispose();
        scripted.Faults.FailNth(VulkanCall.CreateComputePipelines, 1, VkResult.ErrorOutOfHostMemory);

        Assert.Throws<ObjectDisposedException>(() => compute.Create(ComputePipelineFactoryTests.Description(null), scripted.Layout, scripted.Compute));

        Assert.Equal(0, scripted.Native.ComputeCalls);
        Assert.Equal(0, compute.Table.Count);
        Assert.True(scripted.Gate.TryTakeFault(VulkanCall.CreateComputePipelines, out _));
    }

    // A raw creation of the compute pipeline into a fresh cache: its data size before and after.
    private static unsafe (nuint Before, nuint After) Control(Device device, VkShaderModule module, VkPipelineLayout layout)
    {
        VkPipelineCacheCreateInfo cacheInfo = new();
        VkPipelineCache cache = default;
        Assert.Equal(VkResult.Success, device.PInvoke.vkCreatePipelineCache.Invoke(device.Handle, &cacheInfo, null, &cache));
        try
        {
            nuint before = DataSize(device, cache);

            // Sound: the entry point is a UTF-8 literal with its NUL, and the create info and handle are locals, all
            // valid for the call.
            fixed (byte* entry = "main\0"u8)
            {
                VkComputePipelineCreateInfo info = new()
                {
                    Stage = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.ComputeBit, Module = module, Name = entry },
                    Layout = layout,
                };
                VkPipeline pipeline = default;
                Assert.Equal(VkResult.Success, device.PInvoke.vkCreateComputePipelines.Invoke(device.Handle, cache, 1, &info, null, &pipeline));
                device.PInvoke.vkDestroyPipeline.Invoke(device.Handle, pipeline, null);
            }

            return (before, DataSize(device, cache));
        }
        finally
        {
            device.PInvoke.vkDestroyPipelineCache.Invoke(device.Handle, cache, null);
        }
    }

    // vkGetPipelineCacheData with no buffer: the size of the cache's data.
    private static unsafe nuint DataSize(Device device, VkPipelineCache cache)
    {
        nuint size = 0;
        Assert.Equal(VkResult.Success, device.PInvoke.vkGetPipelineCacheData.Invoke(device.Handle, cache, &size, null));
        return size;
    }

    [Fact]
    public void Create_NullArguments_Throw()
    {
        RecordingPipelines native = new();
        VulkanCallGate gate = new();
        DebugNames.Naming naming = new(true, gate, default);

        Assert.Throws<ArgumentNullException>("native", () => PipelineCache.Create(null!, naming, gate));
        Assert.Throws<ArgumentNullException>("naming", () => PipelineCache.Create(native, null!, gate));
        Assert.Throws<ArgumentNullException>("gate", () => PipelineCache.Create(native, naming, null!));
        Assert.Throws<ArgumentNullException>("core", () => PipelineCache.Create(null!, gate));
        Assert.Equal(0, native.CacheCreateCalls);
    }
}
