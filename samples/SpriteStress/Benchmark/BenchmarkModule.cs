using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Runtime;
using BrutalEngine.World;

namespace SpriteStress.Benchmark;

/// <summary>
/// The benchmark's frame module (README, "Benchmark"): counts the frames of the game's run (the host's
/// <see cref="HostPhase.Running"/> phase), skips the warm-up, records one <see cref="FrameSample"/> per measured frame
/// into <see cref="Samples"/>, and asks the host to exit once they are recorded.
/// </summary>
/// <remarks>
/// <para>
/// <b>Times.</b> Simulation: the system timings of the frame's schedules (<see cref="Schedule.GetTimings"/>), with the
/// <see cref="ScheduleLabel.FixedUpdate"/> run counted once per fixed step the frame ran (the timings hold its last
/// run). Render, with a graphics device: the platform clock from this module's <c>Extract</c> to its <c>EndFrame</c>, so
/// the device's wait for a frame slot in <c>BeginFrame</c> isn't in it, and the swapchain acquire is. GPU, with
/// timestamp queries: the sum of the frame's labelled passes (<see cref="GraphicsDevice.TryGetPassTimings"/>; the first 64
/// of them, the size of the module's pass buffer, so a frame with more reads a partial sum), read at
/// each later frame's <c>BeginFrame</c> while the frame is among the last frames in flight; with a graphics device the
/// run lasts that many frames past the measured ones, so each one's last chance comes. A frame whose timings weren't
/// complete in time, or that has no labelled pass, has no GPU time.
/// </para>
/// <para>
/// Main thread only, as the host calls it. Its frame hooks allocate nothing, except on the frame in which a schedule's
/// <see cref="Schedule.SystemCount"/> first exceeds the timing buffer, which it grows and marks non-steady.
/// </para>
/// </remarks>
internal sealed class BenchmarkModule : EngineModule
{
    /// <summary>The module's name.</summary>
    public const string ModuleName = "SpriteStress.Benchmark";

    private readonly BenchmarkOptions _options;
    private readonly PassTiming[] _passes = new PassTiming[64];
    private SystemTiming[] _timings = [];
    private EngineContext? _context;
    private GraphicsDevice? _graphics;
    private TimeProvider _clock = TimeProvider.System;
    private bool _timestamps;
    private int _framesInFlight;
    private long _frames;
    private long _renderStart;
    private long _deviceFrame;
    private bool _extracted;

    /// <summary>Creates the module, with a ring of <see cref="BenchmarkOptions.Frames"/> samples. Allocates.</summary>
    /// <param name="options">The benchmark's options.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    public BenchmarkModule(BenchmarkOptions options)
        : base(new ModuleInfo { Name = ModuleName })
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        Samples = new FrameSampleRing(options.Frames);
    }

    /// <summary>The measured frames' samples, oldest first.</summary>
    public FrameSampleRing Samples { get; }

    /// <summary>
    /// The swapchain's present mode in use at the first frame of the game's run (<c>fifo</c>, <c>fifo-relaxed</c>,
    /// <c>mailbox</c> or <c>immediate</c>), or <c>none</c> before it and without a graphics device.
    /// </summary>
    public string PresentMode { get; private set; } = "none";

    /// <summary>Takes the run's clock and graphics device. Allocates nothing.</summary>
    /// <param name="context">The run's services.</param>
    /// <returns><see cref="Result.Success"/>.</returns>
    public override Result Start(EngineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _clock = context.Platform.Clock;
        _graphics = context.Graphics;
        _timestamps = _graphics is not null && (_graphics.Capabilities.Features & GraphicsFeatures.TimestampQueries) != 0;
        _framesInFlight = _graphics is null ? 0 : context.Options.Graphics.FramesInFlight;
        return Result.Success;
    }

    /// <summary>Reads the GPU times of the measured frames still in flight.</summary>
    /// <param name="frame">The frame.</param>
    public override void BeginFrame(in FrameContext frame)
    {
        _extracted = false;
        if (frame.Phase != HostPhase.Running || !_timestamps)
        {
            return;
        }

        for (int i = Math.Max(0, Samples.Count - _framesInFlight); i < Samples.Count; i++)
        {
            FrameSample sample = Samples[i];
            if (double.IsNaN(sample.GpuMilliseconds) && _graphics!.TryGetPassTimings(sample.DeviceFrame, _passes, out int written) && written > 0)
            {
                double total = 0;
                for (int pass = 0; pass < written; pass++)
                {
                    total += _passes[pass].Milliseconds;
                }

                Samples.SetGpu(i, total);
            }
        }
    }

    /// <summary>Starts the frame's render time and notes the device's frame number.</summary>
    /// <param name="frame">The frame.</param>
    public override void Extract(in FrameContext frame)
    {
        _extracted = true;
        _renderStart = _clock.GetTimestamp();
        _deviceFrame = _graphics!.FrameNumber;
        if (PresentMode == "none")
        {
            PresentMode = _graphics.GetSwapchainInfo(_context!.Swapchain).PresentMode switch
            {
                BrutalEngine.Graphics.PresentMode.Fifo => "fifo",
                BrutalEngine.Graphics.PresentMode.FifoRelaxed => "fifo-relaxed",
                BrutalEngine.Graphics.PresentMode.Mailbox => "mailbox",
                _ => "immediate",
            };
        }
    }

    /// <summary>
    /// Counts the frame, records it when it is measured, and asks the host to exit after the last frame the benchmark
    /// needs. A minimised iteration (graphics without <c>Extract</c>) isn't a frame.
    /// </summary>
    /// <param name="frame">The frame.</param>
    public override void EndFrame(in FrameContext frame)
    {
        if (frame.Phase != HostPhase.Running || (_graphics is not null && !_extracted))
        {
            return;
        }

        // Every frame reads the timings, so the buffer grows in the first one, which the host never counts as steady.
        double render = _graphics is null ? double.NaN : (_clock.GetTimestamp() - _renderStart) * 1000.0 / _clock.TimestampFrequency;
        EcsWorld world = _context!.World;
        double simulation = (frame.Timing.Steps * Milliseconds(world.Schedules[ScheduleLabel.FixedUpdate]))
            + Milliseconds(world.Schedules[ScheduleLabel.Update]) + Milliseconds(world.Schedules[ScheduleLabel.PostUpdate]);
        long index = _frames++;
        if (index >= _options.Warmup && index < _options.Warmup + _options.Frames)
        {
            Samples.Record(new FrameSample(_graphics is null ? -1 : _deviceFrame, simulation, render, double.NaN));
        }

        if (index + 1 == (long)_options.Warmup + _options.Frames + _framesInFlight)
        {
            _context!.RequestExit();
        }
    }

    // The total of a schedule's last-run timings.
    private double Milliseconds(Schedule schedule)
    {
        if (_timings.Length < schedule.SystemCount)
        {
            _timings = new SystemTiming[schedule.SystemCount];
            _context!.MarkFrameNonSteady();
        }

        int count = schedule.GetTimings(_timings);
        TimeSpan total = TimeSpan.Zero;
        for (int i = 0; i < count; i++)
        {
            total += _timings[i].Elapsed;
        }

        return total.TotalMilliseconds;
    }
}
