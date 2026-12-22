using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Recording;
using BrutalEngine.Graphics.Vulkan.Tests.Validation;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Timing;

/// <summary>
/// Timestamps on real adapters (docs/design/graphics-vulkan.md section 11, "Writes" and "Reads, never waiting"): the
/// ticks around passes don't decrease, <c>GraphicsDevice.TryGetPassTimings</c> returns plausible durations through the
/// whole stack, and a read returns false, without waiting and without reading the pool, before the frame completes and
/// once the device is lost. Validation is on and must report nothing.
/// </summary>
[Trait("Category", "Gpu")]
public sealed class TimestampTests(TimingFixture fixture) : IClassFixture<TimingFixture>
{
    private const int Passes = 3;

    // The backend's ticks: each pass's end is at or after its start, and each pass starts at or after the previous one
    // ended (the passes run in submission order on one queue); the frame takes some time, and less than a second. A copy
    // after the last pass makes the plan's last record one without a query, so the device must count the queries by the
    // highest index, not the last record's.
    [Fact]
    public void LabelledPasses_TicksDoNotDecrease()
    {
        fixture.OnEveryTimestampDevice(d =>
        {
            using PlanBuilder plan = QueryPoolsTests.Passes(Passes);
            ulong source = d.Created(d.Device.CreateBuffer(new BufferDescription { Size = 16, Usage = BufferUsage.CopySource }, BackendMemory.DeviceLocal)).Id;
            ulong destination = d.Created(d.Device.CreateBuffer(new BufferDescription { Size = 16, Usage = BufferUsage.CopyDestination }, BackendMemory.DeviceLocal)).Id;
            plan.Add(CommandKind.CopyBufferToBuffer, new CopyBufferToBufferCommand { Source = source, Destination = destination, Size = 16 });
            ulong[] ticks = new ulong[2 * Passes];

            Assert.True(Run(d, plan, 0), d.Name);

            Assert.True(d.Device.TryReadTimestamps(0, ticks), d.Name);
            for (int i = 1; i < ticks.Length; i++)
            {
                Assert.True(ticks[i] >= ticks[i - 1], $"{d.Name}: tick {i} = {ticks[i]} is before tick {i - 1} = {ticks[i - 1]}");
            }

            Assert.True(ticks[^1] > ticks[0], $"{d.Name}: the frame's last tick {ticks[^1]} isn't after its first {ticks[0]}");
            double nanoseconds = (ticks[^1] - ticks[0]) * d.Device.Capabilities.Limits.TimestampPeriodNanoseconds;
            Assert.InRange(nanoseconds, 0, 1e9);
            TestContext.Current.TestOutputHelper?.WriteLine($"{d.Name}: ticks {string.Join(", ", ticks)}");
            d.Device.Destroy(BackendObjectKind.Buffer, destination);
            d.Device.Destroy(BackendObjectKind.Buffer, source);
        });
    }

