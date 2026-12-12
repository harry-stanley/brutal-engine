using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Vulkan;
using BrutalEngine.Platform;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Gpu;

/// <summary>
/// The real devices <see cref="OverlayGpuTests"/> draw on: the Vulkan backend on the system loader, one validated
/// device per adapter it accepts (lavapipe and, on the reference machine, the RTX 2070 SUPER), and a fake platform with
/// one <see cref="GoldenFrame.Width"/> x <see cref="GoldenFrame.Height"/> window that has input focus. Shared by the
/// class's rows, which run one at a time.
/// </summary>
/// <remarks>
/// <para>
/// Everything is created, used and disposed on one <see cref="OwnerThread"/> (a device belongs to the thread that
/// created it), so every row runs its body through <see cref="Run"/>. Sharing the devices keeps the drivers loaded for
/// the whole class: an instance that is the only one alive loads them when it is created and unloads them when it is
/// destroyed, and the NVIDIA driver on Linux takes static TLS on every load that unloading never gives back.
/// </para>
/// <para>
/// The devices log into <see cref="Sink"/> and allocate from a <see cref="TrackingAllocator"/>, which must end with
/// nothing allocated. Where no device can be opened (a host without Vulkan) <see cref="Failure"/> says why and every
/// row fails with it; the build-and-test job never gets here, because it excludes the <c>Gpu</c> trait.
/// </para>
/// </remarks>
public sealed class OverlayGpuFixture : IDisposable
{
    private readonly OwnerThread _thread = new();
    private readonly List<GpuAdapter> _adapters = [];

    public OverlayGpuFixture()
    {
        Logger = new Logger(new LoggerOptions { Sinks = [Sink] });
        _thread.Run(Open);
    }

    /// <summary>Gets the sink every device and overlay logs into.</summary>
    public MemoryLogSink Sink { get; } = new(4096, 1 << 20);

    /// <summary>Gets the logger of the devices and the overlays.</summary>
    public Logger Logger { get; }

    /// <summary>Gets why no device is open, or <see langword="null"/>.</summary>
    public string? Failure { get; private set; }

    internal TrackingAllocator Allocator { get; } = new(new HeapAllocator(), "debug-overlay-gpu-tests");

    internal FakePlatform? Platform { get; private set; }

    internal IWindow? Window { get; private set; }

    /// <summary>
    /// Runs <paramref name="row"/> on the owner thread once per device, comparing the device's validation counters
    /// before and after; collects each device's failure, then fails with all of them.
    /// </summary>
    /// <param name="output">Gets one line per device: the adapter and its validation counters.</param>
    /// <param name="row">The row's body for one device; a failed assertion fails that device's run.</param>
    internal void Run(ITestOutputHelper output, Action<GpuAdapter> row)
    {
        Assert.True(Failure is null, Failure);
        List<string> failures = _thread.Run(() =>
        {
            var found = new List<string>();
            foreach (GpuAdapter adapter in _adapters)
            {
                GraphicsStatistics before = adapter.Device.Statistics;
                try
                {
                    row(adapter);
                }
                catch (Exception exception)
                {
                    found.Add($"{adapter}: {exception}");
                }

                GraphicsStatistics after = adapter.Device.Statistics;
                output.WriteLine($"{adapter}: validation errors {after.ValidationErrors}, warnings {after.ValidationWarnings}");
                if (after.ValidationErrors != before.ValidationErrors || after.ValidationWarnings != before.ValidationWarnings)
                {
                    found.Add($"{adapter}: validation reported {after.ValidationErrors - before.ValidationErrors} error(s) and "
                        + $"{after.ValidationWarnings - before.ValidationWarnings} warning(s); log:{Environment.NewLine}{LogText()}");
                }
            }

            return found;
        });
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>Returns every record the sink holds at <see cref="LogLevel.Warning"/> or above, one per line.</summary>
    public string LogText()
    {
        Logger.Flush();
        var records = new MemoryLogRecord[Sink.CapacityEntries];
        int count = Sink.CopyTo(records, new byte[Sink.CapacityBytes]);
        return string.Join(Environment.NewLine, records.Take(count)
            .Where(r => r.Level >= LogLevel.Warning)
            .Select(r => $"{r.Level} {r.Category}: {System.Text.Encoding.UTF8.GetString(r.Message.Span)}"));
    }

    public void Dispose()
    {
        _thread.Run(() =>
        {
            foreach (GpuAdapter adapter in _adapters)
            {
                adapter.Device.Dispose();
            }

            Platform?.Dispose();
        });
        _thread.Dispose();
        Logger.Dispose();
        Allocator.ThrowIfLeaks();
    }

    private void Open()
    {
        Result<VulkanBackend> backend = VulkanBackend.Create(new VulkanBackendOptions { AppDirectory = AppContext.BaseDirectory, Logger = Logger });
        if (!backend.TryGetValue(out VulkanBackend? vulkan))
        {
            Failure = $"The Vulkan backend can't be created: {backend.Error}";
            return;
        }

        var options = new GraphicsDeviceOptions { Logger = Logger, Allocator = Allocator, Validation = true, ApplicationName = nameof(OverlayGpuFixture) };
        Result<IReadOnlyList<GraphicsAdapterInfo>> adapters = GraphicsDevice.EnumerateAdapters(vulkan, options);
        foreach (GraphicsAdapterInfo adapter in adapters.IsSuccess ? adapters.Value : [])
        {
            if (adapter.RejectionReasons.Count == 0)
            {
                Result<GraphicsDevice> device = GraphicsDevice.Create(vulkan, options with { Adapter = AdapterSelection.ByIndex(adapter.Index) });
                Assert.True(device.IsSuccess, $"adapter {adapter.Index} '{adapter.Name}': {device}");
                _adapters.Add(new GpuAdapter(adapter, device.Value));
            }
        }

        Failure = !adapters.IsSuccess ? $"The adapters can't be listed: {adapters.Error}"
            : _adapters.Count == 0 ? "The Vulkan backend accepted no adapter."
            : null;
        Platform = new FakePlatform(new FakePlatformOptions());
        var window = (FakePlatformWindow)Platform.CreateWindow(new WindowOptions
        {
            ContentSize = new WindowSize(GoldenFrame.Width, GoldenFrame.Height),
            Surface = WindowSurface.None,
        }).Value;

        // A real window has focus once shown; the focus events this queues are drained, so no overlay sees them.
        window.ChangeState(WindowState.Visible | WindowState.InputFocus);
        _ = Platform.PumpEvents();
        Window = window;
    }
}
