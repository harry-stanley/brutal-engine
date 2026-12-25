using System;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Input.Recording;
using BrutalEngine.Platform;

namespace BrutalEngine.Input;

// Recording what the service is given.
public sealed partial class InputService
{
    // The one that records now. The service lets go of it when its recording ends, so that its buffer can go too.
    private InputRecorder? _recorder;

    /// <summary>
    /// Starts to record what the service is given, for a bug report or a test: from the next <see cref="BeginFrame"/> on, until
    /// <see cref="InputRecorder.Stop"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The recording starts with the state of this moment: the map's hash, the player's changes to the bindings, the context
    /// stack, whether the input window has the focus and the pointer, where the pointer is, and what is held. Then the actions
    /// start over as with <see cref="Rebase"/>, because a replay starts without what has happened before: a key or mouse button
    /// that is down drives no action until it has been released and pressed again.
    /// </para>
    /// <para>
    /// Each frame has the events of its batch that input uses, its time, whether <see cref="MarkBatchesSkipped"/> came before
    /// it, and the number of <see cref="BeginFixedStep"/> calls until the next one. Steps before the first recorded frame aren't
    /// in the recording. Start it after the frame's last fixed step, in the game's <c>Update</c> for example, and there are
    /// none; <see cref="InputReplayer"/> says when they matter.
    /// </para>
    /// <para>
    /// The game's own calls aren't recorded: pushing or popping a context, changing a binding, <see cref="StartRebind"/>,
    /// <see cref="Rebase"/>, or <see cref="SetMap"/> with a map of the same content. Whoever replays the recording has to make them
    /// again at the same places. <see cref="SetMap"/> with a map of other content ends the recording.
    /// </para>
    /// <para>
    /// Entries of <see cref="ApplyUserBindings"/> that the map couldn't take aren't in the recording, because they drive nothing.
    /// </para>
    /// <para>
    /// Allocates the whole buffer (<see cref="InputRecorderOptions.CapacityBytes"/>) now, so that a recorded frame allocates
    /// nothing.
    /// </para>
    /// </remarks>
    /// <param name="options">How to record.</param>
    /// <returns>The recorder, which records.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="InputRecorderOptions.CapacityBytes"/> is outside its range. The options are checked before the state.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Another recorder still records, or an operation of <see cref="StartRebind"/> listens or has completed: apply or cancel it
    /// first. Or the player's changes are more than <see cref="UserBindings.FromJson"/> reads, so nothing could open the
    /// recording. Nothing has changed.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The state of this moment doesn't fit into <see cref="InputRecorderOptions.CapacityBytes"/>, which only many changed
    /// bindings can cause. The message has both sizes, and nothing has changed.
    /// </exception>
    public InputRecorder StartRecording(InputRecorderOptions options)
    {
        _owner.ThrowIfNotCurrentThread("InputService.StartRecording");
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        if (_recorder is not null)
        {
            throw new InvalidOperationException("Can't start a recording: the last recorder still records. Stop it first.");
        }

        if (_rebind?.State is RebindState.Listening or RebindState.Completed)
        {
            throw new InvalidOperationException("Can't start a recording during a rebind: apply or cancel it first.");
        }

        // The rebase comes last, so an exception leaves the service as it was.
        InputRecorder recorder = new(this, CreateWriter(options));
        _recorder = recorder;
        Rebase();
        return recorder;
    }

    /// <summary>Whether a recorder is the one that records now. Doesn't check the thread.</summary>
    /// <param name="recorder">The recorder.</param>
    /// <returns><see langword="true"/> while it records.</returns>
    internal bool IsRecordedBy(InputRecorder recorder) => _recorder == recorder;

    /// <summary>Ends a recording, unless it has ended already. Doesn't check the thread.</summary>
    /// <param name="recorder">The recorder.</param>
    internal void EndRecording(InputRecorder recorder)
    {
        if (_recorder == recorder)
        {
            _recorder = null;
        }
    }

    // A writer that has the state of the service.
    private RecordingWriter CreateWriter(InputRecorderOptions options)
    {
        Result<byte[]> json = new UserBindings(_map.Name, [.. CollectChanges()]).ToReadableJson();
        if (!json.IsSuccess)
        {
            throw new InvalidOperationException($"Can't start a recording, because nothing could open it: {json.Error.Message}");
        }

        MouseSnapshot mouse = _devices.Mouse;
        RecordingStart start = new()
        {
            MapHash = _map.ContentHash,
            Contexts = _stack.Select(_contexts.NameOf).ToArray(),
            BindingsJson = json.Value,
            IsFocused = _devices.IsFocused,
            IsInWindow = mouse.IsInWindow,
            TextCapacityBytes = _text.Capacity,
            MousePosition = mouse.Position,
            HeldKeys = Enumerable.Range(0, InputDevices.ScancodeCount).Select(key => (Scancode)key).Where(_devices.IsKeyDown)
                .Select(key => new HeldKey(key, _devices.KeycodeOf(key))).ToArray(),
            HeldButtons = mouse.Buttons,
        };
        long needed = RecordingWriter.SizeOf(in start);
        return needed <= options.CapacityBytes
            ? new RecordingWriter(options.CapacityBytes, in start)
            : throw new ArgumentException(
                FormattableString.Invariant(
                    $"InputRecorderOptions.CapacityBytes is {options.CapacityBytes} bytes, and the recording takes {needed} bytes without a frame."),
                nameof(options));
    }
}
