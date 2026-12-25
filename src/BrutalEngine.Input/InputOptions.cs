using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core.Logging;
using BrutalEngine.Platform;

namespace BrutalEngine.Input;

/// <summary>
/// The settings of an <see cref="InputService"/>: the map and the contexts it starts with, the window it reads, how much text
/// a frame has, and where it logs.
/// </summary>
/// <remarks>
/// An immutable record, safe to use from any thread while no thread changes the list in <see cref="InitialContexts"/>.
/// Setting a property checks nothing: the constructor of <see cref="InputService"/> checks the options it is given.
/// </remarks>
public sealed record InputOptions
{
    /// <summary>The input map the service starts with. Not copied: a map is immutable, and services can share one.</summary>
    /// <value>Required; must not be <see langword="null"/>.</value>
    public required InputMap Map { get; init; }

    /// <summary>
    /// The input window: key and button presses, motion, wheel amounts and text count only from this window, or from an event
    /// that names no window, and only while this window has the focus.
    /// </summary>
    /// <value>Default, <c>default(WindowId)</c>, makes every window the input window.</value>
    public WindowId Window { get; init; }

    /// <summary>The names of the contexts that are in the stack at the start, the bottom first.</summary>
    /// <value>
    /// Default, <see langword="null"/>: the map's first context alone. An empty list: an empty stack, for a game that pushes
    /// its first context itself. Otherwise at most 16 contexts of <see cref="Map"/>, none of them twice. Copied when the
    /// service is created.
    /// </value>
    public IReadOnlyList<string>? InitialContexts { get; init; }

    /// <summary>The most bytes that <see cref="InputService.Text"/> has in one frame. A character takes 1 to 4.</summary>
    /// <value>Default, 8192. From 1,024 to 1,048,576. The service allocates them once, when it is created.</value>
    public int TextCapacityBytes { get; init; } = 8192;

    /// <summary>
    /// The logger the service writes to, under the category <c>Input</c>: which of the player's changes
    /// <see cref="InputService.SetMap"/> has dropped, and what <see cref="UserBindingsFile.Load"/> couldn't use. Not owned.
    /// </summary>
    /// <value>Default, <see langword="null"/>: nothing is logged.</value>
    public Logger? Logger { get; init; }

    /// <summary>Checks the options. Safe to call from any thread.</summary>
    /// <returns>The place in the map of each context in the stack at the start, the bottom first.</returns>
    /// <exception cref="ArgumentNullException"><see cref="Map"/> is <see langword="null"/>. The message names it.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="TextCapacityBytes"/> is out of its range. The message names it and the range.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <see cref="InitialContexts"/> has more than 16 names, or one that is <see langword="null"/>, unknown or there twice.
    /// The message names the first of them.
    /// </exception>
    internal int[] Validate()
    {
        const string Parameter = "options";
        if (Map is null)
        {
            throw new ArgumentNullException(Parameter, "InputOptions.Map must not be null.");
        }

        if (TextCapacityBytes is < 1024 or > 1_048_576)
        {
            throw new ArgumentOutOfRangeException(
                Parameter, TextCapacityBytes, "InputOptions.TextCapacityBytes must be from 1,024 to 1,048,576.");
        }

        if (InitialContexts is null)
        {
            return [0];
        }

        string?[] names = [.. InitialContexts];
        if (names.Length > InputService.MaxContextDepth)
        {
            throw new ArgumentException($"InputOptions.InitialContexts has {names.Length} names, and a stack holds at most 16.", Parameter);
        }

        string[] known = [.. Map.Definition.Contexts.Select(context => context.Name)];
        int[] places = new int[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            places[i] = Array.IndexOf(known, names[i]);
            string? problem =
                names[i] is not { } name ? "is null"
                : places[i] < 0 ? $"is '{InputMessageText.Quote(name)}', which isn't a context of input map '{Map.Name}'"
                : places.AsSpan(0, i).Contains(places[i]) ? $"is '{name}' again"
                : null;
            if (problem is not null)
            {
                throw new ArgumentException($"InputOptions.InitialContexts[{i}] {problem}.", Parameter);
            }
        }

        return places;
    }
}
