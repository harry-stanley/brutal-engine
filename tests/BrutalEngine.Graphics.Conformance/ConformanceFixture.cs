using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Backend;

namespace BrutalEngine.Graphics.Conformance;

/// <summary>
/// The harness every conformance test runs in (docs/design/graphics.md section 15): the backend from
/// <see cref="ConformanceBackend"/>, a logger into a memory sink, a <see cref="TrackingAllocator"/>, and the validated
/// devices the test opens. <see cref="Run"/> runs a test, then applies the suite's rules.
/// </summary>
/// <remarks>
/// <para>
/// The rules, checked after the test in this order, each violation becoming one line of the
/// <see cref="ConformanceViolationException"/>: for every device the test opened and didn't dispose, its validation
/// counters (<see cref="ValidationGuard.CheckCounters"/>) and <see cref="GraphicsDevice.ThrowIfLeaks"/>, then the
/// device is disposed; then the whole log (<see cref="ValidationGuard.CheckLog"/>), the devices' teardown included;
/// then <see cref="TrackingAllocator.ThrowIfLeaks"/>. Every device is validated: the Vulkan backend turns on
/// synchronization validation with the layer (docs/design/graphics-vulkan.md section 1, "Validation features"). A
/// device the test disposed itself is checked through the log alone: its <c>Dispose</c> logs each object still alive
/// as an error.
/// </para>
/// <para>
/// Made, used and released on the test's thread, which owns the devices. Nothing is shared between tests, but they run
/// one at a time (<see cref="SuiteConventionTests.EveryTest_RunsAlone"/>).
/// </para>
/// </remarks>
internal sealed class ConformanceFixture
{
    /// <summary>The most records the log sink keeps; more are dropped, which is a violation.</summary>
    public const int LogCapacity = 4096;

    private const string Name = "BrutalEngine.Graphics.Conformance";

    private readonly MemoryLogSink _sink = new(LogCapacity, 1 << 20);
    private readonly List<GraphicsDevice> _devices = [];
    private readonly List<string> _violations = [];
    private GraphicsDevice? _device;

    private ConformanceFixture()
    {
        Logger = new Logger(new LoggerOptions { Sinks = [_sink] });
        Result<IGraphicsBackend> backend = ConformanceBackend.Create(Logger);
        if (!backend.TryGetValue(out IGraphicsBackend? created))
        {
            Logger.Dispose();
            throw new InvalidOperationException($"The conformance backend can't be created: {backend.Error}");
        }

        Backend = created;
    }

    /// <summary>Gets the backend under test.</summary>
    public IGraphicsBackend Backend { get; }

    /// <summary>Gets the logger every device logs to; the rules read what it logged.</summary>
    public Logger Logger { get; }

    /// <summary>Gets the allocator every device allocates from; it must be empty after the test.</summary>
    public TrackingAllocator Allocator { get; } = new(new HeapAllocator(), Name);

    /// <summary>Gets new options for a device on this fixture: validated, on its logger and allocator, the rest default.</summary>
    public GraphicsDeviceOptions Options => new() { Logger = Logger, Allocator = Allocator, Validation = true, ApplicationName = Name };

    /// <summary>Gets the test's device with <see cref="Options"/>, opened on first use; creation must succeed.</summary>
    public GraphicsDevice Device => _device ??= CreateDevice(Options).Value;

    /// <summary>Runs a test in a new fixture, then applies the rules to everything the test did.</summary>
    /// <param name="test">The test body, given the fixture.</param>
    /// <exception cref="ConformanceViolationException">The test passed and broke a rule.</exception>
    /// <exception cref="AggregateException">The test threw and broke a rule: its exception, then the violations.</exception>
    /// <remarks>An exception from the test alone is rethrown unchanged.</remarks>
    public static void Run(Action<ConformanceFixture> test)
    {
        ArgumentNullException.ThrowIfNull(test);
        var fixture = new ConformanceFixture();
        ExceptionDispatchInfo? failure = null;
        try
        {
            test(fixture);
        }
        catch (Exception exception)
        {
            failure = ExceptionDispatchInfo.Capture(exception);
        }

        List<string> violations = fixture.Finish();
        if (violations.Count == 0)
        {
            failure?.Throw();
            return;
        }

        var violation = new ConformanceViolationException(violations);
        throw failure is null ? violation : new AggregateException(failure.SourceException, violation);
    }

