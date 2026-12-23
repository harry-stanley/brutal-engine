using System.Collections.Generic;

namespace BrutalEngine.Input;

/// <summary>
/// The definition of one action in an input map: its name, its kind, the bindings that drive it and how it reads.
/// </summary>
/// <remarks>
/// <para>
/// Nothing is checked here: the name's grammar and uniqueness, the limits, <see cref="Kind"/>, the bindings and the
/// processors are checked when an input map is created from the definition.
/// </para>
/// <para>
/// An immutable record. The lists are kept as given, not copied: equality is the compiler's record equality, which
/// compares the lists by reference, not by their items. An input map copies what it keeps, so changing a list after
/// the map is created doesn't change the map.
/// </para>
/// <para>
/// Safe to read from any thread while no thread changes the lists it holds. Creating a definition, with a
/// <see langword="with"/> expression too, allocates the record; no other member allocates, except <c>ToString</c>.
/// </para>
/// </remarks>
public sealed record InputActionDefinition
{
    /// <summary>The default of <see cref="PressThreshold"/>, for the JSON form, which leaves a default out.</summary>
    internal const float DefaultPressThreshold = 0.5f;

    /// <summary>
    /// The action's name, which code looks the action up by: 1 to 64 characters from <c>a-z</c>, <c>0-9</c>, <c>.</c>,
    /// <c>_</c> and <c>-</c>, starting with a letter or digit, and unique across the map. Checked when a map is created.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>The kind of value the action produces, which says which bindings it takes.</summary>
    public required ActionKind Kind { get; init; }

    /// <summary>
    /// The bindings that drive the action, at most 16. The action takes the value of the binding with the largest
    /// magnitude (ties: the lower index). Empty, the default, for an action nothing drives yet.
    /// </summary>
    public IReadOnlyList<InputBinding> Bindings { get; init; } = [];

    /// <summary>
    /// The processors that run on the action's value, in order, after its bindings' own processors, at most 8. Empty,
    /// the default, for none.
    /// </summary>
    public IReadOnlyList<InputProcessor> Processors { get; init; } = [];

    /// <summary>
    /// <see langword="true"/> to leave the controls the action binds visible to the contexts below its own;
    /// <see langword="false"/>, the default, to consume them. Modifiers are never consumed.
    /// </summary>
    /// <remarks>
    /// A control is what a binding names. A key by its <see cref="ControlKind.Key"/> and the same key by its
    /// <see cref="ControlKind.Keycode"/> are two controls, and so are a <see cref="ControlKind.MouseWheelStep"/> and the
    /// <see cref="ControlKind.MouseWheel"/>. Consuming one leaves the other to the contexts below: which key a keycode is
    /// depends on the keyboard layout, and what a context consumes doesn't. The mouse's position is a control as well. When a
    /// menu consumes it for its cursor, it reads (0, 0) below, as under <see cref="InputContextDefinition.BlocksLowerContexts"/>.
    /// </remarks>
    public bool PassThrough { get; init; }

    /// <summary>
    /// For a <see cref="ActionKind.Button"/> action, the magnitude at or above which it counts as pressed: above 0 and
    /// at most 1. <c>0.5</c>, the default. The range is checked when a map is created, on an action of any kind.
    /// </summary>
    public float PressThreshold { get; init; } = DefaultPressThreshold;

    /// <summary>
    /// For a <see cref="ActionKind.Button"/> action, <see langword="true"/> to count the operating system's key repeats
    /// as further presses. <see langword="false"/>, the default. Valid on buttons only, which is checked when a map is
    /// created.
    /// </summary>
    public bool KeyRepeat { get; init; }
}
