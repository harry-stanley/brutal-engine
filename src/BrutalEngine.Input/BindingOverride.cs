namespace BrutalEngine.Input;

/// <summary>One control that a player changed: a place in an action's bindings and what is bound there now.</summary>
/// <param name="Action">The action's name. <see langword="null"/> is read as an empty string.</param>
/// <param name="Binding">
/// The index of the binding in the action's <see cref="InputActionDefinition.Bindings"/>. An index past the last one is a
/// binding the player added.
/// </param>
/// <param name="Part">The part of a composite binding, or <see cref="CompositePart.None"/> for a simple binding.</param>
/// <param name="Control">The control, or <c>default</c> when the player left the place without one.</param>
/// <remarks>
/// <para>Nothing is checked here: whether an override fits depends on the map it is applied to.</para>
/// <para>
/// Equality compares all four, the name by its characters. Immutable and safe to use from any thread. No member allocates,
/// except <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct BindingOverride(string Action, int Binding, CompositePart Part, InputControl Control)
{
    // Null for an empty name, so that default equals an override made with one: both read the same.
    private readonly string? _action = NullIfEmpty(Action);

    /// <summary>The action's name, never <see langword="null"/>: an empty string in <c>default</c>.</summary>
    public string Action
    {
        get => _action ?? "";
        init => _action = NullIfEmpty(value);
    }

    private static string? NullIfEmpty(string? name) => string.IsNullOrEmpty(name) ? null : name;
}
