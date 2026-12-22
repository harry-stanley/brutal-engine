using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Instances;
using BrutalEngine.Graphics.Vulkan.Swapchains;
using BrutalEngine.Graphics.Vulkan.Tests.Adapters;
using BrutalEngine.Graphics.Vulkan.Tests.DeviceCreation;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Recording;
using BrutalEngine.Graphics.Vulkan.Tests.Shaders;
using BrutalEngine.Graphics.Vulkan.Tests.Swapchains;
using BrutalEngine.Graphics.Vulkan.Tests.Timing;
using BrutalEngine.Graphics.Vulkan.Tests.Validation;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.DeviceLoss;

/// <summary>
/// docs/design/graphics-vulkan.md section 12, "What forces it": <c>VK_ERROR_DEVICE_LOST</c> injected at every
/// <see cref="VulkanCall"/>, each reached by a scenario of its own, comes back as the contract's loss value, marks the
/// device lost, and leaves a clean disposal (validation clean, nothing left in VMA or the tracking allocator); and
/// <c>VK_TIMEOUT</c> at the two waits comes back as <see cref="ErrorKind.Timeout"/> and takes the abandon path. The calls
/// a device makes while it is created go through <c>VulkanBackend.CreateDevice</c>, whose rollback is their disposal;
/// the rest run on a test device per adapter that presents to the collection's surface.
/// </summary>
[Trait("Category", "Gpu")]
[Collection(nameof(SharedRawSurface))]
public sealed class LossInjectionTests(VulkanSwapchainTests.SurfaceFixture fixture)
{
    private const string Abandoned = "device abandoned after a GPU timeout: native objects leaked";

    // The calls a device creation makes, in its order: the instance's, the adapter read's, the core's, then the device's
    // own parts. A loss at any of them fails the creation, which destroys what it had made.
    private static readonly VulkanCall[] _creationRows =
    [
        VulkanCall.EnumerateInstanceExtensionProperties, VulkanCall.EnumerateInstanceLayerProperties, VulkanCall.CreateInstance,
        VulkanCall.CreateDebugUtilsMessenger, VulkanCall.EnumerateDeviceExtensionProperties, VulkanCall.GetSurfaceSupport,
        VulkanCall.CreateDevice, VulkanCall.CreateVmaAllocator, VulkanCall.CreatePipelineCache, VulkanCall.CreateCommandPool,
        VulkanCall.AllocateCommandBuffers, VulkanCall.CreateFence, VulkanCall.CreateQueryPool,
    ];

