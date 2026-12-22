using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Brutal.VulkanApi;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Instances;
using BrutalEngine.Graphics.Vulkan.Memory;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.DeviceCreation;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Recording;
using BrutalEngine.Graphics.Vulkan.Tests.Swapchains;
using BrutalEngine.Graphics.Vulkan.Tests.Validation;
using BrutalEngine.Graphics.Vulkan.Validation;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests;

/// <summary>
/// The backend device's disposal (docs/design/graphics-vulkan.md section 5, "Shutdown" and the abandon rule): the order
/// it destroys in, through its destroy-order trace and its leak log, the wait before it, and the abandon after a timeout
/// loss. The rows on test devices run on every adapter that presents to the collection's raw surface; the rows on devices
/// made through the public backend own their instance and run on every adapter the backend accepts.
/// </summary>
[Trait("Category", "Gpu")]
[Collection(nameof(SharedRawSurface))]
public sealed class VulkanDeviceDisposeTests(VulkanSwapchainTests.SurfaceFixture fixture)
{
    private const string Abandoned = "device abandoned after a GPU timeout: native objects leaked";

    // Section 5's order of the persistent kinds, then the device's own objects.
    private static readonly string[] _kinds =
    [
        "graphics pipeline", "compute pipeline", "bind group", "descriptor pools", "pipeline layout", "bind group layout",
        "shader module", "sampler", "texture view", "texture", "buffer",
    ];

    private static readonly Dictionary<BackendObjectKind, string> _kindNames = new()
    {
        [BackendObjectKind.GraphicsPipeline] = "graphics pipeline",
        [BackendObjectKind.ComputePipeline] = "compute pipeline",
        [BackendObjectKind.BindGroup] = "bind group",
        [BackendObjectKind.PipelineLayout] = "pipeline layout",
        [BackendObjectKind.BindGroupLayout] = "bind group layout",
        [BackendObjectKind.ShaderModule] = "shader module",
        [BackendObjectKind.Sampler] = "sampler",
        [BackendObjectKind.TextureView] = "texture view",
        [BackendObjectKind.Texture] = "texture",
        [BackendObjectKind.Buffer] = "buffer",
    };

    // Every kind left alive, with two swapchains (a recreation leaves the retired one in the table), two adopted surfaces
    // and a frame bind group of a slot not reset since: the leaks go kind by kind in section 5's order, each logged once,
    // then every swapchain and every surface, then the device's own objects. The swapchains' images and the frame group
    // aren't leaks. Two named buffers show a kind's newest-first order.
    [Fact]
    public void Dispose_LeakedObjects_DestroysInOrder()
    {
        OnEveryAdapter(d =>
        {
            (List<(BackendObjectKind Kind, ulong Id)> objects, List<string> trace, int logged) = LeakEveryKind(d);

            d.Device.Dispose();

            List<string> expected = ExpectedTrace(objects, d.Device.Queries is not null);
            Assert.Equal(expected, trace);
            string[] leaks = [.. d.Log.Entries.Skip(logged).Where(e => e.Message.StartsWith("Backend leak: ", StringComparison.Ordinal)).Select(e => e.Message)];
            Assert.Equal(expected.Count(e => _kindNames.ContainsValue(e)), leaks.Length);
            Assert.All(d.Log.Entries.Skip(logged).Where(e => e.Message.StartsWith("Backend leak: ", StringComparison.Ordinal)), e => Assert.Equal(LogLevel.Error, e.Level));
            Assert.Equal(
                [.. expected.Where(e => _kindNames.ContainsValue(e))],
                leaks.Select(l => _kindNames.Values.Where(k => l.StartsWith($"Backend leak: {k} ", StringComparison.Ordinal)).MaxBy(k => k.Length)).ToArray());
            string[] buffers = [.. leaks.Where(l => l.Contains("'first'", StringComparison.Ordinal) || l.Contains("'second'", StringComparison.Ordinal))];
            Assert.Equal(
                ["Backend leak: buffer 'second' was still alive at disposal and is destroyed now", "Backend leak: buffer 'first' was still alive at disposal and is destroyed now"],
                buffers);
            Assert.True(d.Core.IsDisposed);
        });
    }

