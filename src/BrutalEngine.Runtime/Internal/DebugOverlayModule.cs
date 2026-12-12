using System;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.DebugOverlay;
using BrutalEngine.Graphics;
using BrutalEngine.World;

namespace BrutalEngine.Runtime.Internal;

/// <summary>
/// The host's wrapper around the debug overlay (docs/design/runtime.md section 9, docs/design/debug-overlay.md section
/// 6): an engine module named <c>DebugOverlay</c> that creates the overlay at start, feeds it each frame's events,
/// timings and GPU pass times, records it after every other module, and disposes it at stop.
/// </summary>
/// <remarks>
/// <para>
/// The host adds it first, so it starts first and its <see cref="BeginFrame"/> and <see cref="Prepare"/> run first; a
/// failed start degrades it. Its <see cref="EngineModule.Record"/> stays the base no-op: the host calls
/// <see cref="RecordLast"/> after every other module's. It makes no overlay call outside <see cref="HostPhase.Running"/>;
/// a minimised wait's batches there reach the overlay with a zero delta and no layout.
/// </para>
/// <para>
/// Main thread only, as every module. <see cref="Start"/> allocates the overlay, its timing buffers and the 64-entry
/// GPU pass buffers. A frame allocates nothing, except: a timing buffer grown when its schedule has more systems than
/// it holds, the device's tick buffer grown by a read with more passes than any before, and a frame slot's upload ring
/// created by the overlay's first draws in it (each frame is then marked non-steady, except a tick buffer growth past
/// 64 passes); the one log line when a frame fills the pass buffer; and the log line of the first failed record of each
/// error kind. Overlays on several threads of one process (as in a test process running hosts in parallel) contend on
/// the process-wide ImGui lock, and a contended entry allocates on the waiting thread; a game's single host doesn't.
/// </para>
/// </remarks>
internal sealed class DebugOverlayModule : EngineModule
{
    /// <summary>The module's name, and its log category.</summary>
    internal const string ModuleName = "DebugOverlay";

    /// <summary>The most GPU pass timings the module reads per frame.</summary>
    internal const int MaxPasses = 64;

    private readonly Func<OverlayOptions, Result<OverlayDriver>> _create;
    private readonly OverlayScheduleTimings[] _scheduleTimings = new OverlayScheduleTimings[3];
    private readonly Schedule[] _schedules = new Schedule[3];
    private readonly SystemTiming[][] _systems = [[], [], []];

    // The last good frame's pass timings and the buffer the next read goes into, swapped on a successful read so a failed
    // read never touches the last good frame's.
    private PassTiming[] _passes = [];
    private PassTiming[] _scratch = [];
    private OverlayDriver? _overlay;
    private GraphicsDevice? _graphics;
    private FixedStepClock? _clock;
    private LogCategory _log;
    private bool _gpuTimingAvailable;
    private int _framesInFlight;

    // The frame the passes belong to (0: none yet, which the overlay shows as pending, so frame 0 itself is never read)
    // and how many there are; the most passes a read gave; whether the pass-limit line was logged; the error kinds whose
    // record failure was logged, and the frame slots the overlay has drawn in, one bit each.
    private long _gpuFrame;
    private int _passCount;
    private int _mostPasses;
    private bool _passLimitLogged;
    private ulong _loggedFailures;
    private ulong _drawnSlots;

    /// <summary>Creates the module; nothing is created until <see cref="Start"/>.</summary>
    /// <param name="create">Creates the overlay from its options; <see langword="null"/> for the real <see cref="Overlay"/>.</param>
    public DebugOverlayModule(Func<OverlayOptions, Result<OverlayDriver>>? create = null)
        : base(new ModuleInfo { Name = ModuleName, OnStartFailure = ModuleFailurePolicy.Degradable })
    {
        _create = create ?? CreateOverlay;
    }

    /// <summary>
    /// The overlay's <see cref="Overlay.Capture"/> after this frame's <see cref="BeginFrame"/>: what the game's input
    /// should leave to the overlay (kept for M2's input path).
    /// </summary>
    internal OverlayCapture Capture { get; private set; }

