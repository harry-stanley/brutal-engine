using System.Collections.Generic;

namespace BrutalEngine.Input;

/// <summary>
/// One way to drive an action: a single control, or a composite of several, with the modifiers that must be held for
/// it to read anything.
/// </summary>
/// <remarks>
/// <para>
/// A simple binding sets <see cref="Control"/> and leaves <see cref="Composite"/> at <see cref="CompositeKind.None"/>.
/// A composite binding sets <see cref="Composite"/> and <see cref="Parts"/> and leaves <see cref="Control"/> at
/// <c>default(InputControl)</c>. Nothing is checked here: a binding is checked when an input map is created from it.
/// </para>
/// <para>
/// An immutable record. The lists are kept as given, not copied: equality is the compiler's record equality, which
/// compares the lists by reference, not by their items. An input map copies what it keeps, so changing a list after
/// the map is created doesn't change the map.
/// </para>
/// <para>
/// Safe to read from any thread while no thread changes the lists it holds. Creating a binding, with a
/// <see langword="with"/> expression too, allocates the record; no other member allocates, except <c>ToString</c>.
/// </para>
/// </remarks>
public sealed record InputBinding
{
    /// <summary>
    /// The control of a simple binding. <c>default(InputControl)</c>, the default, for a composite binding.
    /// </summary>
    public InputControl Control { get; init; }

    /// <summary>
    /// The kind of composite, which says how <see cref="Parts"/> combine. <see cref="CompositeKind.None"/>, the default,
    /// for a simple binding.
    /// </summary>
    public CompositeKind Composite { get; init; }

    /// <summary>The controls of a composite binding's parts. Empty, the default, for a simple binding.</summary>
    public IReadOnlyList<CompositeControl> Parts { get; init; } = [];

    /// <summary>
    /// The button-like controls that must all be held for the binding to read anything, at most 4: while any isn't
    /// held, the binding reads 0. Empty, the default, for none.
    /// </summary>
    public IReadOnlyList<InputControl> Modifiers { get; init; } = [];

    /// <summary>
    /// The processors that run on the binding's value, in order, after the modifiers are checked, at most 8. Empty, the
    /// default, for none.
    /// </summary>
    public IReadOnlyList<InputProcessor> Processors { get; init; } = [];
}