    // Recovery's disposal with the same objects left alive: the same destructions in the same order, every VMA allocation
    // released (each belongs to a buffer, a texture or the canary's image, so their count equals the buffers and textures
    // destroyed plus the canary's image), and not one backend leak line. A later Dispose does nothing.
    [Fact]
    public void DisposeForRecovery_LeakedObjects_DestroysInOrderWithoutReporting()
    {
        OnEveryAdapter(d =>
        {
            (List<(BackendObjectKind Kind, ulong Id)> objects, List<string> trace, int logged) = LeakEveryKind(d);
            uint allocations = BackendLeakReport.VmaAllocationCount(Vma(d.Device), default);
            int canary = Canary(d.Device) is { } image && !image.Image.IsNull() ? 1 : 0;

            d.Device.DisposeForRecovery();
            string[] once = [.. trace];
            d.Device.Dispose();

            Assert.Equal(ExpectedTrace(objects, d.Device.Queries is not null), once);
            Assert.Equal(once, trace);
            Assert.True(allocations > 0, "the device held no VMA allocation");
            Assert.Equal(allocations, (uint)(trace.Count(step => step is "buffer" or "texture") + canary));
            Assert.DoesNotContain(d.Log.Entries.Skip(logged), e => e.Message.StartsWith("Backend leak: ", StringComparison.Ordinal));
            Assert.True(d.Core.IsDisposed);
        });
    }

    // Twice is once: the second call destroys and logs nothing. A device the backend made owns its instance, which goes
    // last, and with it the validation sink's handle.
    [Fact]
    public void Dispose_Twice_Once()
    {
        using BackendRig rig = new();
        BackendDeviceRequest request = rig.Request();
        int[] suitable = rig.Suitable(request);
        foreach (int index in suitable)
        {
            (int devices, int instances, int start) = (rig.Devices.Destroyed, rig.Instances.Destroyed, rig.Sink.Entries.Count);
            using VulkanDevice device = rig.Backend.CreateDevice(request, index, new BackendObjectTable(), rig.Probes()).Value;
            _ = device.CreateBuffer(new BufferDescription { Size = 16, Usage = BufferUsage.Vertex, DebugName = "kept" }, BackendMemory.DeviceLocal);
            List<string> trace = [];
            device.DisposeTrace = trace;
            Assert.Equal(1, rig.SinkHandles.Live);

            device.Dispose();
            int logged = rig.Sink.Entries.Count;
            string[] once = [.. trace];
            device.Dispose();

            Assert.Equal(once, trace);
            Assert.Equal(["device", "instance"], once[^2..]);
            Assert.Equal(logged, rig.Sink.Entries.Count);
            Assert.Equal(1, rig.Sink.Entries.Skip(start).Count(e => e.Message == "Backend leak: buffer 'kept' was still alive at disposal and is destroyed now"));
            Assert.Equal((devices + 1, instances + 1, 0), (rig.Devices.Destroyed, rig.Instances.Destroyed, rig.SinkHandles.Live));
        }

        Assert.NotEmpty(suitable);
        Assert.DoesNotContain(rig.Sink.Entries, e => e.Level >= LogLevel.Warning && !e.Message.StartsWith("Backend leak: ", StringComparison.Ordinal));
    }

    // A test device doesn't own its instance: disposal ends with the device and leaves the instance alive.
    [Fact]
    public void Dispose_SharedInstance_IsLeftAlive()
    {
        OnEveryAdapter(d =>
        {
            List<string> trace = [];
            d.Device.DisposeTrace = trace;

            d.Device.Dispose();

            Assert.Equal("device", trace[^1]);
            Assert.DoesNotContain("instance", trace);
            Assert.False(fixture.Raw.Instance.IsDisposed);
        });
    }

