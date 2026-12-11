using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Platform;
using BrutalEngine.Runtime;

namespace HelloWindow;

/// <summary>
/// <c>--exercise-resize</c>: shrinks the main window's content to three quarters of its size at a third of the scene's
/// frames, and restores it at two thirds, so the host recreates the swapchain twice under the scene. The scene's frames
/// are counted from its first frame (the first after the splash) to the run's frame limit, so both resizes land in the
/// scene however long the splash takes on a machine. Each resize frame is marked non-steady, since it logs and makes the
/// platform allocate.
/// </summary>
internal sealed class ResizeExerciser() : EngineModule(new ModuleInfo { Name = "HelloWindow.ResizeExerciser" })
{
    private IWindow? _window;
    private long _frameLimit;
    private long _sceneStart = -1;
    private int _resizes;
    private WindowSize _original;
    private LogCategory _log;

    /// <summary>
    /// Whether the exerciser failed (logged as an error): the platform refused a resize, or the run ended before both
    /// resizes (in the splash, after a one-frame scene, or early through a closed window or another exit request). The
    /// run then exits with code 4.
    /// </summary>
    public bool Failed { get; private set; }

    /// <summary>Needs the run's frame limit and its main window.</summary>
    /// <param name="context">The run's context.</param>
    /// <returns>Success, or <see cref="ErrorKind.InvalidData"/> without a frame limit or <see cref="ErrorKind.Unsupported"/>
    /// without a window (<c>--no-graphics</c>): either fails start-up (exit code 3).</returns>
    public override Result Start(EngineContext context)
    {
        if (context.Options.FrameLimit is not { } frameLimit)
        {
            return new EngineError(ErrorKind.InvalidData, "--exercise-resize needs --frames: it resizes at a third and at two thirds of the scene.");
        }

        if (context.Window is not { } window)
        {
            return new EngineError(ErrorKind.Unsupported, "--exercise-resize needs a window, and this run has none.");
        }

        _frameLimit = frameLimit;
        _window = window;
        _log = context.Logger.CreateCategory("HelloWindow");
        return Result.Success;
    }

    /// <summary>Resizes the window once a scene frame reaches the next resize's frame number; splash frames are skipped.</summary>
    /// <param name="frame">The frame.</param>
    public override void BeginFrame(in FrameContext frame)
    {
        if (_window is null || _resizes == 2 || frame.Phase != HostPhase.Running)
        {
            return;
        }

        if (_sceneStart < 0)
        {
            _sceneStart = frame.FrameNumber;
        }

        long due = _sceneStart + ((_resizes + 1) * (_frameLimit - _sceneStart) / 3);
        if (frame.FrameNumber < due)
        {
            return;
        }

        if (_resizes++ == 0)
        {
            _original = _window.ContentSize;
        }

        WindowSize size = _resizes == 1 ? new(int.Max(1, _original.Width * 3 / 4), int.Max(1, _original.Height * 3 / 4)) : _original;
        frame.Engine.MarkFrameNonSteady();
        _log.Information($"Resizing the window to {size.Width}x{size.Height} (at frame {frame.FrameNumber}, scene frame {frame.FrameNumber - _sceneStart})");
        if (_window.SetContentSize(size).TryGetError(out EngineError error))
        {
            Failed = true;
            _log.Error($"The platform refused the resize to {size.Width}x{size.Height}: {error}");
        }
    }

    /// <summary>Fails the exerciser if the run ended before both resizes.</summary>
    /// <param name="context">The run's context.</param>
    public override void Stop(EngineContext context)
    {
        if (_window is not null && _resizes < 2)
        {
            Failed = true;
            _log.Error($"--exercise-resize made {_resizes} of its 2 resizes: the run ended {(_sceneStart < 0 ? "in the splash" : "too early in the scene")}.");
        }
    }
}