    /// <summary>Creates a device that the rules check after the test, unless the test closes or disposes it first.</summary>
    /// <param name="options">The device's options: <see cref="Options"/>, changed where the test needs.</param>
    /// <returns>What <see cref="GraphicsDevice.Create"/> returned.</returns>
    /// <exception cref="ArgumentException">
    /// The options turn validation off, or use another logger or allocator, which would hide messages or leaks from the rules.
    /// </exception>
    public Result<GraphicsDevice> CreateDevice(GraphicsDeviceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Validation || options.Logger != Logger || options.Allocator != Allocator)
        {
            throw new ArgumentException("A conformance device is validated and uses the fixture's logger and allocator.", nameof(options));
        }

        Result<GraphicsDevice> created = GraphicsDevice.Create(Backend, options);
        if (created.TryGetValue(out GraphicsDevice? device))
        {
            _devices.Add(device);
        }

        return created;
    }

    /// <summary>Lists the backend's adapters for <paramref name="options"/>; the listing must succeed.</summary>
    /// <param name="options">The options the adapters are judged against.</param>
    /// <returns>The adapters, in the backend's order.</returns>
    public IReadOnlyList<GraphicsAdapterInfo> EnumerateAdapters(GraphicsDeviceOptions options) =>
        GraphicsDevice.EnumerateAdapters(Backend, options).Value;

    /// <summary>
    /// Applies the device rules to <paramref name="device"/> now and disposes it, for a test that opens many devices in
    /// turn; a violation is still reported after the test.
    /// </summary>
    /// <param name="device">A device <see cref="CreateDevice"/> created.</param>
    public void Close(GraphicsDevice device)
    {
        if (!_devices.Remove(device))
        {
            throw new ArgumentException("Not an open device of this fixture.", nameof(device));
        }

        CheckAndDispose(device);
    }

    /// <summary>Returns the records the sink holds; call it after the device or call whose records you read.</summary>
    /// <returns>Every record, oldest first, with its message as text.</returns>
    public List<(LogLevel Level, string Category, string Message)> LogRecords()
    {
        var records = new MemoryLogRecord[_sink.CapacityEntries];
        int count = _sink.CopyTo(records, new byte[_sink.CapacityBytes]);
        var result = new List<(LogLevel, string, string)>(count);
        for (int i = 0; i < count; i++)
        {
            result.Add((records[i].Level, records[i].Category, System.Text.Encoding.UTF8.GetString(records[i].Message.Span)));
        }

        return result;
    }

    // Checks and disposes the open devices, then reads the log and the allocator; returns the violations.
    private List<string> Finish()
    {
        foreach (GraphicsDevice device in _devices)
        {
            CheckAndDispose(device);
        }

        _devices.Clear();
        Logger.Dispose();
        var records = new MemoryLogRecord[_sink.CapacityEntries];
        int count = _sink.CopyTo(records, new byte[_sink.CapacityBytes]);
        ValidationGuard.CheckLog(records.AsSpan(0, count), _sink.DroppedCount, _violations);
        try
        {
            Allocator.ThrowIfLeaks();
        }
        catch (NativeMemoryLeakException leak)
        {
            _violations.Add($"allocator leak: {leak.Message}");
        }

        return _violations;
    }

    private void CheckAndDispose(GraphicsDevice device)
    {
        string name = $"device on adapter {device.Adapter.Index} '{device.Adapter.Name}'";
        GraphicsStatistics statistics;
        try
        {
            statistics = device.Statistics;
        }
        catch (ObjectDisposedException)
        {
            // The test disposed it itself: its Dispose logged every object still alive as an error.
            return;
        }

        ValidationGuard.CheckCounters(name, statistics, _violations);
        try
        {
            device.ThrowIfLeaks();
        }
        catch (GpuResourceLeakException leak)
        {
            _violations.Add($"{name}: GPU objects leaked: {string.Join(", ", leak.LeakedObjects)}");
        }

        device.Dispose();
    }
}
