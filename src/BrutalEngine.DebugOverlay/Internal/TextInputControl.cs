using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Platform;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>
/// Starts and stops the window's text input as ImGui asks, as docs/design/debug-overlay.md section 2 ("Capture: what the game's input may read") says:
/// it stops only text input it started itself, so text input the game started is never stopped.
/// </summary>
/// <remarks>
/// <para>
/// A failed start or stop is retried at the next <see cref="Update(bool)"/>; the first failed start and the first
/// failed stop each log one <see cref="LogLevel.Warning"/>, and later failures log nothing.
/// </para>
/// <para>Owner thread only, like the window.</para>
/// </remarks>
internal sealed class TextInputControl(IWindow window, LogCategory log)
{
    private bool _started;
    private bool _startFailureLogged;
    private bool _stopFailureLogged;

    /// <summary>Follows ImGui's <c>WantTextInput</c> for the frame just started.</summary>
    /// <param name="wanted">
    /// <see langword="true"/>: starts text input when the window's is off and this control hasn't started it;
    /// <see langword="false"/>: stops it when this control started it.
    /// </param>
    public void Update(bool wanted)
    {
        if (wanted && !_started && !window.IsTextInputActive)
        {
            Result started = window.StartTextInput();
            _started = started.IsSuccess;
            LogFailure(started, nameof(IWindow.StartTextInput), ref _startFailureLogged);
        }
        else if (!wanted && _started)
        {
            Stop();
        }
    }

    /// <summary>Stops the text input this control started, if any: when the overlay is disposed.</summary>
    public void Release()
    {
        if (_started)
        {
            Stop();
        }
    }

    private void Stop()
    {
        Result stopped = window.StopTextInput();
        _started = stopped.IsFailure;
        LogFailure(stopped, nameof(IWindow.StopTextInput), ref _stopFailureLogged);
    }

    private void LogFailure(Result result, string call, ref bool logged)
    {
        if (!result.TryGetError(out EngineError error) || logged)
        {
            return;
        }

        logged = true;
        log.Warning($"IWindow.{call} failed; later failures of it aren't logged: {error.Message}");
    }
}
