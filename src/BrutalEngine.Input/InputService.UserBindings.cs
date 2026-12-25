using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Input;

// The player's changes as bindings that a game saves and loads.
public sealed partial class InputService
{
    // Of a control's text that this version doesn't know. At 6 characters for each when all are escaped, a listed text stays
    // within 400, with the longest name, number and part.
    private const int MaxQuotedControlChars = 40;

    // Of a file's path. With 8 listed texts, a log line stays within 4,096 characters.
    private const int MaxQuotedPathChars = 100;

    // Of an error that a file system reports. The longest that UserBindings.FromJson has stays whole.
    private const int MaxQuotedErrorChars = 1024;

    // What the player's bindings have and the map can't take, in their order. Each slot once, and none that has a change. Like
    // the changes, it is replaced and never written to.
    private UserBindingsEntry[] _keptEntries = [];

    /// <summary>
    /// The player's changes to the bindings, for a file or another service: what <see cref="ApplyUserBindings"/> takes.
    /// </summary>
    /// <remarks>
    /// First the changes in use, in the order of the map's actions, their bindings and the bindings' parts, whatever order they
    /// were made in. Then, in their order, the entries that the last <see cref="ApplyUserBindings"/> kept because the map couldn't
    /// take them, so that a player who starts an older version of the game once doesn't lose what a newer one saved. One of them
    /// goes when its slot is changed (<see cref="SetBinding"/>, <see cref="RebindOperation.Apply"/>) or reset (<see cref="ResetBinding"/>). All
    /// of them go with <see cref="ResetBindings"/>, with <see cref="InputReplayer.Create"/>, and with <see cref="SetMap"/> for a
    /// map of another name. Allocates.
    /// </remarks>
    /// <returns>The bindings, for the name of the current map. The same state always gives the same content.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    public UserBindings GetUserBindings()
    {
        _owner.ThrowIfNotCurrentThread("InputService.GetUserBindings");
        return CollectUserBindings();
    }

    /// <summary>
    /// Replaces all of the player's changes by those that a game has saved. <see cref="UserBindingsFile.Load"/> does it with a
    /// file.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each entry is judged on its own, by the rules of <see cref="SetBinding"/>. One past the last binding of a
    /// <see cref="ActionKind.Button"/> or <see cref="ActionKind.Axis1D"/> action adds a simple binding there, 16 in all at most,
    /// after ones without a control where some are missing in between.
    /// </para>
    /// <para>
    /// An entry that the map can't take is left out and listed in <see cref="UserBindingsReport.Ignored"/>, and the others apply.
    /// It is one whose action, binding or part the map doesn't have, whose control the slot can't take or this version of the
    /// game doesn't know, or that names the same slot as an entry before it, whether that one applies or not. One with the slot
    /// of an entry before it is gone then, and the others are kept for <see cref="GetUserBindings"/>.
    /// </para>
    /// <para>
    /// A slot that has another control than before starts over as with <see cref="SetBinding"/>, and nothing else does. The last
    /// operation of <see cref="StartRebind"/> is cancelled, whether it listens or has completed. One that is applied stays so.
    /// Logs nothing. Allocates.
    /// </para>
    /// </remarks>
    /// <param name="bindings">Bindings for the name of the current map. Without an entry they take every change back.</param>
    /// <returns>How many entries are in use now, and why the others aren't.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="bindings"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="bindings"/> are for a map of another name, compared exactly. Nothing has changed.
    /// </exception>
    public UserBindingsReport ApplyUserBindings(UserBindings bindings)
    {
        _owner.ThrowIfNotCurrentThread("InputService.ApplyUserBindings");
        ArgumentNullException.ThrowIfNull(bindings);
        return bindings.MapName == _map.Name
            ? UseUserBindings(bindings, file: null)
            : throw new ArgumentException(
                $"The user bindings are those of input map '{bindings.MapName}', and the service has '{_map.Name}'.", nameof(bindings));
    }

    /// <summary><see cref="GetUserBindings"/> without the check of the thread.</summary>
    /// <returns>The bindings.</returns>
    internal UserBindings CollectUserBindings() => new(_map.Name, [.. CollectChanges(), .. _keptEntries]);