    // After a timeout loss (a real frame whose fence wait times out), Dispose waits for nothing and destroys nothing:
    // every Vulkan call stays armed, no leak is logged, the core, the instance and the sink's handle stay, and one Error
    // line says so. Once checked, the row releases the abandoned device and its instance itself, because NVIDIA's Linux
    // driver crashes the run's last instance destroy while a device of its lives.
    [Fact]
    public void Dispose_AfterTimeoutLoss_Abandons()
    {
        using BackendRig rig = new();
        BackendDeviceRequest request = rig.Request();
        int[] suitable = rig.Suitable(request);
        foreach (int index in suitable)
        {
            int start = rig.Sink.Entries.Count;
            VulkanDevice device = rig.Backend.CreateDevice(request, index, new BackendObjectTable(), rig.Probes()).Value;
            using AbandonedDevice release = new(device);
            (int devices, int instances) = (rig.Devices.Destroyed, rig.Instances.Destroyed);
            _ = device.CreateBuffer(new BufferDescription { Size = 16, Usage = BufferUsage.Vertex, DebugName = "kept" }, BackendMemory.DeviceLocal);
            Assert.True(device.BeginFrame(0).IsSuccess && device.Execute(GraphicsInternals.NewFramePlan(0, 0, [], [])).IsSuccess);
            VulkanFaultInjector timeout = new();
            timeout.FailNth(VulkanCall.WaitForFences, 1, VkResult.Timeout);
            device.Gate.Faults = timeout;
            Assert.False(device.WaitForFrame(0).IsSuccess);
            Assert.True(device.Gate.LostTimedOut);
            VulkanFaultInjector calls = new();
            foreach (VulkanCall call in Enum.GetValues<VulkanCall>())
            {
                calls.FailNth(call, 1, VkResult.ErrorUnknown);
            }

            device.Gate.Faults = calls;
            List<string> trace = [];
            device.DisposeTrace = trace;
            int logged = rig.Sink.Entries.Count;

            device.Dispose();
            device.Dispose();

            VulkanCall[] made = [.. Enum.GetValues<VulkanCall>().Where(call => !VulkanDeviceTests.StillArmed(calls, call))];
            device.Gate.Faults = null;
            (LogLevel Level, string Message)[] lines = [.. rig.Sink.Entries.Skip(logged)];
            Assert.Empty(made);
            Assert.Empty(trace);
            Assert.Equal([(LogLevel.Error, Abandoned)], lines);
            Assert.Equal((devices, instances, 1), (rig.Devices.Destroyed, rig.Instances.Destroyed, rig.SinkHandles.Live));
            Assert.False(device.Core.IsDisposed || device.Instance.IsDisposed);
            Assert.Equal(0, rig.Allocator.LiveAllocationCount);
            Assert.DoesNotContain(rig.Sink.Entries.Skip(start), e => e.Level >= LogLevel.Warning && e.Message != Abandoned);
        }

        Assert.NotEmpty(suitable);
    }

    // After a reported loss Dispose still waits, with vkDeviceWaitIdle alone (no fence wait), then destroys everything.
    [Fact]
    public void Dispose_AfterReportedLoss_WaitsThenDestroys()
    {
        OnEveryAdapter(d =>
        {
            _ = VulkanDeviceTests.CreateOneOfEach(d);
            d.Gate.MarkLost(timedOut: false);
            VulkanFaultInjector faults = new();
            faults.FailNth(VulkanCall.DeviceWaitIdle, 1, VkResult.ErrorDeviceLost);
            faults.FailNth(VulkanCall.WaitForFences, 1, VkResult.ErrorDeviceLost);
            d.Gate.Faults = faults;

            d.Device.Dispose();

            bool waited = !VulkanDeviceTests.StillArmed(faults, VulkanCall.DeviceWaitIdle);
            bool fenced = !VulkanDeviceTests.StillArmed(faults, VulkanCall.WaitForFences);
            d.Gate.Faults = null;
            Assert.True(waited, "Dispose didn't wait for the device after a reported loss");
            Assert.False(fenced, "Dispose waited for a fence after a reported loss");
            Assert.True(d.Core.IsDisposed);
            Assert.DoesNotContain(d.Log.Entries, e => e.Message == Abandoned);
        });
    }