    /// <summary>
    /// Creates the overlay over the context's graphics device, platform, main window, logger and log tail, and allocates
    /// the timing buffers; returns the overlay's failure unchanged.
    /// </summary>
    public override Result Start(EngineContext context)
    {
        GraphicsDevice graphics = context.Graphics!;
        Result<OverlayDriver> created = _create(new OverlayOptions
        {
            Device = graphics,
            Platform = context.Platform,
            Window = context.Window!,
            Logger = context.Logger,
            LogTail = context.LogTail,
        });
        if (!created.TryGetValue(out OverlayDriver? overlay))
        {
            return created.ToResult();
        }

        ScheduleCollection schedules = context.World.Schedules;
        (_schedules[0], _schedules[1], _schedules[2]) = (schedules[ScheduleLabel.FixedUpdate], schedules[ScheduleLabel.Update], schedules[ScheduleLabel.PostUpdate]);
        for (int i = 0; i < _schedules.Length; i++)
        {
            _systems[i] = new SystemTiming[_schedules[i].SystemCount];
        }

        (_passes, _scratch) = (new PassTiming[MaxPasses], new PassTiming[MaxPasses]);
        (_overlay, _graphics, _clock) = (overlay, graphics, context.FrameClock);
        _log = context.Logger.CreateCategory(ModuleName);
        _gpuTimingAvailable = (graphics.Capabilities.Features & GraphicsFeatures.TimestampQueries) != 0;
        _framesInFlight = context.Options.Graphics.FramesInFlight;
        return Result.Success;
    }

    /// <summary>Disposes the overlay; the host stops the modules before it disposes the device and the window.</summary>
    public override void Stop(EngineContext context)
    {
        OverlayDriver? overlay = _overlay;
        _overlay = null;
        overlay?.Close();
    }

    /// <summary>
    /// In <see cref="HostPhase.Running"/>: reads the GPU pass times of the newest submitted frame still in its slot, then
    /// passes the overlay the pumped events and the frame's delta and keeps its <see cref="Capture"/>.
    /// </summary>
    public override void BeginFrame(in FrameContext frame)
    {
        if (_overlay is null || frame.Phase != HostPhase.Running)
        {
            return;
        }

        ReadPassTimings(in frame);
        _overlay.BeginFrame(new OverlayInput { Events = frame.Engine.Platform.Events, Delta = frame.Timing.Delta });
        Capture = _overlay.Capture;
    }

    /// <summary>
    /// Lays the overlay out with the frame's fixed steps, the clock's spiral count, the three loop schedules' system
    /// timings and the last frame whose GPU pass times were read (the host calls it only in Running).
    /// </summary>
    public override void Prepare(in FrameContext frame)
    {
        if (_overlay is null)
        {
            return;
        }

        int steps = frame.Timing.Steps;
        _scheduleTimings[0] = ScheduleTimings(in frame, 0, ScheduleLabel.FixedUpdate, steps);
        _scheduleTimings[1] = ScheduleTimings(in frame, 1, ScheduleLabel.Update, 1);
        _scheduleTimings[2] = ScheduleTimings(in frame, 2, ScheduleLabel.PostUpdate, 1);
        _overlay.Layout(new OverlayStats
        {
            FixedSteps = steps,
            SpiralCount = _clock!.SpiralCount,
            Schedules = _scheduleTimings,
            GpuTimingAvailable = _gpuTimingAvailable,
            GpuFrameNumber = _gpuFrame,
            GpuPasses = _passes.AsSpan(0, _passCount),
        });
    }

    /// <summary>
    /// Records the overlay into the swapchain image when the acquire gave one (<see cref="AcquireStatus.Acquired"/> or
    /// <see cref="AcquireStatus.Recreated"/>). A frame in which the overlay created GPU objects, or first drew in its
    /// frame slot (the device then creates that slot's upload ring), is marked non-steady; a failure is logged at
    /// <see cref="LogLevel.Warning"/> the first time for each error kind, and the run continues.
    /// </summary>
    internal void RecordLast(in FrameContext frame, CommandList commands, in RenderTarget target)
    {
        if (_overlay is null || target.Status is not (AcquireStatus.Acquired or AcquireStatus.Recreated))
        {
            return;
        }

        SwapchainImage image = target.Image;
        Result<OverlayRecordStats> recorded = _overlay.Record(commands, new OverlayTarget(image.View, image.Width, image.Height, image.Format));
        if (recorded.TryGetValue(out OverlayRecordStats stats))
        {
            // The device creates a frame slot's upload ring at the first transient allocation in that slot, which the
            // overlay's first draws in each slot make.
            ulong slot = stats.DrawCalls > 0 ? 1UL << (int)(_graphics!.FrameNumber % _framesInFlight) : 0;
            if (stats.CreatedResources || (slot & ~_drawnSlots) != 0)
            {
                _drawnSlots |= slot;
                frame.Engine.MarkFrameNonSteady();
            }

            return;
        }

        // ErrorKind's members are below 64, so each has its own bit.
        ulong bit = 1UL << ((int)recorded.Error.Kind & 63);
        if ((_loggedFailures & bit) == 0)
        {
            _loggedFailures |= bit;
            _log.Warning($"The debug overlay couldn't record this frame, so it isn't drawn; later failures of this kind aren't logged: {recorded.Error}");
        }
    }

