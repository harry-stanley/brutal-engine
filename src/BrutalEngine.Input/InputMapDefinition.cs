using System.Collections.Generic;

namespace BrutalEngine.Input;

/// <summary>The definition of an input map: its name and its contexts, from which an input map is created.</summary>
/// <remarks>
/// <para>
/// Nothing is checked here: the name's grammar and the number of contexts are checked when an input map is created
/// from the definition.
/// </para>
/// <para>
/// An immutable record. <see cref="Contexts"/> is kept as given, not copied: equality is the compiler's record equality,
/// which compares the list by reference, not by its items. An input map copies what it keeps, so changing the list
/// after the map is created doesn't change the map.
/// </para>
/// <para>
/// Safe to read from any thread while no thread changes the list it holds. Creating a definition, with a
/// <see langword="with"/> expression too, allocates the record; no other member allocates, except <c>ToString</c>.
/// </para>
/// </remarks>
public sealed record InputMapDefinition
{
    /// <summary>
    /// The map's name: the same grammar as an action's name (<see cref="InputActionDefinition.Name"/>). Checked when a
    /// map is created.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>The map's contexts, 1 to 64. Empty, the default; checked when a map is created.</summary>
    public IReadOnlyList<InputContextDefinition> Contexts { get; init; } = [];
}