    // A reported loss that Dispose's own wait meets (DEVICE_LOST from its fence wait, after the real frame finished):
    // Dispose still waits for the device with vkDeviceWaitIdle, then destroys everything.
    [Fact]
    public void Dispose_LossDuringItsWait_StillWaitsForTheDevice()
    {
        OnEveryAdapter(d =>
        {
            _ = VulkanDeviceTests.CreateOneOfEach(d);
            Assert.True(d.Device.BeginFrame(0).IsSuccess && d.Device.Execute(GraphicsInternals.NewFramePlan(0, 0, [], [])).IsSuccess && d.Device.WaitForFrame(0).IsSuccess, d.Name);
            VulkanFaultInjector faults = new();
            faults.FailNth(VulkanCall.WaitForFences, 1, VkResult.ErrorDeviceLost);
            faults.FailNth(VulkanCall.DeviceWaitIdle, 1, VkResult.ErrorDeviceLost);
            d.Gate.Faults = faults;

            d.Device.Dispose();

            bool fenced = !VulkanDeviceTests.StillArmed(faults, VulkanCall.WaitForFences);
            bool waited = !VulkanDeviceTests.StillArmed(faults, VulkanCall.DeviceWaitIdle);
            d.Gate.Faults = null;
            Assert.True(fenced, "Dispose didn't wait for the submitted frame");
            Assert.True(d.Gate.IsLost && !d.Gate.LostTimedOut, d.Name);
            Assert.True(waited, "Dispose didn't wait for the device after its own wait reported the loss");
            Assert.True(d.Core.IsDisposed);
            Assert.DoesNotContain(d.Log.Entries, e => e.Message == Abandoned);
        });
    }

    // A timeout that Dispose's own fence wait meets (a real submitted frame): Dispose abandons the device without
    // vkDeviceWaitIdle, which has no timeout, so on a hung GPU it would never return. The row owns its instance and
    // collects its findings, so it always releases the abandoned device afterwards (a device left alive crashes NVIDIA's
    // Linux driver at the run's last instance destroy).
    [Fact]
    public unsafe void Dispose_WaitMeetsTimeout_MakesNoDeviceWideWait()
    {
        ValidationLog sink = new();
        (Logger logger, LogCategory category) = ValidationLog.Create(sink);
        using VulkanInstance instance = GpuDevices.CreateInstance(category, []);
        List<string> problems = [];
        List<string> ran = [];
        foreach (GpuDevices.Adapter adapter in GpuDevices.Suitable(instance))
        {
            using TestDevice d = new(instance, adapter);
            Assert.True(d.Device.BeginFrame(0).IsSuccess && d.Device.Execute(GraphicsInternals.NewFramePlan(0, 0, [], [])).IsSuccess, d.Name);
            VulkanFaultInjector faults = new();
            faults.FailNth(VulkanCall.WaitForFences, 1, VkResult.Timeout);
            faults.FailNth(VulkanCall.DeviceWaitIdle, 1, VkResult.ErrorUnknown);
            d.Gate.Faults = faults;

            d.Device.Dispose();

            bool fenced = !VulkanDeviceTests.StillArmed(faults, VulkanCall.WaitForFences);
            bool waitedIdle = !VulkanDeviceTests.StillArmed(faults, VulkanCall.DeviceWaitIdle);
            d.Gate.Faults = null;
            ran.Add(d.Name);
            problems.AddRange(fenced ? [] : [$"{d.Name}: Dispose didn't wait for the frame"]);
            problems.AddRange(d.Gate.IsLost && d.Gate.LostTimedOut ? [] : [$"{d.Name}: no timeout loss"]);
            problems.AddRange(waitedIdle ? [$"{d.Name}: Dispose called vkDeviceWaitIdle after its wait timed out"] : []);
            Device device = d.Core.Device;

            // Sound: the device is alive (abandoned, never destroyed); the real frame is waited for before it goes.
            _ = device.PInvoke.vkDeviceWaitIdle.Invoke(device.Handle);
            d.Core.Dispose();
        }

        instance.Dispose();
        GC.KeepAlive(logger);
        Assert.NotEmpty(ran);
        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }

