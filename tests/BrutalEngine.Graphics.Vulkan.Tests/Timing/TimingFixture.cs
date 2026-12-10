using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics.Vulkan.Instances;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Validation;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Timing;

/// <summary>
/// One validated instance (no surface) for a timing test class, and its suitable adapters; each row makes its own
/// <see cref="TestDevice"/> per adapter. Made on first use, on the test's thread.
/// </summary>
public sealed class TimingFixture : IDisposable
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

    /// <summary>
    /// Runs <paramref name="body"/> on a fresh device on every suitable adapter whose device enables timestamp queries,
    /// asserting the layer reported nothing while it ran, its disposal included; skips the test, with the adapters' names,
    /// when no adapter has them (each such adapter is written to the output).
    /// </summary>
    internal void OnEveryTimestampDevice(Action<TestDevice> body, int framesInFlight = TestDevice.FramesInFlight)
    {
        (long, long) before = (Instance.ValidationErrors, Instance.ValidationWarnings);
        int start = Sink.Entries.Count;
        List<string> ran = [];
        List<string> without = [];
        foreach (GpuDevices.Adapter adapter in Adapters)
        {
            using (TestDevice device = new(Instance, adapter, framesInFlight))
            {
                if ((device.Device.Capabilities.Features & GraphicsFeatures.TimestampQueries) == 0)
                {
                    Assert.Null(device.Device.Queries);
                    without.Add(device.Name);
                    continue;
                }

                body(device);
            }

            ran.Add(adapter.Candidate.Name);
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"timestamps: {string.Join("; ", ran)}; without: {string.Join("; ", without)}");
        string[] messages = [.. Sink.Entries.Skip(start).Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message)];
        Assert.True((Instance.ValidationErrors, Instance.ValidationWarnings) == before && messages.Length == 0, string.Join('\n', messages));
        if (ran.Count == 0)
        {
            Assert.Skip($"No suitable adapter enables timestamp queries: {string.Join("; ", without)}");
        }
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