    // The calls a live device makes: each row makes what the call needs, then returns the member call the loss is
    // injected into, which answers with what the member returned.
    private static readonly Dictionary<VulkanCall, Func<LossScene, Func<Answer>>> _deviceRows = new()
    {
        [VulkanCall.GetImageFormatProperties2] = s => () => s.Made(BackendObjectKind.Texture, s.Backend.CreateTexture(LossScene.Target)),
        [VulkanCall.GetSurfaceCapabilities] = SwapchainRow,
        [VulkanCall.GetSurfaceFormats] = SwapchainRow,
        [VulkanCall.GetSurfacePresentModes] = SwapchainRow,
        [VulkanCall.CreateSwapchain] = SwapchainRow,
        [VulkanCall.GetSwapchainImages] = SwapchainRow,
        [VulkanCall.CreateSemaphore] = SwapchainRow,
        [VulkanCall.AcquireNextImage] = s =>
        {
            _ = s.Swapchain();
            return () => new Answer(Status: s.OpenAndAcquire().Status);
        },
        [VulkanCall.QueuePresent] = s =>
        {
            _ = s.Swapchain();
            return () => new Answer(Status: s.Present().Status);
        },
        [VulkanCall.WaitForPresentFence] = s =>
        {
            s.PresentFrame();
            return () => Answer.Of(s.Backend.WaitIdle());
        },
        [VulkanCall.WaitForFences] = s =>
        {
            s.SubmitFrame();
            return () => Answer.Of(s.Backend.WaitForFrame(0));
        },
        [VulkanCall.GetFenceStatus] = s =>
        {
            s.SubmitFrame();
            return () => s.Backend.IsFrameComplete(0) is { IsSuccess: false } failed ? new Answer(failed.Error) : new Answer(Value: true);
        },
        [VulkanCall.ResetCommandPool] = s => () => Answer.Of(s.Backend.BeginFrame(0)),
        [VulkanCall.ResetDescriptorPool] = s =>
        {
            // A frame bind group, so slot 0 has a frame pool for its next opening to reset.
            (BindGroupLayoutHandle layout, BindGroupEntry[] entries) = s.UniformGroup();
            Assert.True(s.Backend.BeginFrame(0).IsSuccess, s.D.Name);
            _ = s.D.Created(s.Backend.CreateBindGroup(new BindGroupDescription { Layout = layout, Entries = entries, Lifetime = BindGroupLifetime.Frame }));
            Assert.True(s.Backend.Execute(GraphicsInternals.NewFramePlan(0, 0, [], [])).IsSuccess && s.Backend.WaitForFrame(0).IsSuccess, s.D.Name);
            return () => Answer.Of(s.Backend.BeginFrame(0));
        },
        [VulkanCall.BeginCommandBuffer] = s => () => Answer.Of(s.Execute()),
        [VulkanCall.EndCommandBuffer] = s => () => Answer.Of(s.Execute()),
        [VulkanCall.ResetFences] = s => () => Answer.Of(s.Execute()),
        [VulkanCall.QueueSubmit2] = s => () => Answer.Of(s.Execute()),
        [VulkanCall.DeviceWaitIdle] = s => () => Answer.Of(s.Backend.WaitIdle()),
        [VulkanCall.CreateBuffer] = s => () => s.Made(s.Backend.CreateBuffer(LossScene.UniformBuffer, BackendMemory.HostUpload)),
        [VulkanCall.CreateImage] = s => () => s.Made(BackendObjectKind.Texture, s.Backend.CreateTexture(LossScene.Target)),
        [VulkanCall.CreateImageView] = s =>
        {
            TextureViewDescription view = new() { Texture = s.D.Handles.Texture(s.Texture()) };
            return () => s.Made(BackendObjectKind.TextureView, s.Backend.CreateTextureView(view));
        },
        [VulkanCall.CreateSampler] = s => () => s.Made(BackendObjectKind.Sampler, s.Backend.CreateSampler(new SamplerDescription { MinFilter = Filter.Linear })),
        [VulkanCall.CreateDescriptorSetLayout] = s => () => s.Made(BackendObjectKind.BindGroupLayout, s.Backend.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = (BindGroupLayoutEntry[])[new(0, ShaderStages.Fragment, BindingType.Sampler)] })),
        [VulkanCall.CreateDescriptorPool] = BindGroupRow,
        [VulkanCall.AllocateDescriptorSets] = BindGroupRow,
        [VulkanCall.FreeDescriptorSets] = s =>
        {
            (BindGroupLayoutHandle layout, BindGroupEntry[] entries) = s.UniformGroup();
            ulong group = s.D.Created(s.Backend.CreateBindGroup(new BindGroupDescription { Layout = layout, Entries = entries }));
            return () =>
            {
                s.Backend.Destroy(BackendObjectKind.BindGroup, group);
                return Answer.None;
            };
        },
        [VulkanCall.CreateShaderModule] = s => () => s.Made(BackendObjectKind.ShaderModule, s.Backend.CreateShaderModule(TestShaders.Module(TestShaders.Fragment))),
        [VulkanCall.CreatePipelineLayout] = s => () => s.Made(BackendObjectKind.PipelineLayout, s.Backend.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = ReadOnlyMemory<BindGroupLayoutHandle>.Empty })),
        [VulkanCall.CreateGraphicsPipelines] = s =>
        {
            GraphicsPipelineDescription triangle = s.Triangle();
            return () => s.Made(BackendObjectKind.GraphicsPipeline, s.Backend.CreateGraphicsPipeline(triangle));
        },
        [VulkanCall.CreateComputePipelines] = s =>
        {
            ComputePipelineDescription compute = s.Compute();
            return () => s.Made(BackendObjectKind.ComputePipeline, s.Backend.CreateComputePipeline(compute));
        },
        [VulkanCall.GetQueryPoolResults] = s =>
        {
            using (PlanBuilder plan = QueryPoolsTests.Passes(1))
            {
                s.SubmitFrame(plan.Commands);
            }

            Assert.True(s.Backend.WaitForFrame(0).IsSuccess, s.D.Name);
            return () => new Answer(Value: s.Backend.TryReadTimestamps(0, new ulong[2]));
        },
        [VulkanCall.SetDebugUtilsObjectName] = s =>
        {
            ulong buffer = s.Buffer();
            return () =>
            {
                s.Backend.SetDebugName(BackendObjectKind.Buffer, buffer, "lost"u8);
                return Answer.None;
            };
        },
    };

    public static TheoryData<string> Calls => new(Rows.Select(call => call.ToString()));

    private static IEnumerable<VulkanCall> Rows => _creationRows.Concat(_deviceRows.Keys);

    [Theory]
    [MemberData(nameof(Calls))]
    public void EveryCall_DeviceLost_IsDetected(string callName)
    {
        VulkanCall call = Enum.Parse<VulkanCall>(callName);
        if (_creationRows.Contains(call))
        {
            CreationLoss(call);
            return;
        }

        // The contract's loss value: the swapchain status from acquire and present, false from a timestamp read, nothing
        // from a void member, and otherwise Unavailable with the loss code and the call's own message.
        Answer expected = call switch
        {
            VulkanCall.AcquireNextImage or VulkanCall.QueuePresent => new Answer(Status: SwapchainStatus.DeviceLost),
            VulkanCall.GetQueryPoolResults => new Answer(Value: false),
            VulkanCall.FreeDescriptorSets or VulkanCall.SetDebugUtilsObjectName => Answer.None,
            _ => new Answer(VkCheck.Error(VkResult.ErrorDeviceLost, call)),
        };
        OnEveryAdapter(call, (d, scene) =>
        {
            Func<Answer> member = _deviceRows[call](scene);
            VulkanFaultInjector faults = new();
            faults.FailNth(call, 1, VkResult.ErrorDeviceLost);
            d.Gate.Faults = faults;

            Answer answer = member();

            bool reached = !VulkanDeviceTests.StillArmed(faults, call);
            d.Gate.Faults = null;
            Assert.True(reached, $"{d.Name}: {call} wasn't reached");
            Assert.Equal(expected, answer);
            Assert.True(d.Gate.IsLost && !d.Gate.LostTimedOut, $"{d.Name}: the loss at {call} didn't mark the device lost");
        });
    }

    [Theory]
    [InlineData(nameof(VulkanCall.WaitForFences))]
    [InlineData(nameof(VulkanCall.WaitForPresentFence))]
    public void Waits_Timeout_Abandons(string callName)
    {
        if (callName == nameof(VulkanCall.WaitForFences))
        {
            FenceTimeout();
        }
        else
        {
            PresentFenceTimeout();
        }
    }

    [Fact]
    public void EveryMember_HasRow()
    {
        VulkanCall[] missing = [.. Enum.GetValues<VulkanCall>().Where(call => !Rows.Contains(call))];

        Assert.True(missing.Length == 0, "no injection row for " + string.Join(", ", missing));
        Assert.Equal(Rows.Count(), Rows.Distinct().Count());
    }

    // The swapchain creation's calls: the surface queries, the swapchain, its images and its semaphores.
    private static Func<Answer> SwapchainRow(LossScene s) => () => s.CreateSwapchain() is { IsSuccess: false } failed ? new Answer(failed.Error) : new Answer(Value: true);

    // A persistent bind group, the device's first, so its pool is created before the set is allocated from it.
    private static Func<Answer> BindGroupRow(LossScene s)
    {
        (BindGroupLayoutHandle layout, BindGroupEntry[] entries) = s.UniformGroup();
        return () => s.Made(BackendObjectKind.BindGroup, s.Backend.CreateBindGroup(new BindGroupDescription { Layout = layout, Entries = entries }));
    }

    // A creation through the public backend on every adapter it accepts (with timestamps for the query pool's row; with
    // a compatible window for the presentation query's), each with its own instance: the loss comes back as the call's
    // error, the gate is lost, and the instance and device core made before it are destroyed, which the counters, the
    // validation sink's handle and the layer (anything left at the instance's destruction) check.
    private static void CreationLoss(VulkanCall call)
    {
        int step = Array.IndexOf(_creationRows, call);
        (int instances, int cores) = (step > Array.IndexOf(_creationRows, VulkanCall.CreateInstance) ? 1 : 0, step > Array.IndexOf(_creationRows, VulkanCall.CreateDevice) ? 1 : 0);
        using BackendRig rig = new();
        using SdlTestWindow? window = call == VulkanCall.GetSurfaceSupport ? new SdlTestWindow() : null;
        BackendDeviceRequest request = rig.Request(window is null ? null : BackendRig.Source(window));
        request = call == VulkanCall.CreateQueryPool ? request with { RequiredFeatures = GraphicsFeatures.TimestampQueries } : request;
        IReadOnlyList<GraphicsAdapterInfo> adapters = rig.Enumerate(request);
        int[] suitable = [.. adapters.Where(a => a.RejectionReasons.Count == 0).Select(a => a.Index)];
        foreach (int index in suitable)
        {
            (int instancesBefore, int coresBefore) = (rig.Instances.Destroyed, rig.Devices.Destroyed);
            VulkanFaultInjector faults = new();
            faults.FailNth(call, 1, VkResult.ErrorDeviceLost);
            VulkanBackend.DeviceProbes probes = rig.Probes(faults);

            Result<VulkanDevice> created = rig.Backend.CreateDevice(request, index, new BackendObjectTable(), probes);

            using VulkanDevice? device = created.IsSuccess ? created.Value : null;
            Assert.False(VulkanDeviceTests.StillArmed(faults, call), $"adapter {index}: {call} wasn't reached");
            Assert.Equal(VkCheck.Error(VkResult.ErrorDeviceLost, call), created.Error);
            Assert.True(probes.Gate.IsLost && !probes.Gate.LostTimedOut, $"adapter {index}: the loss at {call} didn't mark the gate lost");
            Assert.Equal((instancesBefore + instances, coresBefore + cores, 0), (rig.Instances.Destroyed, rig.Devices.Destroyed, rig.SinkHandles.Live));
            Assert.Equal(0, rig.Allocator.LiveAllocationCount);
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{call}: adapters {string.Join("; ", suitable.Select(i => adapters[i].Name))}");
        rig.AssertNoWarnings();
        if (suitable.Length == 0)
        {
            Assert.Skip($"No adapter accepts the request for {call}: {string.Join("; ", adapters)}");
        }
    }

    // A timeout at a submitted frame's fence wait: WaitForFrame returns the wait's Timeout and the device is lost as a
    // timeout, so Dispose abandons it (one Error line, nothing destroyed). On an instance of the row's own, because the
    // row then releases the abandoned device itself, which the layer reports there (a device left alive would crash
    // NVIDIA's Linux driver at the run's last instance destroy).
    private static void FenceTimeout()
    {
        ValidationLog sink = new();
        (Logger logger, LogCategory category) = ValidationLog.Create(sink);
        VulkanInstance instance = GpuDevices.CreateInstance(category, []);
        List<string> ran = [];
        try
        {
            foreach (GpuDevices.Adapter adapter in GpuDevices.Suitable(instance))
            {
                using TestDevice d = new(instance, adapter);
                try
                {
                    new LossScene(d, default).SubmitFrame();
                    VulkanFaultInjector faults = new();
                    faults.FailNth(VulkanCall.WaitForFences, 1, VkResult.Timeout);
                    d.Gate.Faults = faults;

                    Result waited = d.Device.WaitForFrame(0);

                    d.Gate.Faults = null;
                    Assert.False(VulkanDeviceTests.StillArmed(faults, VulkanCall.WaitForFences), $"{d.Name}: the fence wait wasn't reached");
                    Assert.Equal(VkCheck.Error(VkResult.Timeout, VulkanCall.WaitForFences), waited.Error);
                    Assert.True(d.Gate.IsLost && d.Gate.LostTimedOut, $"{d.Name}: no timeout loss");
                    List<string> trace = [];
                    d.Device.DisposeTrace = trace;
                    d.Device.Dispose();
                    Assert.Empty(trace);
                    Assert.Contains(d.Log.Entries, e => e.Level == LogLevel.Error && e.Message == Abandoned);
                    Assert.False(d.Core.IsDisposed, $"{d.Name}: the abandoned device was destroyed");
                    ran.Add(d.Name);
                }
                finally
                {
                    // Disposed first (abandoned, or destroyed outright if the gate missed the timeout), then the core.
                    d.Device.Dispose();
                    if (!d.Core.IsDisposed)
                    {
                        ReleaseAbandoned(d);
                    }
                }
            }
        }
        finally
        {
            instance.Dispose();
            GC.KeepAlive(logger);
        }

        TestContext.Current.TestOutputHelper?.WriteLine("fence timeout: " + string.Join("; ", ran));
        Assert.NotEmpty(ran);
    }

    // A timeout at a present fence's wait: WaitIdle returns the wait's Timeout, the device is lost as a timeout, and the
    // swapchain's destruction keeps its native objects (one Error line). Only where the device has swapchain
    // maintenance1, which present fences need. On the collection's instance and surface (a swapchain on another
    // instance makes NVIDIA's Wayland driver crash a later surface query in the process), so the row leaves that instance
    // clean: it destroys the kept objects itself, then turns the loss into a reported one, after which the device's
    // disposal destroys everything else. The device-wide abandon after a timeout loss is the fence row's.
    private void PresentFenceTimeout()
    {
        VulkanInstance instance = fixture.Raw.Instance;
        (long Errors, long Warnings) before = (instance.ValidationErrors, instance.ValidationWarnings);
        int start = fixture.Sink.Entries.Count;
        List<string> ran = [];
        List<string> without = [];
        foreach (GpuDevices.Adapter adapter in fixture.Raw.Presenting())
        {
            using TestDevice d = new(instance, adapter);
            if (d.Core.Extensions.SwapchainMaintenance1 is null)
            {
                without.Add(d.Name);
                continue;
            }

            LossScene scene = new(d, fixture.Raw.Surface);
            scene.PresentFrame();
            VulkanSwapchain swapchain = scene.SwapchainComponent();
            VulkanFaultInjector faults = new();
            faults.FailNth(VulkanCall.WaitForPresentFence, 1, VkResult.Timeout);
            d.Gate.Faults = faults;

            Result idle = d.Device.WaitIdle();

            d.Gate.Faults = null;
            bool timedOut = d.Gate.LostTimedOut;
            int logged = d.Log.Entries.Count;
            scene.Release();
            (LogLevel Level, string Message)[] kept = [.. d.Log.Entries.Skip(logged)];
            DestroyKept(d, swapchain);
            ReportedLoss(d.Gate) = false;
            Assert.False(VulkanDeviceTests.StillArmed(faults, VulkanCall.WaitForPresentFence), $"{d.Name}: the present fence wait wasn't reached");
            Assert.Equal(VkCheck.Error(VkResult.Timeout, VulkanCall.WaitForPresentFence), idle.Error);
            Assert.True(d.Gate.IsLost && timedOut, $"{d.Name}: no timeout loss");
            (LogLevel level, string message) = Assert.Single(kept);
            Assert.Equal(LogLevel.Error, level);
            Assert.StartsWith("device lost after a GPU timeout: swapchain ", message, StringComparison.Ordinal);
            ran.Add(d.Name);
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"present fences: {string.Join("; ", ran)}; without: {string.Join("; ", without)}");
        string[] messages = [.. fixture.Sink.Entries.Skip(start).Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message)];
        Assert.True((instance.ValidationErrors, instance.ValidationWarnings) == before && messages.Length == 0, string.Join('\n', messages));
        if (ran.Count == 0)
        {
            Assert.Skip($"No presenting adapter has swapchain maintenance1: {string.Join("; ", without)}");
        }
    }

    // Runs the body once per presenting adapter on a device of its own with a scene for the row, skipping adapters the
    // call can't be reached on (present fences need swapchain maintenance1, timestamp reads need timestamp queries).
    // Afterwards the scene's objects are destroyed, VMA must hold no allocation, and the device's disposal must log
    // nothing at Warning or above (a leak) while the layer reports nothing during the whole row.
    private void OnEveryAdapter(VulkanCall call, Action<TestDevice, LossScene> body)
    {
        VulkanInstance instance = fixture.Raw.Instance;
        (long Errors, long Warnings) before = (instance.ValidationErrors, instance.ValidationWarnings);
        int start = fixture.Sink.Entries.Count;
        List<string> ran = [];
        List<string> without = [];
        foreach (GpuDevices.Adapter adapter in fixture.Raw.Presenting())
        {
            using TestDevice d = new(instance, adapter);
            bool reachable = call switch
            {
                VulkanCall.WaitForPresentFence => d.Core.Extensions.SwapchainMaintenance1 is not null,
                VulkanCall.GetQueryPoolResults => d.Device.Queries is not null,
                _ => true,
            };
            if (!reachable)
            {
                without.Add(d.Name);
                continue;
            }

            LossScene scene = new(d, fixture.Raw.Surface);
            body(d, scene);
            scene.Release();
            Assert.Equal(0u, scene.VmaAllocations());
            int logged = d.Log.Entries.Count;
            d.Dispose();
            string[] leaks = [.. d.Log.Entries.Skip(logged).Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message)];
            Assert.True(leaks.Length == 0, $"{d.Name}: {string.Join('\n', leaks)}");
            ran.Add(d.Name);
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{call}: {string.Join("; ", ran)}; not reachable on: {string.Join("; ", without)}");
        string[] messages = [.. fixture.Sink.Entries.Skip(start).Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message)];
        Assert.True((instance.ValidationErrors, instance.ValidationWarnings) == before && messages.Length == 0, string.Join('\n', messages));
        if (ran.Count == 0)
        {
            Assert.Skip($"{call} can't be reached on any presenting adapter: {string.Join("; ", without)}");
        }
    }

    // Destroys an abandoned device's core once the GPU finished (its children with it, which the layer reports on the
    // row's own instance).
    internal static unsafe void ReleaseAbandoned(TestDevice d)
    {
        Device device = d.Core.Device;

        // Sound: the core is alive until the Dispose below, and the command takes only its handle.
        _ = device.PInvoke.vkDeviceWaitIdle.Invoke(device.Handle);
        d.Core.Dispose();
    }

    // The objects a swapchain kept after a timeout loss, destroyed once the GPU finished, as its own disposal would.
    private static unsafe void DestroyKept(TestDevice d, VulkanSwapchain swapchain)
    {
        Device device = d.Core.Device;

        // Sound: the device is alive and every handle is the swapchain's own, kept and never destroyed.
        _ = device.PInvoke.vkDeviceWaitIdle.Invoke(device.Handle);
        for (int i = 0; i < swapchain.ImageCount; i++)
        {
            device.PInvoke.vkDestroyFence.Invoke(device.Handle, swapchain.GetPresentFence(i), null);
            device.PInvoke.vkDestroySemaphore.Invoke(device.Handle, swapchain.GetRenderFinished(i), null);
            device.PInvoke.vkDestroyImageView.Invoke(device.Handle, swapchain.GetView(i), null);
        }

        for (int slot = 0; slot < swapchain.FramesInFlight; slot++)
        {
            device.PInvoke.vkDestroySemaphore.Invoke(device.Handle, swapchain.GetAcquireSemaphore(slot), null);
        }

        device.PInvoke.vkDestroySwapchainKHR.Invoke(device.Handle, swapchain.Handle, null);
    }

    // The gate's private timeout flag, reached with UnsafeAccessorAttribute so the present-fence row can turn its loss into
    // a reported one once checked. It binds by name when first called: a renamed field fails that row, not the build.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_timedOut")]
    private static extern ref bool ReportedLoss(VulkanCallGate gate);

    /// <summary>
    /// What a member answered: the error of a <see cref="Result"/>, the status of an acquire or present, the bool of a
    /// read (true for a success of the others), or nothing for a void member.
    /// </summary>
    internal readonly record struct Answer(EngineError? Error = null, SwapchainStatus? Status = null, bool? Value = null)
    {
        public static Answer None => default;

        public static Answer Of(Result result) => result.IsSuccess ? new Answer(Value: true) : new Answer(result.Error);
    }
}
