using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Instances;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Validation;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Timing;

/// <summary>
/// A device whose query pools can't be created (docs/design/graphics-vulkan.md section 11, "Pools"), on every real adapter
/// with timestamp queries: <c>VulkanDevice.Create</c> returns the creation's error after the allocator, pipeline cache,
/// frame pools and frame slots were made, destroys all of them, and leaves the core to the caller. Disposing the core then
/// reports nothing (a leaked command pool, fence or query pool is reported at <c>vkDestroyDevice</c>), and the request's
/// allocator holds nothing.
/// </summary>
[Trait("Category", "Gpu")]
public sealed class QueryPoolCreationTests(QueryPoolCreationTests.Fixture fixture) : IClassFixture<QueryPoolCreationTests.Fixture>
{
    // The first slot's pool fails, or the second's after the first was made (two frames in flight, two pools).
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Create_QueryPoolFails_ReturnsItAndLeavesTheCore(int occurrence)
    {
        VulkanInstance instance = fixture.Instance;
        (long, long) before = (instance.ValidationErrors, instance.ValidationWarnings);
        int start = fixture.Sink.Entries.Count;
        List<string> ran = [];
        foreach (GpuDevices.Adapter adapter in fixture.Adapters)
        {
            VulkanCallGate gate = new() { Faults = new VulkanFaultInjector() };
            Result<VulkanDeviceCore> created = GpuDevices.Create(instance, adapter, gate, null);
            Assert.True(created.IsSuccess, created.ToString());
            VulkanDeviceCore core = created.Value;
            ValidationLog log = new();
            (Logger logger, LogCategory category) = ValidationLog.Create(log);
            TrackingAllocator allocator = new(new HeapAllocator(), adapter.Candidate.Name);
            try
            {
                if (!core.Features.Has(GraphicsFeatures.TimestampQueries))
                {
                    continue;
                }

                gate.Faults.FailNth(VulkanCall.CreateQueryPool, occurrence, VkResult.ErrorOutOfDeviceMemory);
                BackendDeviceRequest request = new() { Logger = logger, Allocator = allocator, Validation = true, FramesInFlight = 2, GpuTimeout = TimeSpan.FromSeconds(5), ApplicationName = nameof(QueryPoolCreationTests) };
                GraphicsAdapterInfo info = new() { Index = 0, Name = adapter.Candidate.Name, Type = adapter.Candidate.Type, Driver = "test", ApiVersion = "test", RejectionReasons = [] };

                Result<VulkanDevice> device = VulkanDevice.Create(new VulkanDevice.Parts(instance, false, core, gate, info, category), request, new BackendObjectTable());

                Assert.Equal((ErrorKind.OutOfMemory, (int)VkResult.ErrorOutOfDeviceMemory), (device.Error.Kind, device.Error.NativeCode));
                Assert.False(core.IsDisposed, adapter.Candidate.Name);
                Assert.False(gate.IsLost);
                ran.Add(adapter.Candidate.Name);
            }
            finally
            {
                core.Dispose();
                logger.Dispose();
            }

            allocator.ThrowIfLeaks();
            Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Warning);
        }

        string[] messages = [.. fixture.Sink.Entries.Skip(start).Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message)];
        Assert.True((instance.ValidationErrors, instance.ValidationWarnings) == before && messages.Length == 0, string.Join('\n', messages));
        TestContext.Current.TestOutputHelper?.WriteLine("ran on: " + string.Join("; ", ran));
        if (ran.Count == 0)
        {
            Assert.Skip("No suitable adapter enables timestamp queries.");
        }
    }

    /// <summary>One validated instance (no surface) for the class, and its suitable adapters; made on first use.</summary>
    public sealed class Fixture : IDisposable
    {
        private Logger? _logger;
        private VulkanInstance? _instance;
        private List<GpuDevices.Adapter> _adapters = [];

        internal ValidationLog Sink { get; } = new();

        internal VulkanInstance Instance
        {
            get
            {
                Start();
                return _instance!;
            }
        }

        internal IReadOnlyList<GpuDevices.Adapter> Adapters
        {
            get
            {
                Start();
                return _adapters;
            }
        }

        public void Dispose()
        {
            _instance?.Dispose();
            _logger?.Dispose();
        }

        private void Start()
        {
            if (_instance is not null)
            {
                return;
            }

            (Logger logger, LogCategory category) = ValidationLog.Create(Sink);
            _logger = logger;
            _instance = GpuDevices.CreateInstance(category, []);
            _adapters = GpuDevices.Suitable(_instance);
            Assert.NotEmpty(_adapters);
        }
    }
}