    // AC2 through GraphicsDevice: two labelled passes around an unlabelled one, one of them clearing a 1024x1024 target,
    // give two timings in recording order with their labels and pass indices, each between 0 and 1 second. An adapter
    // whose device doesn't enable the feature takes the documented path: no timings and a period of 0.
    [Fact]
    public void LabelledPasses_GivePlausibleTimings()
    {
        ValidationLog log = new();
        (Logger logger, _) = ValidationLog.Create(log);
        List<string> results = [];
        try
        {
            Result<VulkanBackend> created = VulkanBackend.Create(new VulkanBackendOptions { AppDirectory = AppContext.BaseDirectory, Logger = logger });
            Assert.True(created.IsSuccess, created.ToString());
            VulkanBackend backend = created.Value;
            GraphicsDeviceOptions options = new() { Logger = logger, Validation = true, OptionalFeatures = GraphicsFeatures.TimestampQueries, ApplicationName = nameof(TimestampTests) };
            Result<IReadOnlyList<GraphicsAdapterInfo>> adapters = GraphicsDevice.EnumerateAdapters(backend, options);
            Assert.True(adapters.IsSuccess, adapters.ToString());
            foreach (GraphicsAdapterInfo adapter in adapters.Value.Where(a => a.RejectionReasons.Count == 0))
            {
                results.Add(TimePasses(backend, options with { Adapter = AdapterSelection.ByIndex(adapter.Index) }));
            }

            Assert.NotEmpty(results);
            TestContext.Current.TestOutputHelper?.WriteLine(string.Join('\n', results));
        }
        finally
        {
            logger.Dispose();
        }

        Assert.True(!log.Entries.Any(e => e.Level >= LogLevel.Warning), string.Join('\n', log.Entries.Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message)));
    }

    // AC4, before completion: the fence isn't signalled yet (injected NOT_READY), so the read is false at once and never
    // reaches vkGetQueryPoolResults (an armed throw there would fire); a slot never submitted is false too. Once the
    // frame is waited for, the same read succeeds.
    [Fact]
    public void Read_BeforeComplete_False()
    {
        fixture.OnEveryTimestampDevice(d =>
        {
            using PlanBuilder plan = QueryPoolsTests.Passes(1);
            ulong[] ticks = [7, 7];
            Assert.True(d.Device.BeginFrame(0).IsSuccess && d.Device.Execute(GraphicsInternals.NewFramePlan(0, 0, plan.Commands, [])).IsSuccess, d.Name);
            VulkanFaultInjector faults = new();
            faults.FailNth(VulkanCall.GetFenceStatus, 1, Brutal.VulkanApi.VkResult.NotReady);
            faults.ThrowNth(VulkanCall.GetQueryPoolResults, 1, new InvalidOperationException("the read reached vkGetQueryPoolResults"));
            d.Gate.Faults = faults;

            bool read = d.Device.TryReadTimestamps(0, ticks);
            bool neverSubmitted = d.Device.TryReadTimestamps(1, ticks);

            d.Gate.Faults = null;
            Assert.False(read, d.Name);
            Assert.False(neverSubmitted, d.Name);
            Assert.Equal([7UL, 7], ticks);
            Assert.False(d.Gate.IsLost);
            Assert.True(d.Device.WaitForFrame(0).IsSuccess && d.Device.TryReadTimestamps(0, ticks), d.Name);
        });
    }

    // The slot's last submitted frame stays readable after BeginFrame opens the slot again (the front end reads after that
    // call's fence wait), with the same ticks; the slot's next Execute forgets it, here with a plan that writes no queries.
    [Fact]
    public void Read_AfterBeginFrame_StillTheLastFrame()
    {
        fixture.OnEveryTimestampDevice(d =>
        {
            using PlanBuilder plan = QueryPoolsTests.Passes(1);
            ulong[] first = new ulong[2];
            ulong[] reopened = new ulong[2];
            Assert.True(Run(d, plan, 0) && d.Device.TryReadTimestamps(0, first), d.Name);

            Assert.True(d.Device.BeginFrame(0).IsSuccess, d.Name);
            bool afterBegin = d.Device.TryReadTimestamps(0, reopened);
            bool executed = d.Device.Execute(GraphicsInternals.NewFramePlan(0, 2, [], [])).IsSuccess && d.Device.WaitForFrame(0).IsSuccess;

            Assert.True(afterBegin, d.Name);
            Assert.Equal(first, reopened);
            Assert.True(executed, d.Name);
            Assert.False(d.Device.TryReadTimestamps(0, new ulong[2]), d.Name);
        });
    }

    // AC4, after a loss: a loss reported by the completion check, then one reported by the read itself, are false; once
    // lost, a read makes no driver call (armed throws on both calls would fire) and leaves the ticks alone.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Read_AfterLoss_False(bool reportedByTheRead)
    {
        VulkanCall reporting = reportedByTheRead ? VulkanCall.GetQueryPoolResults : VulkanCall.GetFenceStatus;
        fixture.OnEveryTimestampDevice(d =>
        {
            using PlanBuilder plan = QueryPoolsTests.Passes(1);
            ulong[] ticks = [7, 7];
            Assert.True(Run(d, plan, 0), d.Name);
            VulkanFaultInjector faults = new();
            faults.FailNth(reporting, 1, Brutal.VulkanApi.VkResult.ErrorDeviceLost);
            d.Gate.Faults = faults;

            bool reported = d.Device.TryReadTimestamps(0, ticks);
            bool lostFirst = d.Gate.IsLost;
            VulkanFaultInjector tripwires = new();
            tripwires.ThrowNth(VulkanCall.GetFenceStatus, 1, new InvalidOperationException("a lost device read the fence"));
            tripwires.ThrowNth(VulkanCall.GetQueryPoolResults, 1, new InvalidOperationException("a lost device read the pool"));
            d.Gate.Faults = tripwires;
            bool afterLoss = d.Device.TryReadTimestamps(0, ticks);

            d.Gate.Faults = null;
            Assert.False(reported, d.Name);
            Assert.True(lostFirst, d.Name);
            Assert.False(afterLoss, d.Name);
            if (!reportedByTheRead)
            {
                // No read ran, so nothing was written; after a failed read the contents are unspecified.
                Assert.Equal([7UL, 7], ticks);
            }
        });
    }

    // A frame that fails after its queries were prepared (a record the recorder refuses, or the submit) never makes them
    // readable: the slot's earlier frame is forgotten too, so the read is false rather than returning that frame's ticks
    // from queries whose reset never ran.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Read_AfterFailedExecute_False(bool submitFails)
    {
        fixture.OnEveryTimestampDevice(d =>
        {
            using PlanBuilder plan = QueryPoolsTests.Passes(1);
            using PlanBuilder failing = QueryPoolsTests.Passes(1);
            if (!submitFails)
            {
                failing.Add(CommandKind.CopyBufferToBuffer, new CopyBufferToBufferCommand { Source = 0x999, Destination = 0x998, Size = 4 });
            }

            ulong[] ticks = [7, 7];
            Assert.True(Run(d, plan, 0) && d.Device.TryReadTimestamps(0, new ulong[2]) && d.Device.BeginFrame(0).IsSuccess, d.Name);
            VulkanFaultInjector faults = new();
            faults.FailNth(VulkanCall.QueueSubmit2, 1, Brutal.VulkanApi.VkResult.ErrorOutOfHostMemory);
            d.Gate.Faults = submitFails ? faults : null;

            Result executed = d.Device.Execute(GraphicsInternals.NewFramePlan(0, 2, failing.Commands, []));

            d.Gate.Faults = null;
            Assert.True(executed.IsFailure, d.Name);
            Assert.False(d.Device.TryReadTimestamps(0, ticks), d.Name);
            Assert.Equal([7UL, 7], ticks);
        });
    }

    // The unsupported path, on every adapter with the feature left out of the negotiation: the device makes no query
    // pools and reports a period of 0, a plan carrying query indices still records and submits (no reset, no writes), and
    // every read is false.
    [Fact]
    public void WithoutTimestampQueries_NoPoolsAndReadsAreFalse()
    {
        (long, long) before = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
        foreach (GpuDevices.Adapter adapter in fixture.Adapters)
        {
            VulkanCallGate gate = new();
            ValidationLog log = new();
            (Logger logger, LogCategory category) = ValidationLog.Create(log);
            TrackingAllocator allocator = new(new HeapAllocator(), adapter.Candidate.Name);
            FeatureChain.NegotiatedFeatures features = FeatureChain.Negotiate(adapter.Candidate, adapter.Family, GraphicsFeatures.None, FeatureChain.Negotiable & ~GraphicsFeatures.TimestampQueries);
            DeviceExtensionSet.Selection extensions = DeviceExtensionSet.Choose(new HashSet<string>(adapter.Candidate.DeviceExtensions.ToArray(), StringComparer.Ordinal), fixture.Instance.EnabledExtensions);
            Result<VulkanDeviceCore> core = VulkanDeviceCore.Create(fixture.Instance, adapter.Device, adapter.Family, features, extensions, gate);
            Assert.True(core.IsSuccess, core.ToString());
            using VulkanDeviceCore owned = core.Value;
            BackendDeviceRequest request = new() { Logger = logger, Allocator = allocator, Validation = true, FramesInFlight = 2, GpuTimeout = TimeSpan.FromSeconds(5), ApplicationName = nameof(TimestampTests) };
            GraphicsAdapterInfo info = new() { Index = 0, Name = adapter.Candidate.Name, Type = adapter.Candidate.Type, Driver = "test", ApiVersion = "test", RejectionReasons = [] };
            Result<VulkanDevice> created = VulkanDevice.Create(new VulkanDevice.Parts(fixture.Instance, false, core.Value, gate, info, category), request, new BackendObjectTable());
            Assert.True(created.IsSuccess, created.ToString());
            using (VulkanDevice device = created.Value)
            using (PlanBuilder plan = QueryPoolsTests.Passes(Passes))
            {
                ulong[] ticks = [7, 7];

                bool ran = device.BeginFrame(0).IsSuccess && device.Execute(GraphicsInternals.NewFramePlan(0, 0, plan.Commands, [])).IsSuccess && device.WaitForFrame(0).IsSuccess;

                Assert.True(ran, adapter.Candidate.Name);
                Assert.Null(device.Queries);
                Assert.Equal(0, device.Capabilities.Limits.TimestampPeriodNanoseconds);
                Assert.False(device.TryReadTimestamps(0, ticks));
                Assert.False(device.TryReadTimestamps(0, []));
                Assert.Equal([7UL, 7], ticks);
            }

            allocator.ThrowIfLeaks();
            logger.Dispose();
            Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Warning);
        }

        Assert.True((fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings) == before, string.Join('\n', fixture.Sink.Entries.TakeLast(3)));
    }

    // One frame with two labelled passes and an unlabelled one between them, through the front end; returns the line the
    // test writes for the adapter.
    private static string TimePasses(VulkanBackend backend, GraphicsDeviceOptions options)
    {
        TrackingAllocator allocator = new(new HeapAllocator(), nameof(TimePasses));
        Result<GraphicsDevice> created = GraphicsDevice.Create(backend, options with { Allocator = allocator });
        Assert.True(created.IsSuccess, created.ToString());
        string result;
        using (GraphicsDevice device = created.Value)
        {
            bool timestamps = (device.Capabilities.Features & GraphicsFeatures.TimestampQueries) != 0;
            DebugLabel clear = device.CreateDebugLabel("clear");
            DebugLabel compute = device.CreateDebugLabel("compute");
            Result<TextureHandle> target = device.CreateTexture(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = 1024, Height = 1024, Usage = TextureUsage.ColorTarget, DebugName = "timed target" });
            Assert.True(target.IsSuccess, target.ToString());

            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
            long frame = device.FrameNumber;
            commands.BeginRenderPass(new RenderPassDescription
            {
                ColorAttachments = [new ColorAttachment(device.GetDefaultView(target.Value), LoadOp.Clear, StoreOp.Store, new ColorValue(0.1f, 0.2f, 0.3f, 1f))],
                Label = clear,
            }).End();
            commands.BeginComputePass().End();
            commands.BeginComputePass(compute).End();
            Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
            Assert.True(device.WaitIdle().IsSuccess);
            var timings = new PassTiming[4];

            bool read = device.TryGetPassTimings(frame, timings, out int written);

            string name = device.Adapter.Name;
            if (timestamps)
            {
                Assert.True(read, name);
                Assert.Equal(2, written);
                Assert.Equal([(0, clear), (2, compute)], timings.Take(2).Select(t => (t.PassIndex, t.Label)));
                Assert.All(timings.Take(2), t => Assert.InRange(t.Milliseconds, 0, 1000));
            }
            else
            {
                Assert.False(read, name);
                Assert.Equal(0, written);
                Assert.Equal(0, device.Capabilities.Limits.TimestampPeriodNanoseconds);
            }

            GraphicsStatistics statistics = device.Statistics;
            Assert.True(statistics.ValidationErrors == 0 && statistics.ValidationWarnings == 0, $"{name}: {statistics}");
            device.Destroy(target.Value);
            result = timestamps
                ? $"{name}: period {device.Capabilities.Limits.TimestampPeriodNanoseconds} ns, {string.Join(", ", timings.Take(2))}"
                : $"{name}: no timestamp queries";
        }

        allocator.ThrowIfLeaks();
        return result;
    }

    private static bool Run(TestDevice d, PlanBuilder plan, int slot)
    {
        bool ok = d.Device.WaitForFrame(slot).IsSuccess;
        ok &= d.Device.BeginFrame(slot).IsSuccess;
        ok &= d.Device.Execute(GraphicsInternals.NewFramePlan(slot, slot, plan.Commands, [])).IsSuccess;
        ok &= d.Device.WaitForFrame(slot).IsSuccess;
        return ok;
    }
}
