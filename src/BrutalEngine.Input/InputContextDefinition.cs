using System.Collections.Generic;

namespace BrutalEngine.Input;

/// <summary>
/// The definition of one context in an input map: a named set of actions that is active while it is on the context
/// stack (gameplay, a menu, a chat box).
/// </summary>
/// <remarks>
/// <para>
/// Nothing is checked here: the name's grammar and uniqueness and the actions are checked when an input map is created
/// from the definition.
/// </para>
/// <para>
/// An immutable record. <see cref="Actions"/> is kept as given, not copied: equality is the compiler's record equality,
/// which compares the list by reference, not by its items. An input map copies what it keeps, so changing the list
/// after the map is created doesn't change the map.
/// </para>
/// <para>
/// Safe to read from any thread while no thread changes the list it holds. Creating a definition, with a
/// <see langword="with"/> expression too, allocates the record; no other member allocates, except <c>ToString</c>.
/// </para>
/// </remarks>
public sealed record InputContextDefinition
{
    /// <summary>
    /// The context's name: the same grammar as an action's name (<see cref="InputActionDefinition.Name"/>), and unique
    /// among the map's contexts. Checked when a map is created.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>The context's actions. Empty, the default, for none.</summary>
    public IReadOnlyList<InputActionDefinition> Actions { get; init; } = [];

    /// <summary>
    /// <see langword="true"/> for a context that takes typed text (<see cref="InputService.Text"/>): the contexts below it see no
    /// <see cref="ControlKind.Key"/> and no <see cref="ControlKind.Keycode"/> control, whether its own actions bind it or not,
    /// with <see cref="InputActionDefinition.PassThrough"/> or without. Its own actions see the keys they bind.
    /// <see langword="false"/>, the default.
    /// </summary>
    public bool TextEntry { get; init; }

    /// <summary>
    /// <see langword="true"/> for a modal context, such as a pause menu: while it is active, the contexts below it see
    /// no control. <see langword="false"/>, the default.
    /// </summary>
    /// <remarks>
    /// What a context doesn't see reads 0 there. For the mouse's position that is (0, 0), the corner of the window. So a game
    /// that turns something towards the mouse, and is still drawn below a menu, should read <see cref="InputService.Mouse"/>
    /// or keep its last value while it is covered.
    /// </remarks>
    public bool BlocksLowerContexts { get; init; }
}