    // What the player has changed, in the order of the map.
    private List<UserBindingsEntry> CollectChanges()
    {
        Dictionary<(string, int, CompositePart), BindingOverride> changes =
            _overrides.ToDictionary(change => (change.Action, change.Binding, change.Part));
        List<UserBindingsEntry> entries = new(_overrides.Length);
        foreach (InputActionDefinition action in ActionTable.ActionsOf(Bindings))
        {
            for (int binding = 0; binding < action.Bindings.Count; binding++)
            {
                foreach (CompositePart part in BindingOverrides.PartsOf(action.Bindings[binding]))
                {
                    if (changes.TryGetValue((action.Name, binding, part), out BindingOverride change))
                    {
                        entries.Add(new(change, null));
                    }
                }
            }
        }

        return entries;
    }

    /// <summary>
    /// <see cref="ApplyUserBindings"/> without its checks. All that can fail comes before the first change, the log line
    /// included, so an exception leaves the service as it was.
    /// </summary>
    /// <param name="bindings">Bindings for the name of the current map.</param>
    /// <param name="file">
    /// The file they are from, for a <see cref="LogLevel.Warning"/> about entries that don't fit, or <see langword="null"/> to log
    /// nothing.
    /// </param>
    /// <returns>The report.</returns>
    internal UserBindingsReport UseUserBindings(UserBindings bindings, VfsPath? file)
    {
        var actions = ActionTable.ActionsOf(_map.Definition).ToDictionary(action => action.Name, StringComparer.Ordinal);
        HashSet<(string, int, CompositePart)> slots = [];
        List<BindingOverride> fitting = [];
        List<UserBindingsEntry> kept = [];
        List<string> ignored = [];
        foreach (UserBindingsEntry entry in bindings.Entries)
        {
            BindingOverride change = entry.Override;
            bool isFirst = slots.Add((change.Action, change.Binding, change.Part));
            FormattableString? problem = $"an entry before it has the same slot";
            if (isFirst)
            {
                problem = BindingOverrides.Problem(actions.GetValueOrDefault(change.Action), change);
                if (problem is null && entry.UnknownControl is { } text)
                {
                    problem = $"'{InputMessageText.Quote(text, MaxQuotedControlChars)}' isn't a control that this version knows";
                }
            }

            if (problem is null)
            {
                fitting.Add(change);
                continue;
            }

            ignored.Add($"{Describe(change)}: {FormattableString.Invariant(problem)}");
            if (isFirst)
            {
                kept.Add(entry);
            }
        }

        UserBindingsReport report = new(fitting.Count, [.. ignored]);
        UserBindingsEntry[] keptEntries = [.. kept];
        if (file is { } path && ignored.Count > 0)
        {
            string more = ignored.Count > MaxNamedChanges ? $" and {ignored.Count - MaxNamedChanges} more" : "";
            _log.Warning($"Ignored {ignored.Count} of the user bindings '{Quote(path)}': {string.Join("; ", ignored.Take(MaxNamedChanges))}{more}.");
        }

        UseOverrides([.. fitting]);
        _keptEntries = keptEntries;
        _rebind?.Cancel();
        return report;
    }

    /// <summary>Logs a <see cref="LogLevel.Warning"/> about a file with bindings that can't be used at all.</summary>
    /// <param name="path">The file.</param>
    /// <param name="error">Why.</param>
    internal void LogUserBindingsFailure(VfsPath path, EngineError error) =>
        _log.Warning($"Can't load the user bindings '{Quote(path)}': {InputMessageText.Quote(error.Message, MaxQuotedErrorChars)}");

    private static string Quote(VfsPath path) => InputMessageText.Quote(path.ToString(), MaxQuotedPathChars);

    // Uses more changes. What was kept for their slots goes.
    private void Change(List<BindingOverride> changes)
    {
        UserBindingsEntry[] kept = KeptWithout(changes);
        UseOverrides(With(changes));
        _keptEntries = kept;
    }

    private UserBindingsEntry[] KeptWithout(List<BindingOverride> changes) =>
        [.. _keptEntries.Where(entry => !changes.Exists(change => IsSameSlot(entry.Override, change)))];
}
