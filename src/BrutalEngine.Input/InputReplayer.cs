using System;
using BrutalEngine.Core;
using BrutalEngine.Input.Recording;

namespace BrutalEngine.Input;

/// <summary>
/// Plays an <see cref="InputRecording"/> back into an <see cref="InputService"/>, frame by frame, so that a game reads what the
/// recorded one read.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Create"/> gives the service the state that the recording starts with. A loop then takes the frames:
/// </para>
/// <code>
/// while (!replayer.IsFinished)
/// {
///     ReplayFrame frame = replayer.NextFrame();
///     input.BeginFrame(frame.Events, frame.FrameDelta);
///     for (int i = 0; i &lt; frame.FixedSteps; i++)
///     {
///         input.BeginFixedStep();
///         // the game's fixed step
///     }
///
///     // the rest of the game's frame
/// }
/// </code>
/// <para>
/// Real input isn't kept away: pass the replayer's events in place of the platform's. When both are passed, both count.
/// </para>
/// <para>
/// The game's own calls aren't in a recording, so the game makes them again at the same places: pushing and popping contexts,
/// changing bindings, <see cref="InputService.StartRebind"/>, <see cref="InputService.Rebase"/>, and
/// <see cref="InputService.SetMap"/> with a map of the same content.
/// </para>
/// <para>
/// Nor are fixed steps from between <see cref="InputService.StartRecording"/> and the first recorded frame, and nothing tells
/// how many there were. When a context or a binding changed before one, an axis on the mouse's position can read otherwise in
/// <see cref="InputService.Fixed"/>, until the first fixed step of a recorded frame. A recording that is started after the
/// frame's last fixed step, in the game's <c>Update</c> for example, has none. Otherwise make the same steps again between
/// <see cref="Create"/> and the first <see cref="NextFrame"/>.
/// </para>
/// <para>
/// <see cref="InputService.SetMap"/> with a map of other content ends the replay, and so does another replayer for the same
/// service. A recording can be started during a replay. That starts the actions over, so it can change what the game reads,
/// unless it comes right after <see cref="Create"/>.
/// </para>
/// <para>
/// Use a service of its own for this, made with the same map and the same <see cref="InputOptions.TextCapacityBytes"/> as the
/// recorded one. <see cref="Create"/> replaces the player's bindings too, those that the service only keeps for the next save
/// included, so a game that saved them afterwards would save the recorded ones. The input window can be another one, or none.
/// </para>
/// <para>
/// Names of actions and contexts that only an earlier map of the recorded service had aren't in a recording. The recorded
/// service still finds them, and a new one throws an <see cref="ArgumentException"/>.
/// </para>
/// <para>
/// Threading: it belongs to the service's owner thread. Every member throws <see cref="WrongThreadException"/> when called from
/// another one.
/// </para>
/// </remarks>
public sealed class InputReplayer : IDisposable
{
    private readonly InputService _service;
    private readonly InputRecording _recording;
    private readonly ReplayEvents _events;
    private int _bytesLeft;
    private long _frameIndex;
    private bool _isDisposed;

    /// <summary>Creates a replayer before its first frame. Doesn't check anything.</summary>
    /// <param name="service">The service it belongs to, which has the recording's state.</param>
    /// <param name="recording">The recording.</param>
    /// <param name="events">Its events, for the service's input window.</param>
    internal InputReplayer(InputService service, InputRecording recording, ReplayEvents events)
    {
        _service = service;
        _recording = recording;
        _events = events;
        _bytesLeft = recording.Frames.BytesLeft;
    }

    /// <summary>
    /// Whether every frame has been given out, which a recording without a frame has from the start. Stays
    /// <see langword="false"/> for a replay that was ended earlier, so that a loop over it doesn't pass for a whole one:
    /// <see cref="NextFrame"/> throws there.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    public bool IsFinished
    {
        get
        {
            _service.ThrowIfNotOwnerThread("InputReplayer.IsFinished");
            return _bytesLeft == 0;
        }
    }

    /// <summary>The number of frames that <see cref="NextFrame"/> has given out, which is the index of the next one.</summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    public long FrameIndex
    {
        get
        {
            _service.ThrowIfNotOwnerThread("InputReplayer.FrameIndex");
            return _frameIndex;
        }
    }

