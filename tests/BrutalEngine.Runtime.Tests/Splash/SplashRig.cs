using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Platform;
using BrutalEngine.Runtime.Splash;
using BrutalEngine.Runtime.Tests.Lifecycle;
using BrutalEngine.Runtime.Tests.Logging;
using BrutalEngine.TestUtilities;
using BrutalEngine.World;

namespace BrutalEngine.Runtime.Tests.Splash;

/// <summary>
/// Runs the real host through <see cref="HeadlessHost"/> with the fake graphics backend (frame plans recorded), a frame
/// probe that journals its hooks with each frame's number and phase, and a system in <c>Update</c> added at the probe's
/// start, so the journal shows which frames ran game work. Each pump advances the clock by 10 ms.
/// </summary>
internal sealed class SplashRig : IDisposable
{
    // At 10 ms a frame, the default 2 s BRUTAL logo is complete at its 201st present (the first credits 0), so frames 0
    // to 200 show it and frame 201 is the first Running frame.
    public const int DefaultFirstRunning = 201;

    public SplashRig(
        Func<EngineOptions, EngineOptions>? configure = null,
        bool graphics = true,
        HeadlessMode headless = HeadlessMode.None,
        TimeSpan? frameTime = null,
        bool probe = true)
    {
        Backend = new FakeGraphicsBackend(new FakeBackendScript { RecordPlans = probe, RecordCalls = probe });
        EngineOptions engine = new HeadlessHostOptions().Engine with
        {
            Headless = headless,
            LeakCheck = true,
            Logging = new LoggingOptions { Console = false, File = false, AdditionalSinks = [Sink] },
        };
        Host = new HeadlessHost(new HeadlessHostOptions
        {
            Engine = configure is null ? engine : configure(engine),
            Graphics = graphics ? Backend : null,
            FrameTime = frameTime ?? TimeSpan.FromMilliseconds(10),
        });
        Game = new SplashGame(this, probe ? new SplashProbe(this) : null);
    }

    public List<string> Journal { get; } = [];

    public List<FrameContext> Begun { get; } = [];

    public RecordingSink Sink { get; } = new();

    public FakeGraphicsBackend Backend { get; }

    public FakeBackendScript Script => Backend.Script;

    public HeadlessHost Host { get; }

    public SplashGame Game { get; }

    // Run at the probe's BeginFrame (after the frame's pump: events queued here reach the next frame) and EndFrame.
    public Action<FrameContext>? OnBegin { get; set; }

    public Action<FrameContext>? OnEnd { get; set; }

    public Func<EngineContext, Result>? OnInitialize { get; set; }

    // The number of the first frame that began in the Running phase; -1 if none.
    public long FirstRunning => Begun.Find(frame => frame.Phase == HostPhase.Running) is { Phase: HostPhase.Running } frame ? frame.FrameNumber : -1;

    // An opaque white logo.
    public static SplashLogo Logo(int width, int height) => SplashLogo.FromRgba(width, height, Enumerable.Repeat((byte)255, width * height * 4).ToArray());

    public HostRunResult Run(int frames) => Host.Run(Game, frames);

    // Queues a key or mouse event of the kind for the main window.
    public void Enqueue(PlatformEventKind kind)
    {
        PlatformEventHeader header = new(kind, Host.Platform.Windows[0].Id, Host.Time.GetTimestamp());
        Host.Platform.Enqueue(kind is PlatformEventKind.KeyDown or PlatformEventKind.KeyUp
            ? PlatformEvent.CreateKey(header, new KeyEventData(Scancode.Space, new Keycode(0x20), KeyModifiers.None, false))
            : PlatformEvent.CreateMouseButton(header, new MouseButtonData(MouseButton.Left, 1, 10f, 10f)));
    }

    // Each submitted frame's splash draw, in order: the push constants (x, y, width, height, target width and height) of
    // its first draw, or empty for a frame that drew nothing. The current backend device's frames only.
    public IEnumerable<float[]> Drawn() => Backend.LastDevice!.Plans.Select(plan =>
    {
        CommandReader reader = new(plan.Commands);
        while (reader.MoveNext())
        {
            if (reader.Kind == CommandKind.PushConstants)
            {
                return MemoryMarshal.Cast<byte, float>(reader.Trailing<byte>()).ToArray();
            }
        }

        return [];
    });

    // The log entries as "Level Message".
    public List<string> Log() => Sink.Entries.ConvertAll(entry => $"{entry.Level} {entry.Message}");

    public void Dispose() => Host.Dispose();

    internal sealed class SplashGame(SplashRig rig, SplashProbe? probe) : IGame
    {
        public void ConfigureModules(ModuleRegistry registry)
        {
            if (probe is not null)
            {
                registry.Add(probe);
            }
        }

        public Result Initialize(EngineContext context)
        {
            rig.Journal.Add("initialize");
            return rig.OnInitialize?.Invoke(context) ?? Result.Success;
        }

        public void Shutdown(EngineContext context) => rig.Journal.Add("shutdown");
    }

    /// <summary>
    /// A frame module that journals its hooks as "N begin", "N extract", "N prepare", "N record" and "N end", and adds a
    /// system to <c>Update</c> at its start that journals "update" at each run.
    /// </summary>
    internal sealed class SplashProbe(SplashRig rig) : EngineModule(new ModuleInfo { Name = "probe" })
    {
        public override Result Start(EngineContext context)
        {
            context.World.Schedules[ScheduleLabel.Update].Add(new JournalSystem(rig.Journal, "update", journalRuns: true), new SystemOptions { Name = "update" });
            return Result.Success;
        }

        public override void BeginFrame(in FrameContext frame)
        {
            rig.Journal.Add($"{frame.FrameNumber} begin");
            rig.Begun.Add(frame);
            rig.OnBegin?.Invoke(frame);
        }

        public override void Extract(in FrameContext frame) => rig.Journal.Add($"{frame.FrameNumber} extract");

        public override void Prepare(in FrameContext frame) => rig.Journal.Add($"{frame.FrameNumber} prepare");

        public override void Record(in FrameContext frame, CommandList commands, in RenderTarget target) => rig.Journal.Add($"{frame.FrameNumber} record");

        public override void EndFrame(in FrameContext frame)
        {
            rig.Journal.Add($"{frame.FrameNumber} end");
            rig.OnEnd?.Invoke(frame);
        }
    }
}
