using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Platform;
using BrutalEngine.Runtime;
using BrutalEngine.TestUtilities;
using Xunit;

namespace HelloWindow.Tests;

/// <summary>
/// The game and its modules on the headless host with the fake graphics backend: the scene after the splash, the driver
/// check, the resize exerciser and the exit code.
/// </summary>
public sealed class HelloWindowGameTests
{
    // The host's headless splash at the default BRUTAL logo duration: its first 120 presented frames (runtime note,
    // section 5, "Timing and skipping").
    private const int SplashFrames = 120;

    public static TheoryData<HostExitCode, bool, HostExitCode> ExitCodes => new()
    {
        { HostExitCode.Success, false, HostExitCode.Success },
        { HostExitCode.Success, true, HostExitCode.RuntimeFailure },
        { HostExitCode.ValidationMessages, false, HostExitCode.ValidationMessages },
        { HostExitCode.ValidationMessages, true, HostExitCode.RuntimeFailure },
        { HostExitCode.StartupFailed, true, HostExitCode.StartupFailed },
        { HostExitCode.RuntimeFailure, true, HostExitCode.RuntimeFailure },
        { HostExitCode.Usage, true, HostExitCode.Usage },
        { HostExitCode.Crashed, true, HostExitCode.Crashed },
    };

    [Fact]
    public void Scene_ClearsEveryFrame()
    {
        FakeGraphicsBackend backend = new(new FakeBackendScript { RecordPlans = true });
        using HeadlessHost host = Host(backend, HeadlessMode.Offscreen);

        HostRunResult result = host.Run(new HelloWindowGame(new SampleOptions()), SplashFrames + 10);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        IReadOnlyList<RecordedPlan> plans = backend.LastDevice!.Plans;
        Assert.Equal(SplashFrames + 10, plans.Count);

        // The splash draws into each acquired image, which tells the test that image's view.
        Dictionary<SwapchainImageUse, ulong> views = [];
        for (int frame = 0; frame < SplashFrames; frame++)
        {
            Pass splash = Read(plans[frame]);
            Assert.Equal((1, 1), (splash.Passes, splash.Draws));
            views[splash.Image] = splash.Attachment.View;
        }

        // Then every frame clears its acquired image to that frame's colour, and draws nothing.
        for (int frame = SplashFrames; frame < plans.Count; frame++)
        {
            Pass scene = Read(plans[frame]);
            Assert.Equal((1, 0), (scene.Passes, scene.Draws));
            Assert.Equal(views[scene.Image], scene.Attachment.View);
            Assert.Equal((LoadOp.Clear, StoreOp.Store, Expected(frame)), (scene.Attachment.Load, scene.Attachment.Store, scene.Attachment.ClearColor));
        }

        Assert.NotEqual(Expected(SplashFrames), Expected(SplashFrames + 1));
    }

    [Fact]
    public void Scene_ClearsFramesThatRecreateTheSwapchain()
    {
        // The probe applies each resize to the window's pixel size, as a platform would, so the next acquire recreates
        // the swapchain; it records each scene frame's acquire status and the backend id of its image's view.
        FakeGraphicsBackend backend = new(new FakeBackendScript { RecordPlans = true });
        Probe probe = new() { Track = true, ApplyResizes = true, Backend = backend };
        using HeadlessHost host = Host(backend, HeadlessMode.None, new WindowSize(400, 300));

        HostRunResult result = host.Run(new ProbedGame(new HelloWindowGame(new SampleOptions { ExerciseResize = true }), probe), 300);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        IReadOnlyList<RecordedPlan> plans = backend.LastDevice!.Plans;
        Assert.Equal(300, plans.Count);
        int sceneStart = probe.Phases.IndexOf(HostPhase.Running);
        List<int> recreated = [];
        for (int frame = sceneStart; frame < plans.Count; frame++)
        {
            (AcquireStatus status, ulong view) = probe.Targets[frame];
            if (status == AcquireStatus.Recreated)
            {
                recreated.Add(frame);
            }

            Pass scene = Read(plans[frame]);
            Assert.Equal((1, 0), (scene.Passes, scene.Draws));
            Assert.Equal(view, scene.Attachment.View);
            Assert.Equal((LoadOp.Clear, StoreOp.Store, Expected(frame)), (scene.Attachment.Load, scene.Attachment.Store, scene.Attachment.ClearColor));
        }

        // Exactly the two resize frames recreated the swapchain, and each was cleared above.
        Assert.Equal([sceneStart + ((300 - sceneStart) / 3), sceneStart + (2 * (300 - sceneStart) / 3)], recreated);
    }

