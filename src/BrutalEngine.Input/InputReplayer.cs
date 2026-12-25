using System;
using BrutalEngine.Core;
using BrutalEngine.Input.Recording;

namespace BrutalEngine.Input;

/// <summary>
/// Puts an <see cref="InputService"/> into the state that an <see cref="InputRecording"/> starts with.
/// </summary>
/// <remarks>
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
/// Threading: it belongs to the service's owner thread, and <see cref="Create"/> throws a <see cref="WrongThreadException"/>
/// when called from another one.
/// </para>
/// </remarks>
public sealed class InputReplayer
{
    /// <summary>Creates a replayer. Doesn't check anything.</summary>
    /// <param name="events">The recording's events, for the service's input window.</param>
    internal InputReplayer(ReplayEvents events) => Events = events;

    /// <summary>The recording's events, as batches for the service.</summary>
    internal ReplayEvents Events { get; }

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
    /// Allocates a buffer for the largest frame of the recording: at most 65,536 events of 40 bytes, and 1 MiB of text.
    /// </para>
    /// </remarks>
    /// <param name="input">The service.</param>
    /// <param name="recording">The recording.</param>
    /// <returns>
    /// The replayer, or the first failure in this order. After a failure and after an exception, the service is as it was.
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
}
