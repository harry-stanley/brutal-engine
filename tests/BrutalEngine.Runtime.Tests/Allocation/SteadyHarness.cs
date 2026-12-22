using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.Runtime.Internal;
using BrutalEngine.TestUtilities;
using BrutalEngine.World;

namespace BrutalEngine.Runtime.Tests.Allocation;

/// <summary>
/// Runs the real host over fakes that allocate nothing in a steady frame: a <see cref="FakePlatform"/> (no surface, or
/// with a window and a <see cref="FakeGraphicsBackend"/> whose call recording is off), behind a decorator that can make
/// one pump allocate.
/// </summary>
internal sealed class SteadyHarness(bool graphics) : IDisposable
{
    public FakeGraphicsBackend Backend { get; } = new(new FakeBackendScript { RecordCalls = false });

    public FakePlatform? Platform { get; private set; }

    public MemoryLogSink? LogTail { get; private set; }

    // Set: the next pump allocates Garbage.BigLength bytes after the platform's own pump, once.
    public bool AllocateInNextPump { get; set; }

    // Runs the game for the given number of frames; graphics runs use the fake backend, no-surface runs have no device.
    public HostRunResult Run(IGame game, int frames)
    {
        EngineOptions options = new()
        {
            Organization = "BrutalEngine",
            Application = "SteadyFrameTests",
            Headless = graphics ? HeadlessMode.None : HeadlessMode.NoSurface,
            FrameLimit = frames,
            Logging = new LoggingOptions { File = false }, // the fake platform deletes its folder at dispose, while a log file is open
            Backends = new HostBackends { CreatePlatform = CreatePlatform, Graphics = graphics ? Backend : null },
            Splash = new SplashOptions { Enabled = false }, // these rows aren't about the splash (Splash/ tests it)
            DebugOverlay = false, // these rows aren't about the overlay, and overlays on parallel test threads contend on its process-wide lock
        };
        HostRun run = new(game, options, (platformOptions, _) => CreatePlatform(platformOptions), _ => throw new InvalidOperationException("The default graphics backend isn't used."));
        HostRunResult result = run.Run();
        LogTail = run.LogTail;
        return result;
    }

    // The log tail's entries as "Level Category Message".
    public List<string> LogLines()
    {
        MemoryLogSink tail = LogTail!;
        var records = new MemoryLogRecord[tail.CapacityEntries];
        int count = tail.CopyTo(records, new byte[tail.CapacityBytes]);
        List<string> lines = [];
        for (int i = 0; i < count; i++)
        {
            lines.Add($"{records[i].Level} {records[i].Category} {Encoding.UTF8.GetString(records[i].Message.Span)}");
        }

        return lines;
    }

    // Disposes the fake platform, also when the run abandoned it.
    public void Dispose() => Platform?.Dispose();

    private Result<IPlatform> CreatePlatform(PlatformOptions options)
    {
        // With a window the present paces the loop, so the pump moves the clock on, as frame pacing would.
        Platform = new FakePlatform(new FakePlatformOptions { Headless = graphics ? HeadlessMode.None : HeadlessMode.NoSurface });
        if (graphics)
        {
            Platform.PumpAdvance = TimeSpan.FromMilliseconds(5);
        }

        return new PumpAllocatingPlatform(Platform, this);
    }

    /// <summary>The fake platform, with a pump that allocates when the harness asks it to.</summary>
    private sealed class PumpAllocatingPlatform(FakePlatform inner, SteadyHarness harness) : IPlatform
    {
        public string BackendName => inner.BackendName;

        public string VideoDriver => inner.VideoDriver;

        public HeadlessMode Headless => inner.Headless;

        public TimeProvider Clock => inner.Clock;

        public string BaseDirectory => inner.BaseDirectory;

        public PlatformEventBatch Events => inner.Events;

        public IReadOnlyList<DisplayInfo> Displays => inner.Displays;

        public IReadOnlyList<GamepadInfo> Gamepads => inner.Gamepads;

        public Result RumbleGamepad(GamepadId gamepad, GamepadRumble rumble) => inner.RumbleGamepad(gamepad, rumble);

        public Result<string> GetUserDataDirectory() => inner.GetUserDataDirectory();

        public Result<IWindow> CreateWindow(WindowOptions options) => inner.CreateWindow(options);

        public PlatformEventBatch PumpEvents()
        {
            PlatformEventBatch batch = inner.PumpEvents();
            if (harness.AllocateInNextPump)
            {
                harness.AllocateInNextPump = false;
                Garbage.Allocate(Garbage.BigLength);
            }

            return batch;
        }

        public bool WaitForEvents(TimeSpan timeout) => inner.WaitForEvents(timeout);