    [Fact]
    public void Scene_SteadyStateFrames_AllocateNothing()
    {
        // Recording calls and plans allocates in the fake, so both are off.
        FakeGraphicsBackend backend = new(new FakeBackendScript { RecordCalls = false });
        using HeadlessHost host = Host(backend, HeadlessMode.Offscreen);

        HostRunResult result = host.Run(new HelloWindowGame(new SampleOptions()), SplashFrames + 60);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.True(result.SteadyStateFrames >= 50, $"{result.SteadyStateFrames} steady-state frames");
        Assert.Equal(0, result.SteadyStateAllocatedBytes);
    }

    [Fact]
    public void RequireDriver_Mismatch_Exit3()
    {
        using HeadlessHost host = Host(new FakeGraphicsBackend(new FakeBackendScript()), HeadlessMode.Offscreen);

        HostRunResult result = host.Run(new HelloWindowGame(new SampleOptions { RequireDriver = "MesaLlvmpipe" }), SplashFrames + 10);

        // The modules start before the splash, so no frame runs.
        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        HostFailure failure = Assert.NotNull(result.Failure);
        Assert.Equal((HostStep.Modules, ErrorKind.NotFound), (failure.Step, failure.Error.Kind));
        Assert.Contains("--require-driver MesaLlvmpipe: the device's driver is Fake.", failure.Error.Message, StringComparison.Ordinal);
        Assert.Equal(0, result.FramesRun);
    }

    [Fact]
    public void RequireDriver_MismatchInARunThatEndsInTheSplash_Exit3()
    {
        using HeadlessHost host = Host(new FakeGraphicsBackend(new FakeBackendScript()), HeadlessMode.Offscreen);

        HostRunResult result = host.Run(new HelloWindowGame(new SampleOptions { RequireDriver = "MesaLlvmpipe" }), SplashFrames / 2);

        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        HostFailure failure = Assert.NotNull(result.Failure);
        Assert.Equal((HostStep.Modules, ErrorKind.NotFound), (failure.Step, failure.Error.Kind));
    }

    [Fact]
    public void RequireDriver_MismatchWithExerciseResize_FailsBeforeTheExerciserStarts()
    {
        // The driver check is registered first, so the exerciser never starts and reports no resize failure of its own.
        HelloWindowGame game = new(new SampleOptions { RequireDriver = "MesaLlvmpipe", ExerciseResize = true });
        using HeadlessHost host = Host(new FakeGraphicsBackend(new FakeBackendScript()), HeadlessMode.Offscreen);

        HostRunResult result = host.Run(game, SplashFrames + 10);

        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        HostFailure failure = Assert.NotNull(result.Failure);
        Assert.Equal((HostStep.Modules, ErrorKind.NotFound), (failure.Step, failure.Error.Kind));
        Assert.False(game.ResizeFailed);
        Assert.Equal(HostExitCode.StartupFailed, HelloWindowGame.ExitCode(result.ExitCode, game.ResizeFailed));
    }

    [Fact]
    public void RequireDriver_MatchInARunThatEndsInTheSplash_Runs()
    {
        using HeadlessHost host = Host(new FakeGraphicsBackend(new FakeBackendScript()), HeadlessMode.Offscreen);

        HostRunResult result = host.Run(new HelloWindowGame(new SampleOptions { RequireDriver = "Fake" }), SplashFrames / 2);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(SplashFrames / 2, result.FramesRun);
    }

    [Fact]
    public void RequireDriver_SameNameInAnyCase_Runs()
    {
        using HeadlessHost host = Host(new FakeGraphicsBackend(new FakeBackendScript()), HeadlessMode.Offscreen);

        HostRunResult result = host.Run(new HelloWindowGame(new SampleOptions { RequireDriver = "fAKE" }), SplashFrames + 10);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(SplashFrames + 10, result.FramesRun);
    }