    // Leaves one object of every kind alive (two named buffers among them), two swapchains on an adopted surface (the
    // retired one still in the table), a second adopted surface and a frame bind group in an open frame; returns the
    // objects, the destroy-order trace now attached to the device, and the log position.
    private (List<(BackendObjectKind Kind, ulong Id)> Objects, List<string> Trace, int Logged) LeakEveryKind(TestDevice d)
    {
        List<(BackendObjectKind Kind, ulong Id)> objects = VulkanDeviceTests.CreateOneOfEach(d);
        ulong first = d.Created(d.Device.CreateBuffer(new BufferDescription { Size = 16, Usage = BufferUsage.Vertex, DebugName = "first" }, BackendMemory.DeviceLocal)).Id;
        ulong second = d.Created(d.Device.CreateBuffer(new BufferDescription { Size = 16, Usage = BufferUsage.Vertex, DebugName = "second" }, BackendMemory.DeviceLocal)).Id;
        objects.AddRange([(BackendObjectKind.Buffer, first), (BackendObjectKind.Buffer, second)]);
        ulong surface = d.Device.AdoptSurface(fixture.Raw.Surface, owned: false);
        _ = d.Device.AdoptSurface(fixture.Raw.Surface, owned: false);
        BackendSwapchain retired = d.Created(d.Device.CreateSwapchain(new BackendSwapchainRequest(surface, PixelSizeWindow.Source(), new SwapchainOptions(), 0)));
        _ = d.Created(d.Device.CreateSwapchain(new BackendSwapchainRequest(surface, PixelSizeWindow.Source(), new SwapchainOptions(), retired.Id)));
        ulong uniform = objects.First(o => o.Kind == BackendObjectKind.Buffer).Id;
        ulong set1 = objects.Where(o => o.Kind == BackendObjectKind.BindGroupLayout).ElementAt(1).Id;
        Assert.True(d.Device.BeginFrame(0).IsSuccess);
        _ = d.Created(d.Device.CreateBindGroup(new BindGroupDescription
        {
            Layout = d.Handles.GroupLayout(set1),
            Entries = (BindGroupEntry[])[BindGroupEntry.FromBuffer(0, new BufferBinding(d.Handles.Buffer(uniform)))],
            Lifetime = BindGroupLifetime.Frame,
        }));
        List<string> trace = [];
        d.Device.DisposeTrace = trace;
        Assert.Equal(d.Core.Features.Has(GraphicsFeatures.TimestampQueries), d.Device.Queries is not null);
        return (objects, trace, d.Log.Entries.Count);
    }

    // Section 5's order for LeakEveryKind's objects: each leaked kind, the swapchains and surfaces, the device's own objects.
    private static List<string> ExpectedTrace(List<(BackendObjectKind Kind, ulong Id)> objects, bool queries)
    {
        List<string> expected = [];
        foreach (string kind in _kinds)
        {
            expected.AddRange(kind == "descriptor pools" ? [kind] : objects.Where(o => _kindNames[o.Kind] == kind).Select(_ => kind));
        }

        expected.AddRange(["swapchain", "swapchain", "surface", "surface", "canary", "frame slots"]);
        expected.AddRange(queries ? ["query pools"] : []);
        expected.AddRange(["frame pools", "pipeline cache", "allocator", "device"]);
        return expected;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_vma")]
    private static extern ref VmaHandle Vma(VulkanDevice device);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_canary")]
    private static extern ref ValidationCanary? Canary(VulkanDevice device);

    // Destroys an abandoned device's core and instance (its children with them, which the layer then reports).
    private static unsafe void Release(VulkanDevice device)
    {
        Device native = device.Core.Device;

        // Sound: the device is alive (abandoned, never destroyed); the real frame is waited for before anything goes.
        _ = native.PInvoke.vkDeviceWaitIdle.Invoke(native.Handle);
        device.Core.Dispose();
        device.Instance.Dispose();
    }

    // Releases a row's device when the row ends, also when an assertion failed before or after the device was abandoned.
    private sealed class AbandonedDevice(VulkanDevice device) : IDisposable
    {
        public void Dispose()
        {
            device.Dispose();
            if (!device.Core.IsDisposed)
            {
                Release(device);
            }
        }
    }

    // Runs the body once per presenting adapter on a test device of its own, then checks that validation reported no error
    // or warning during it, the device's disposal included.
    private void OnEveryAdapter(Action<TestDevice> body)
    {
        VulkanInstance instance = fixture.Raw.Instance;
        int start = fixture.Sink.Entries.Count;
        (long, long) before = (instance.ValidationErrors, instance.ValidationWarnings);
        List<string> ran = [];
        foreach (GpuDevices.Adapter adapter in fixture.Raw.Presenting())
        {
            using (TestDevice device = new(instance, adapter))
            {
                body(device);
            }

            ran.Add(adapter.Candidate.Name);
        }

        Assert.NotEmpty(ran);
        string[] messages = [.. fixture.Sink.Entries.Skip(start).Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message)];
        Assert.True((instance.ValidationErrors, instance.ValidationWarnings) == before && messages.Length == 0, string.Join('\n', messages));
    }
}