    /// <summary>
    /// Gives a service the state that a recording starts with: the player's bindings, the context stack, the focus, whether the
    /// pointer is in the window and where it is, and what is held. Then the actions start over as with
    /// <see cref="InputService.Rebase"/>, as they did when the recording started: what is held drives no action until it has been
    /// released and pressed again.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Nothing of the service's own input is left: no edge, no text, and no skip noted by
    /// <see cref="InputService.MarkBatchesSkipped"/>. <see cref="InputService.FrameCount"/>,
    /// <see cref="InputService.FixedStepCount"/> and <see cref="InputService.TruncatedTextCount"/> go on counting from the
    /// service's own start.
    /// </para>
    /// <para>
    /// An earlier replayer of the service is ended.
    /// </para>
    /// <para>
    /// Allocates a buffer for the largest frame of the recording: at most 65,536 events of 40 bytes, and 1 MiB of text.
    /// </para>
    /// </remarks>
    /// <param name="input">The service.</param>
    /// <param name="recording">The recording.</param>
    /// <returns>
    /// The replayer, or the first failure in this order. After a failure and after an exception, the service is as it was, and
    /// an earlier replayer goes on.
    /// <see cref="ErrorKind.InvalidData"/> when the recording is of a map with another <see cref="InputMap.ContentHash"/>, or of
    /// a service with another <see cref="InputOptions.TextCapacityBytes"/>; when the map doesn't have one of its contexts; and
    /// when one of its changed bindings is for a map of another name, is for the same place as one before it, or doesn't fit
    /// the map. No recorder writes such contexts and bindings.
    /// <see cref="ErrorKind.Unsupported"/> for a changed binding with a control that this version doesn't know: the recorded
    /// game used it, so without it the replay would be another one. The bindings are checked one after the other.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="input"/> or <paramref name="recording"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    /// <exception cref="InvalidOperationException">
    /// The recording fits, but an operation of <see cref="InputService.StartRebind"/> listens or has completed: apply or cancel
    /// it first. Or an <see cref="InputRecorder"/> still records what the service is given: stop it first.
    /// </exception>
    public static Result<InputReplayer> Create(InputService input, InputRecording recording)
    {
        ArgumentNullException.ThrowIfNull(input);
        input.ThrowIfNotOwnerThread("InputReplayer.Create");
        ArgumentNullException.ThrowIfNull(recording);
        return input.StartReplay(recording);
    }

    /// <summary>
    /// Gives out the next frame. Pass its events and its time to <see cref="InputService.BeginFrame"/>, then make its fixed
    /// steps.
    /// </summary>
    /// <remarks>
    /// Calls <see cref="InputService.MarkBatchesSkipped"/> when that was called before the recorded frame. Changes nothing else
    /// in the service. Allocates nothing, except when it throws.
    /// </remarks>
    /// <returns>The frame. Its events are valid until the next call.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    /// <exception cref="ObjectDisposedException"><see cref="Dispose"/> was called.</exception>
    /// <exception cref="InvalidOperationException">
    /// Every frame has been given out (<see cref="IsFinished"/>). Or the replay was ended before that, by
    /// <see cref="InputService.SetMap"/> with a map of other content or by another replayer's <see cref="Create"/>.
    /// </exception>
    public ReplayFrame NextFrame()
    {
        _service.ThrowIfNotOwnerThread("InputReplayer.NextFrame");
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        if (_bytesLeft == 0)
        {
            throw new InvalidOperationException("The replay is finished: every frame has been given out. Check IsFinished first.");
        }

        if (!_service.IsReplayedBy(this))
        {
            throw new InvalidOperationException("The replay was ended before its last frame, by another input map or another replayer.");
        }

        RecordingFrames frames = _recording.FramesFrom(_bytesLeft);
        _ = frames.MoveNext();
        _bytesLeft = frames.BytesLeft;
        _frameIndex++;
        if (_bytesLeft == 0)
        {
            _service.EndReplay(this);
        }

        if (frames.BatchesSkipped)
        {
            _service.MarkBatchesSkipped();
        }

        return new ReplayFrame(_events.BatchOf(in frames), frames.FixedSteps, frames.FrameDelta);
    }

    /// <summary>
    /// Ends the replay: <see cref="NextFrame"/> throws from then on. The service stays in the state it is in and goes on with
    /// whatever it is given. Does nothing when it was called before.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    public void Dispose()
    {
        _service.ThrowIfNotOwnerThread("InputReplayer.Dispose");
        _isDisposed = true;
        _service.EndReplay(this);
    }
}
