using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Input.Recording;

namespace BrutalEngine.Input;

// Starting from the state of a recording.
public sealed partial class InputService
{
    // The one that replays now. The service doesn't keep it once its last frame is given out, so that its buffer can go too.
    private InputReplayer? _replayer;

    /// <summary>
    /// Takes the state that a recording starts with, as <see cref="InputReplayer.Create"/> documents it. Doesn't check the thread.
    /// </summary>
    /// <param name="recording">The recording.</param>
    /// <returns>The replayer, or the first failure. Nothing has changed after one, and after an exception.</returns>
    /// <exception cref="InvalidOperationException">A rebind listens or has completed, or a recorder records.</exception>
    internal Result<InputReplayer> StartReplay(InputRecording recording)
    {
        RecordingStart start = recording.Start;
        if (!start.MapHash.SequenceEqual(_map.ContentHash))
        {
            return Refuse($"recorded with a different input map than '{_map.Name}'");
        }

        if (start.TextCapacityBytes != _text.Capacity)
        {
            return Refuse($"recorded with InputOptions.TextCapacityBytes {start.TextCapacityBytes}, and the service has {_text.Capacity}");
        }

        int[] stack = new int[start.Contexts.Length];
        for (int depth = 0; depth < stack.Length; depth++)
        {
            // A name of an earlier map is in the table too.
            string context = start.Contexts[depth];
            if (!_contexts.TryFind(context, out stack[depth]) || PlaceOf(stack[depth]) < 0)
            {
                return Refuse($"context '{context}' isn't in input map '{_map.Name}'");
            }
        }

        UserBindings changes = UserBindings.FromJson(start.BindingsJson).Value;
        if (ChangeError(changes) is { } error)
        {
            return error;
        }

        if (_rebind?.State is RebindState.Listening or RebindState.Completed)
        {
            throw new InvalidOperationException("Can't start a replay during a rebind: apply or cancel it first.");
        }

        if (_recorder is not null)
        {
            throw new InvalidOperationException("Can't start a replay: a recorder still records. Stop it first.");
        }

        // What needs memory comes first, so an exception leaves the service as it was.
        BindingOverride[] overrides = [.. changes.Overrides];
        InputMapDefinition bindings = BindingOverrides.PutOn(_map.Definition, overrides);
        ActionEvaluator evaluator = new(bindings, _actions);
        InputReplayer replayer = new(this, recording, new ReplayEvents(recording.Frames, _devices.Window));

        _overrides = overrides;
        _keptEntries = [];
        Bindings = bindings;
        _stack.Clear();
        _stack.AddRange(stack);
        _devices.Restore(in start);
        GiveStackTo(evaluator);
        _evaluator = evaluator;
        Rebase();
        _replayer = recording.FrameCount > 0 ? replayer : null;
        return replayer;
    }

    /// <summary>Whether a replayer is the one that replays now. Doesn't check the thread.</summary>
    /// <param name="replayer">The replayer.</param>
    /// <returns><see langword="false"/> once another one or another map has ended it, and after <see cref="EndReplay"/>.</returns>
    internal bool IsReplayedBy(InputReplayer replayer) => _replayer == replayer;

    /// <summary>Ends a replay, unless it has ended already. Doesn't check the thread.</summary>
    /// <param name="replayer">The replayer.</param>
    internal void EndReplay(InputReplayer replayer)
    {
        if (_replayer == replayer)
        {
            _replayer = null;
        }
    }

    private static EngineError Refuse(FormattableString problem, ErrorKind kind = ErrorKind.InvalidData) =>
        new(kind, "input recording: " + FormattableString.Invariant(problem));

    // The first of a recording's changes that the service can't have.
    private EngineError? ChangeError(UserBindings changes)
    {
        if (changes.MapName != _map.Name)
        {
            return Refuse($"its changed bindings are those of input map '{changes.MapName}', and the service has '{_map.Name}'");
        }

        var actions = ActionTable.ActionsOf(_map.Definition).ToDictionary(action => action.Name, StringComparer.Ordinal);
        HashSet<(string, int, CompositePart)> slots = [];
        foreach ((BindingOverride change, string? unknownControl) in changes.Entries)
        {
            FormattableString? problem = slots.Add((change.Action, change.Binding, change.Part))
                ? BindingOverrides.Problem(actions.GetValueOrDefault(change.Action), change)
                : $"a change before it has the same slot";
            if (problem is not null)
            {
                return Refuse($"changed binding {Describe(change)}: {FormattableString.Invariant(problem)}");
            }

            if (unknownControl is not null)
            {
                return Refuse(
                    $"changed binding {Describe(change)}: '{InputMessageText.Quote(unknownControl, MaxQuotedControlChars)}' isn't a control that this version knows, recorded by a newer engine",
                    ErrorKind.Unsupported);
            }
        }

        return null;
    }
}