    // The real overlay behind the driver.
    private static Result<OverlayDriver> CreateOverlay(OverlayOptions options)
    {
        Result<Overlay> created = Overlay.Create(options);
        return created.TryGetValue(out Overlay? overlay) ? new RealOverlay(overlay) : created.Error;
    }

    // Reads, without waiting, the newest submitted frame still in its slot whose timings are ready, newer than the last
    // good one: before the device's BeginFrame reuses a slot, frames FrameNumber - 1 down to FrameNumber - frames in flight
    // are still there. When none is ready, the last good frame's stay. The device grows its tick buffer, allocating, the
    // first time a read frame has more labelled passes than any before it, so that frame is marked non-steady; past 64
    // passes the module can't count them, so a later growth there isn't marked.
    private void ReadPassTimings(in FrameContext frame)
    {
        if (!_gpuTimingAvailable)
        {
            return;
        }

        GraphicsDevice graphics = _graphics!;
        long next = graphics.FrameNumber;
        for (long number = next - 1; number > _gpuFrame && number >= next - _framesInFlight; number--)
        {
            if (graphics.TryGetPassTimings(number, _scratch, out int written))
            {
                (_passes, _scratch, _gpuFrame, _passCount) = (_scratch, _passes, number, written);
                if (written > _mostPasses)
                {
                    _mostPasses = written;
                    frame.Engine.MarkFrameNonSteady();
                }

                if (written == MaxPasses && !_passLimitLogged)
                {
                    _passLimitLogged = true;
                    _log.Information($"A frame has {MaxPasses} or more labelled GPU passes: the debug overlay shows the first {MaxPasses}, and any after them aren't shown.");
                }

                return;
            }
        }
    }

    // A schedule's timings from its last run, into its buffer, grown (allocating, so the frame is marked non-steady) when
    // the schedule now has more systems than the buffer holds.
    private OverlayScheduleTimings ScheduleTimings(in FrameContext frame, int slot, ScheduleLabel label, int runs)
    {
        Schedule schedule = _schedules[slot];
        if (schedule.SystemCount > _systems[slot].Length)
        {
            _systems[slot] = new SystemTiming[schedule.SystemCount];
            frame.Engine.MarkFrameNonSteady();
        }

        int count = schedule.GetTimings(_systems[slot]);
        return new OverlayScheduleTimings(label.Name, runs, _systems[slot].AsMemory(0, count));
    }

    /// <summary>The overlay calls the module makes: the real <see cref="Overlay"/>, or a test's stand-in.</summary>
    /// <remarks>An abstract class rather than an interface, so each frame's calls are virtual calls.</remarks>
    internal abstract class OverlayDriver
    {
        /// <inheritdoc cref="Overlay.Capture"/>
        public abstract OverlayCapture Capture { get; }

        /// <inheritdoc cref="Overlay.BeginFrame(in OverlayInput)"/>
        public abstract void BeginFrame(in OverlayInput input);

        /// <inheritdoc cref="Overlay.Layout(in OverlayStats)"/>
        public abstract void Layout(in OverlayStats stats);

        /// <inheritdoc cref="Overlay.Record(CommandList, in OverlayTarget)"/>
        public abstract Result<OverlayRecordStats> Record(CommandList commands, in OverlayTarget target);

        /// <inheritdoc cref="Overlay.Dispose"/>
        public abstract void Close();
    }

    // Forwards each call to the real overlay.
    private sealed class RealOverlay(Overlay overlay) : OverlayDriver
    {
        public override OverlayCapture Capture => overlay.Capture;

        public override void BeginFrame(in OverlayInput input) => overlay.BeginFrame(in input);

        public override void Layout(in OverlayStats stats) => overlay.Layout(in stats);

        public override Result<OverlayRecordStats> Record(CommandList commands, in OverlayTarget target) => overlay.Record(commands, in target);

        public override void Close() => overlay.Dispose();
    }
}