        public Result<IReadOnlyList<DisplayMode>> GetFullscreenModes(DisplayId display) => inner.GetFullscreenModes(display);

        public Result<string> GetClipboardText() => inner.GetClipboardText();

        public Result SetClipboardText(string text) => inner.SetClipboardText(text);

        public Result SetCursor(SystemCursor cursor) => inner.SetCursor(cursor);

        public Result SetCursorVisible(bool visible) => inner.SetCursorVisible(visible);

        public Result ShowMessageBox(MessageBoxRequest request) => inner.ShowMessageBox(request);

        public void Dispose() => inner.Dispose();
    }
}

/// <summary>Allocates arrays of known sizes, and measures what one costs on this runtime.</summary>
internal static class Garbage
{
    // The length of the array every probed frame allocates, and of the one a frame under test allocates.
    public const int SmallLength = 8;
    public const int BigLength = 4000;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Allocate(int length) => GC.KeepAlive(new byte[length]);

    // The managed bytes one Allocate(length) costs, measured after a warm-up call.
    public static long BytesOf(int length)
    {
        Allocate(length);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Allocate(length);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }
}

/// <summary>A frame hook that takes the frame by reference, as the module hooks do.</summary>
internal delegate void FrameHook(in FrameContext frame);

/// <summary>
/// A frame module that counts its hooks and runs the given ones; it allocates nothing itself. It keeps the acquire status
/// of each of the first 64 frames' records.
/// </summary>
internal sealed class SteadyProbe() : EngineModule(new ModuleInfo { Name = "steady-probe" })
{
    public FrameHook? OnBegin { get; init; }

    public FrameHook? OnRecord { get; init; }

    public FrameHook? OnEnd { get; init; }

    public int Begins { get; private set; }

    public int Extracts { get; private set; }

    public int Prepares { get; private set; }

    public int Records { get; private set; }

    public int Ends { get; private set; }

    public AcquireStatus[] Statuses { get; } = new AcquireStatus[64];

    public override void BeginFrame(in FrameContext frame)
    {
        Begins++;
        OnBegin?.Invoke(in frame);
    }

    public override void Extract(in FrameContext frame) => Extracts++;

    public override void Prepare(in FrameContext frame) => Prepares++;

    public override void Record(in FrameContext frame, CommandList commands, in RenderTarget target)
    {
        Records++;
        if (frame.FrameNumber < Statuses.Length)
        {
            Statuses[frame.FrameNumber] = target.Status;
        }

        OnRecord?.Invoke(in frame);
    }

    public override void EndFrame(in FrameContext frame)
    {
        Ends++;
        OnEnd?.Invoke(in frame);
    }
}

/// <summary>A game that adds the given modules and runs an action at initialisation.</summary>
internal sealed class SteadyGame(params IEngineModule[] modules) : IGame
{
    public Func<EngineContext, Result>? OnInitialize { get; init; }

    public EngineContext? Context { get; private set; }

    public void ConfigureModules(ModuleRegistry registry)
    {
        foreach (IEngineModule module in modules)
        {
            registry.Add(module);
        }
    }

    public Result Initialize(EngineContext context)
    {
        Context = context;
        return OnInitialize?.Invoke(context) ?? Result.Success;
    }

    public void Shutdown(EngineContext context)
    {
    }
}

/// <summary>A component the steady systems move.</summary>
internal struct Motion(float position, float velocity) : IComponent
{
    public float Position = position;

    public float Velocity = velocity;

    // Written by hand, as the component generator will emit it.
    public static ComponentInfo Info { get; } = new()
    {
        StableId = StableComponentId.FromFullName(typeof(Motion).FullName!),
        SchemaVersion = 1,
        FullName = typeof(Motion).FullName!,
        IsTag = false,
    };
}

/// <summary>
/// A system that moves every <see cref="Motion"/> through its query, then runs an optional action; counts its runs and
/// keeps the frame number the given source held at its first.
/// </summary>
internal sealed class MotionSystem(Func<long>? frame = null) : ISystem
{
    private Query? _query;

    public Action? OnRun { get; init; }

    public int Runs { get; private set; }

    public long FirstRunFrame { get; private set; } = -1;

    public void Configure(SystemBuilder builder) => _query = builder.Writes<Motion>().Query().Write<Motion>().Build();

    public void Run(in SystemContext context)
    {
        if (Runs++ == 0 && frame is not null)
        {
            FirstRunFrame = frame();
        }

        foreach (ChunkView chunk in _query!)
        {
            Span<Motion> motions = chunk.Write<Motion>();
            for (int row = 0; row < chunk.Count; row++)
            {
                motions[row].Position += motions[row].Velocity * context.DeltaSeconds;
            }
        }

        OnRun?.Invoke();
    }
}