    [Fact]
    public void RequireDriver_NoGraphicsDevice_Exit3()
    {
        using HeadlessHost host = Host(null, HeadlessMode.None);

        HostRunResult result = host.Run(new HelloWindowGame(new SampleOptions { RequireDriver = "Fake" }), 10);

        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        HostFailure failure = Assert.NotNull(result.Failure);
        Assert.Equal(HostStep.Modules, failure.Step);
        Assert.Contains("the device's driver is none (no graphics device).", failure.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExerciseResize_ResizesTwice()
    {
        Probe probe = new() { Track = true };
        HelloWindowGame game = new(new SampleOptions { ExerciseResize = true });
        using HeadlessHost host = Host(new FakeGraphicsBackend(new FakeBackendScript()), HeadlessMode.None, new WindowSize(400, 300));

        HostRunResult result = host.Run(new ProbedGame(game, probe), 300);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal([new WindowSize(300, 225), new WindowSize(400, 300)], probe.Calls);

        // Counted from the scene's first frame: the first at a third of the scene's frames, the second at two thirds, both
        // after the splash (which ends after frame 100, a third of the run).
        Assert.Equal(300, probe.CallsAtFrame.Count);
        int sceneStart = probe.Phases.IndexOf(HostPhase.Running);
        Assert.True(sceneStart > 100, $"the scene starts at frame {sceneStart}");
        int first = sceneStart + ((300 - sceneStart) / 3);
        int second = sceneStart + (2 * (300 - sceneStart) / 3);
        Assert.Equal((0, 1, 1, 2, 2), (probe.CallsAtFrame[first - 1], probe.CallsAtFrame[first], probe.CallsAtFrame[second - 1], probe.CallsAtFrame[second], probe.CallsAtFrame[299]));
        Assert.False(game.ResizeFailed);
    }

    [Fact]
    public void ExerciseResize_RunEndsBetweenTheResizes_Exit4()
    {
        // In a 300-frame run on the windowed fake, the scene starts after frame 100, so its resizes come after frame 166
        // and after frame 233; the probe ends the run at frame 200, between them (asserted below).
        Probe probe = new() { Track = true, ExitAt = 200 };
        HelloWindowGame game = new(new SampleOptions { ExerciseResize = true });
        using HeadlessHost host = Host(new FakeGraphicsBackend(new FakeBackendScript()), HeadlessMode.None);

        HostRunResult result = host.Run(new ProbedGame(game, probe), 300);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(201, result.FramesRun);
        int sceneStart = probe.Phases.IndexOf(HostPhase.Running);
        Assert.InRange(200, sceneStart + ((300 - sceneStart) / 3), (sceneStart + (2 * (300 - sceneStart) / 3)) - 1);
        Assert.Equal([new WindowSize(960, 540)], probe.Calls);
        Assert.True(game.ResizeFailed);
        Assert.Equal(HostExitCode.RuntimeFailure, HelloWindowGame.ExitCode(result.ExitCode, game.ResizeFailed));
    }

    [Fact]
    public void ExerciseResize_RunEndsInTheSplash_Exit4()
    {
        Probe probe = new() { Track = true };
        HelloWindowGame game = new(new SampleOptions { ExerciseResize = true });
        using HeadlessHost host = Host(new FakeGraphicsBackend(new FakeBackendScript()), HeadlessMode.None);

        HostRunResult result = host.Run(new ProbedGame(game, probe), 60);

        // No scene frame, so no resize: the host's run passes, and the game fails it.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.DoesNotContain(HostPhase.Running, probe.Phases);
        Assert.Empty(probe.Calls);
        Assert.True(game.ResizeFailed);
        Assert.Equal(HostExitCode.RuntimeFailure, HelloWindowGame.ExitCode(result.ExitCode, game.ResizeFailed));
    }

    [Fact]
    public void ExerciseResize_ResizeFrames_AreNonSteady()
    {
        FakeGraphicsBackend backend = new(new FakeBackendScript { RecordCalls = false });
        using HeadlessHost host = Host(backend, HeadlessMode.None);

        HostRunResult result = host.Run(new HelloWindowGame(new SampleOptions { ExerciseResize = true }), 300);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.True(result.SteadyStateFrames >= 100, $"{result.SteadyStateFrames} steady-state frames");
        Assert.Equal(0, result.SteadyStateAllocatedBytes);
    }

    [Fact]
    public void ExerciseResize_Off_NeverResizes()
    {
        Probe probe = new() { Track = true };
        using HeadlessHost host = Host(new FakeGraphicsBackend(new FakeBackendScript()), HeadlessMode.None);

        HostRunResult result = host.Run(new ProbedGame(new HelloWindowGame(new SampleOptions()), probe), 300);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(300, probe.CallsAtFrame.Count);
        Assert.Empty(probe.Calls);
    }

    [Fact]
    public void ExerciseResize_Refused_Exit4()
    {
        Probe probe = new() { Track = true, OnStart = window => window.FailNext(nameof(IWindow.SetContentSize), new EngineError(ErrorKind.Native, "refused by the test")) };
        HelloWindowGame game = new(new SampleOptions { ExerciseResize = true });
        using HeadlessHost host = Host(new FakeGraphicsBackend(new FakeBackendScript()), HeadlessMode.None);

        HostRunResult result = host.Run(new ProbedGame(game, probe), 300);

        // The host's run passes; the game turns it into a runtime failure, and still makes the second resize.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.True(game.ResizeFailed);
        Assert.Equal(HostExitCode.RuntimeFailure, HelloWindowGame.ExitCode(result.ExitCode, game.ResizeFailed));
        Assert.Equal(2, probe.Calls.Count);
    }

    [Fact]
    public void ExerciseResize_NoWindow_Exit3()
    {
        using HeadlessHost host = Host(null, HeadlessMode.None);

        HostRunResult result = host.Run(new HelloWindowGame(new SampleOptions { ExerciseResize = true }), 10);

        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        HostFailure failure = Assert.NotNull(result.Failure);
        Assert.Equal((HostStep.Modules, ErrorKind.Unsupported), (failure.Step, failure.Error.Kind));
        Assert.Contains("--exercise-resize needs a window", failure.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExerciseResize_NoFrameLimit_Exit3()
    {
        // GameHost directly: the headless host always sets a frame limit. The probe ends a run that gets past the check.
        using FakePlatform platform = new(new FakePlatformOptions { Headless = HeadlessMode.None }) { PumpAdvance = TimeSpan.FromSeconds(1.0 / 60) };
        EngineOptions options = HelloWindowGame.CreateEngineOptions(new SampleOptions()) with
        {
            Logging = new LoggingOptions { File = false },
            Backends = new HostBackends
            {
                CreatePlatform = _ => new Result<IPlatform>(platform),
                Graphics = new FakeGraphicsBackend(new FakeBackendScript()),
                ShowFatalError = (_, _) => true,
            },
        };

        HostRunResult result = GameHost.Execute(new ProbedGame(new HelloWindowGame(new SampleOptions { ExerciseResize = true }), new Probe { ExitAt = 10 }), options);

        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        HostFailure failure = Assert.NotNull(result.Failure);
        Assert.Equal((HostStep.Modules, ErrorKind.InvalidData), (failure.Step, failure.Error.Kind));
        Assert.Contains("--exercise-resize needs --frames", failure.Error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(ExitCodes))]
    public void ExitCode_ResizeFailure_FailsOnlyAPassingRun(HostExitCode host, bool resizeFailed, HostExitCode expected)
    {
        Assert.Equal(expected, HelloWindowGame.ExitCode(host, resizeFailed));
    }

    [Fact]
    public void CreateEngineOptions_NamesAndEngineArguments()
    {
        string[] arguments = ["--validation", "--gpu", "type:cpu"];

        EngineOptions options = HelloWindowGame.CreateEngineOptions(new SampleOptions { EngineArguments = arguments });

        Assert.Equal(("BrutalEngine", "HelloWindow"), (options.Organization, options.Application));
        Assert.Equal(arguments, options.CommandLine);
    }

    // The scene's colour for a frame, written out here from the README's description: a slow cycle of linear values.
    private static ColorValue Expected(long frame)
    {
        float t = frame / 90.0f;
        return new ColorValue(0.25f + (0.2f * MathF.Sin(t)), 0.25f + (0.2f * MathF.Sin(t + 2.1f)), 0.25f + (0.2f * MathF.Sin(t + 4.2f)), 1.0f);
    }

    private static HeadlessHost Host(FakeGraphicsBackend? backend, HeadlessMode headless, WindowSize? size = null) =>
        new(new HeadlessHostOptions
        {
            Engine = HelloWindowGame.CreateEngineOptions(new SampleOptions()) with
            {
                Headless = headless,
                Logging = new LoggingOptions { File = false }, // the fake platform deletes its folder at dispose
                Window = new WindowOptions { ContentSize = size ?? new WindowSize(1280, 720) },
            },
            Graphics = backend,
        });

    // The render passes and draws of a frame's plan, the first pass's attachment, and the image the frame acquired.
    private static Pass Read(RecordedPlan plan)
    {
        int passes = 0;
        int draws = 0;
        AttachmentCommand attachment = default;
        CommandReader reader = new(plan.Commands);
        while (reader.MoveNext())
        {
            if (reader.Kind == CommandKind.BeginRenderPass)
            {
                ReadOnlySpan<AttachmentCommand> attachments = reader.Trailing<AttachmentCommand>();
                Assert.Equal(1, attachments.Length);
                attachment = passes++ == 0 ? attachments[0] : attachment;
            }
            else if (reader.Kind == CommandKind.Draw)
            {
                draws++;
            }
        }

        Assert.Equal(1, plan.Acquired.Length);
        return new Pass(passes, draws, attachment, plan.Acquired[0]);
    }

    private readonly record struct Pass(int Passes, int Draws, AttachmentCommand Attachment, SwapchainImageUse Image);

    // The game with a probe module added after its own, so the probe's frame hooks run after the game's modules'.
    private sealed class ProbedGame(HelloWindowGame game, Probe probe) : IGame
    {
        public void ConfigureModules(ModuleRegistry modules)
        {
            game.ConfigureModules(modules);
            modules.Add(probe);
        }

        public Result Initialize(EngineContext context) => game.Initialize(context);

        public void Shutdown(EngineContext context) => game.Shutdown(context);
    }

    private sealed class Probe() : EngineModule(new ModuleInfo { Name = "Tests.Probe" })
    {
        private FakePlatformWindow? _window;

        // Whether to read the window's recorded resizes and the phase each frame (which allocates).
        public bool Track { get; init; }

        // Whether to apply each new resize to the window's pixel size, so the swapchain is recreated (needs Track).
        public bool ApplyResizes { get; init; }

        // When set, Record notes each scene frame's acquire status and its image view's backend id in Targets.
        public FakeGraphicsBackend? Backend { get; init; }

        // The phase of each frame's BeginFrame, by frame number.
        public List<HostPhase> Phases { get; } = [];

        public Dictionary<long, (AcquireStatus Status, ulong View)> Targets { get; } = [];

        public Action<FakePlatformWindow>? OnStart { get; init; }

        // The frame whose BeginFrame asks the host to exit, if any.
        public long ExitAt { get; init; } = -1;

        // How many resizes the window had recorded at each frame's BeginFrame, by frame number.
        public List<int> CallsAtFrame { get; } = [];

        // The resizes the window recorded, read when the modules stop (before the host disposes the window).
        public List<WindowSize> Calls { get; } = [];

        public override Result Start(EngineContext context)
        {
            _window = (FakePlatformWindow?)context.Window;
            if (_window is not null)
            {
                OnStart?.Invoke(_window);
            }

            return Result.Success;
        }

        public override void BeginFrame(in FrameContext frame)
        {
            if (Track && _window is not null)
            {
                IReadOnlyList<WindowSize> calls = _window.ContentSizeCalls;
                if (ApplyResizes && calls.Count > CallsAtFrame.LastOrDefault())
                {
                    _window.ChangePixelSize(calls[^1]);
                }

                CallsAtFrame.Add(calls.Count);
                Phases.Add(frame.Phase);
            }

            if (frame.FrameNumber == ExitAt)
            {
                frame.Engine.RequestExit();
            }
        }

        public override void Record(in FrameContext frame, CommandList commands, in RenderTarget target)
        {
            if (Backend is not null && target.Status is AcquireStatus.Acquired or AcquireStatus.Recreated)
            {
                Targets[frame.FrameNumber] = (target.Status, Backend.LastDevice!.Objects.GetId(target.Image.View));
            }
        }

        public override void Stop(EngineContext context)
        {
            if (_window is not null)
            {
                Calls.AddRange(_window.ContentSizeCalls);
            }
        }
    }
}
